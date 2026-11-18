using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace PCUmzug
{
    public class DiskInfo
    {
        public int Number;
        public string Name;
        public long Size;
        public string Style;
        public bool IsBoot, IsSystem;
        public string Bus;
        public int Parts;
        public string Letters;

        public override string ToString()
        {
            return string.Format("Datenträger {0}  –  {1}  –  {2}  –  {3}  –  {4}  –  {5} Partition(en){6}",
                Number, Name, Util.GB(Size), Style, Bus, Parts, Letters.Length > 0 ? "  [" + Letters + "]" : "");
        }
    }

    public class SourceInfo
    {
        public int DiskNumber;
        public string DiskName = "";
        public long DiskSize;
        public string Style = "";
        public long PartSize, Used, SizeMin, SizeMax, Excluded;
    }

    public static class DiskClone
    {
        // Platz für EFI (300 MB) + MSR (16 MB) + Reserve für eine spätere Wiederherstellungspartition
        const long PartitionOverhead = 1024L * Util.MiB;

        static long L(string s) { long v; long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v); return v; }

        public static void GetInfo(out SourceInfo src, out List<DiskInfo> disks)
        {
            const string script = @"
$p = Get-Partition -DriveLetter C
$v = Get-Volume -DriveLetter C
$s = Get-PartitionSupportedSize -DriveLetter C
'SRC|' + $p.DiskNumber + '|' + $p.Size + '|' + ($v.Size - $v.SizeRemaining) + '|' + $s.SizeMin + '|' + $s.SizeMax
foreach ($d in Get-Disk) {
  $parts = @(Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue)
  $letters = ($parts | Where-Object { [string]$_.DriveLetter -match '^[A-Za-z]$' } | ForEach-Object { [string]$_.DriveLetter + ':' }) -join ' '
  'DISK|' + $d.Number + '|' + ($d.FriendlyName -replace '\|','/') + '|' + $d.Size + '|' + $d.PartitionStyle + '|' + $d.IsBoot + '|' + $d.IsSystem + '|' + $d.BusType + '|' + $parts.Count + '|' + $letters
}";
            var lines = Util.PS(script);
            src = null;
            disks = new List<DiskInfo>();
            foreach (var line in lines)
            {
                var f = line.Split('|');
                if (f[0] == "SRC" && f.Length >= 6)
                {
                    src = new SourceInfo
                    {
                        DiskNumber = (int)L(f[1]), PartSize = L(f[2]), Used = L(f[3]), SizeMin = L(f[4]), SizeMax = L(f[5])
                    };
                }
                else if (f[0] == "DISK" && f.Length >= 10)
                {
                    disks.Add(new DiskInfo
                    {
                        Number = (int)L(f[1]), Name = f[2].Trim(), Size = L(f[3]), Style = f[4],
                        IsBoot = f[5] == "True", IsSystem = f[6] == "True", Bus = f[7],
                        Parts = (int)L(f[8]), Letters = f[9].Trim()
                    });
                }
            }
            if (src == null) throw new Exception("Systempartition C: konnte nicht ermittelt werden.");
            int srcNum = src.DiskNumber;
            var sd = disks.FirstOrDefault(d => d.Number == srcNum);
            if (sd != null) { src.DiskName = sd.Name; src.DiskSize = sd.Size; src.Style = sd.Style; }

            // Auslagerungs-/Ruhezustandsdateien werden nicht kopiert
            try
            {
                foreach (var fi in new DirectoryInfo(@"C:\").GetFiles("*.sys"))
                {
                    string n = fi.Name.ToLowerInvariant();
                    if (n == "pagefile.sys" || n == "hiberfil.sys" || n == "swapfile.sys") src.Excluded += fi.Length;
                }
            }
            catch { }
        }

        public static long NeededSpace(SourceInfo s)
        {
            long data = Math.Max(0, s.Used - s.Excluded);
            // +10 % Reserve (Hardlinks in WinSxS und komprimierte Dateien werden beim Dateikopieren größer) + 3 GB
            return (long)(data * 1.10) + 3L * Util.GiB;
        }

        public static long FitSize(DiskInfo t)
        {
            long fit = t.Size - PartitionOverhead;
            return fit / Util.MiB * Util.MiB;
        }

        public static bool IsForbiddenTarget(SourceInfo s, DiskInfo t)
        {
            return t.Number == s.DiskNumber || t.IsBoot || t.IsSystem;
        }

        public static bool Check(SourceInfo s, DiskInfo t, out string report)
        {
            var sb = new StringBuilder();
            bool ok = true;
            long need = NeededSpace(s);

            sb.AppendLine("QUELLE (automatisch erkannt):  Datenträger " + s.DiskNumber + " – " + s.DiskName + " – " + Util.GB(s.DiskSize) + " – " + s.Style);
            sb.AppendLine("   Partition C:  " + Util.GB(s.PartSize) + ",  belegt " + Util.GB(s.Used) +
                          "  (davon " + Util.GB(s.Excluded) + " Auslagerungs-/Ruhezustandsdatei – wird nicht kopiert)");
            sb.AppendLine();
            sb.AppendLine("ZIEL:  " + t);
            sb.AppendLine();

            if (IsForbiddenTarget(s, t))
            {
                sb.AppendLine("✘  Das ist der laufende System-/Startdatenträger – als Ziel NICHT erlaubt.");
                report = sb.ToString();
                return false;
            }

            sb.AppendLine("Benötigter Platz auf dem Ziel (geschätzt, inkl. Reserve):  " + Util.GB(need));
            if (need <= t.Size)
                sb.AppendLine("✔  PASST – C: kann auf diesen Datenträger geklont werden.  (frei danach ca. " + Util.GB(t.Size - need) + ")");
            else
            {
                ok = false;
                sb.AppendLine("✘  PASST NICHT – es fehlen ca. " + Util.GB(need - t.Size) + ".");
                sb.AppendLine("   → Daten von C: löschen/auslagern (Downloads, Videos, Spiele) und erneut prüfen.");
            }
            sb.AppendLine();

            long fit = FitSize(t);
            sb.AppendLine("Partitionsgröße 1:1:");
            if (s.PartSize <= fit)
                sb.AppendLine("✔  Partition C: (" + Util.GB(s.PartSize) + ") ist kleiner als das Ziel – kein Verkleinern nötig.");
            else
            {
                sb.AppendLine("   Partition C: (" + Util.GB(s.PartSize) + ") ist größer als das Ziel (nutzbar " + Util.GB(fit) + ").");
                sb.AppendLine("   Für das Klonen in diesem Programm ist das EGAL – kopiert wird nur der belegte Platz,");
                sb.AppendLine("   die neue C:-Partition füllt die Ziel-SSD automatisch komplett aus.");
                if (s.SizeMin <= fit)
                    sb.AppendLine("✔  Optional: Windows kann C: auf " + Util.GB(fit) + " verkleinern (Button „C: passend verkleinern“).");
                else
                {
                    sb.AppendLine("✘  Windows kann C: derzeit nur bis " + Util.GB(s.SizeMin) + " verkleinern (unverschiebbare Dateien).");
                    sb.AppendLine("   → „C: passend verkleinern“ schafft vorher automatisch Platz (Ruhezustandsdatei,");
                    sb.AppendLine("     alte Wiederherstellungspunkte) und verkleinert dann.");
                }
            }
            sb.AppendLine();
            if (t.Parts > 0)
                sb.AppendLine("⚠  ACHTUNG: Das Ziel enthält " + t.Parts + " Partition(en) " + t.Letters + " – beim Klonen wird ALLES darauf GELÖSCHT!");
            if (s.Style == "MBR")
                sb.AppendLine("ℹ  Quelle ist MBR (Legacy/CSM). Mit Zielformat GPT/UEFI ist der Klon gleich Windows-11-tauglich (danach im BIOS CSM aus / UEFI an).");

            report = sb.ToString();
            return ok;
        }

        public static void ShrinkC(long newSize)
        {
            Util.Log("Verkleinere C: auf " + Util.GB(newSize) + " …");
            int rc = Util.RunPS("Resize-Partition -DriveLetter C -Size " + newSize.ToString(CultureInfo.InvariantCulture) + "; 'OK'", null, true);
            if (rc != 0) throw new Exception("Verkleinern fehlgeschlagen.");
        }

        static void Diskpart(string script)
        {
            string f = Path.Combine(Path.GetTempPath(), "pcumzug_diskpart_" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(f, script, Encoding.ASCII);
            try
            {
                int rc = Util.Run("diskpart.exe", "/s \"" + f + "\"");
                if (rc != 0) throw new Exception("diskpart meldet Fehler (Code " + rc + ").");
            }
            finally { try { File.Delete(f); } catch { } }
        }

        /// <summary>
        /// Kennung der neuen Windows-Partition, so wie sie in HKLM\SYSTEM\MountedDevices steht:
        /// GPT = "DMIO:ID:" + Partitions-GUID, MBR = Datenträgersignatur (4 Byte) + Offset (8 Byte).
        /// </summary>
        static byte[] MountId(char winL, bool gpt)
        {
            try
            {
                var o = Util.PS("$p = Get-Partition -DriveLetter " + winL + "\n$d = Get-Disk -Number $p.DiskNumber\n" +
                                "'ID|' + $p.Guid + '|' + $p.Offset + '|' + $d.Signature");
                foreach (var line in o)
                {
                    var f = line.Split('|');
                    if (f[0] != "ID" || f.Length < 4) continue;
                    if (gpt)
                    {
                        Guid g;
                        if (!Guid.TryParse(f[1].Trim(), out g)) return null;
                        var b = new List<byte>(Encoding.ASCII.GetBytes("DMIO:ID:"));
                        b.AddRange(g.ToByteArray());
                        return b.ToArray();
                    }
                    uint sig; long off;
                    if (!uint.TryParse(f[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sig) || sig == 0) return null;
                    if (!long.TryParse(f[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out off)) return null;
                    var m = new List<byte>(BitConverter.GetBytes(sig));
                    m.AddRange(BitConverter.GetBytes(off));
                    return m.ToArray();
                }
            }
            catch (Exception ex) { Util.Log("   Partitionskennung nicht ermittelbar: " + ex.Message); }
            return null;
        }

        static void LoadHive(string key, string file)
        {
            int rc = Util.Run("reg.exe", "load " + key + " \"" + file + "\"", null, null, false);
            if (rc != 0) throw new Exception("Registry des Klons konnte nicht geladen werden (" + file + ", Code " + rc + ").");
        }

        static void UnloadHive(string key)
        {
            GC.Collect();
            for (int i = 0; i < 5; i++)
            {
                if (Util.Run("reg.exe", "unload " + key, null, null, false) == 0) return;
                Thread.Sleep(1000);
            }
            Util.Log("   ⚠ Registry-Zweig " + key + " konnte nicht entladen werden.");
        }

        static void FixMountedDevices(char winL, char sysL, bool gpt)
        {
            byte[] id = MountId(winL, gpt);
            const string key = "HKLM\\PCUMZUG_SYS";
            const string md = key + "\\MountedDevices";
            LoadHive(key, winL + ":\\Windows\\System32\\config\\SYSTEM");
            try
            {
                if (id != null)
                {
                    foreach (char c in new[] { 'C', winL, sysL })
                        Util.Run("reg.exe", "delete " + md + " /v \"\\DosDevices\\" + c + ":\" /f", null, null, false);
                    string hex = BitConverter.ToString(id).Replace("-", "");
                    int rc = Util.Run("reg.exe", "add " + md + " /v \"\\DosDevices\\C:\" /t REG_BINARY /d " + hex + " /f", null, null, false);
                    if (rc != 0) throw new Exception("C:-Zuordnung konnte nicht gesetzt werden (Code " + rc + ").");
                    Util.Log("   ✔ Neue Partition fest als C: eingetragen.");
                }
                else
                {
                    // Fallback: komplette Zuordnung zurücksetzen – Windows vergibt beim Start neu (Startlaufwerk = C:)
                    Util.Run("reg.exe", "delete " + md + " /va /f", null, null, false);
                    Util.Log("   Laufwerkszuordnung zurückgesetzt (Windows vergibt die Buchstaben beim ersten Start neu).");
                }
            }
            finally { UnloadHive(key); }
        }

        /// <summary>Trägt im Klon einen Befehl ein, der beim ersten Anmelden einmalig mit Adminrechten ausgeführt wird.</summary>
        static void AddFirstBootCommand(char winL, string name, string command)
        {
            const string key = "HKLM\\PCUMZUG_SW";
            try
            {
                LoadHive(key, winL + ":\\Windows\\System32\\config\\SOFTWARE");
                try
                {
                    int rc = Util.Run("reg.exe", "add \"" + key + "\\Microsoft\\Windows\\CurrentVersion\\RunOnce\" /v " + name +
                                                 " /t REG_SZ /d \"" + command + "\" /f", null, null, false);
                    if (rc == 0) Util.Log("   ✔ Beim ersten Start wird automatisch ausgeführt: " + command);
                }
                finally { UnloadHive(key); }
            }
            catch (Exception ex) { Util.Log("   ⚠ " + ex.Message + " – PC-Umzugshelfer erledigt das beim nächsten Start auf der SSD."); }
        }

        static void WaitForDrive(char letter)
        {
            for (int i = 0; i < 60; i++)
            {
                if (Directory.Exists(letter + @":\")) return;
                Thread.Sleep(500);
            }
            throw new Exception("Laufwerk " + letter + ": ist nicht erschienen.");
        }

        /// <summary>
        /// Klont C: dateibasiert aus einem VSS-Schattenkopie-Snapshot (konsistent im laufenden Betrieb)
        /// auf den Zieldatenträger und macht ihn bootfähig.
        /// </summary>
        public static void Clone(SourceInfo src, DiskInfo tgt, bool gpt, bool takeWinRE, Action<int> progress)
        {
            // Sicherheitsprüfungen erneut mit frischen Daten
            SourceInfo fresh; List<DiskInfo> now;
            GetInfo(out fresh, out now);
            var t = now.FirstOrDefault(d => d.Number == tgt.Number);
            if (t == null || t.Size != tgt.Size || t.Name != tgt.Name)
                throw new Exception("Der Zieldatenträger hat sich verändert – bitte neu prüfen.");
            if (IsForbiddenTarget(fresh, t)) throw new Exception("Ziel ist der Systemdatenträger – abgebrochen.");
            if (NeededSpace(fresh) > t.Size) throw new Exception("Ziel ist zu klein.");

            var letters = Util.FreeLetters(3);
            char sysL = letters[0], winL = letters[1], snapL = letters[2];
            string shadowId = null;
            bool dosDefined = false;
            string devPath = null;
            bool winreDisabled = false;

            try
            {
                // 1) Zieldatenträger partitionieren
                Util.Log("Schritt 1/6: Partitioniere Datenträger " + t.Number + " (" + (gpt ? "GPT/UEFI" : "MBR/Legacy") + ") …");
                var dp = new StringBuilder();
                dp.AppendLine("select disk " + t.Number);
                dp.AppendLine("attributes disk clear readonly noerr");
                dp.AppendLine("online disk noerr");
                dp.AppendLine("clean");
                if (gpt)
                {
                    dp.AppendLine("convert gpt");
                    dp.AppendLine("create partition efi size=300");
                    dp.AppendLine("format quick fs=fat32 label=\"System\"");
                    dp.AppendLine("assign letter=" + sysL);
                    dp.AppendLine("create partition msr size=16");
                }
                else
                {
                    dp.AppendLine("convert mbr");
                    dp.AppendLine("create partition primary size=500");
                    dp.AppendLine("format quick fs=ntfs label=\"System-reserviert\"");
                    dp.AppendLine("active");
                    dp.AppendLine("assign letter=" + sysL);
                }
                dp.AppendLine("create partition primary");
                dp.AppendLine("format quick fs=ntfs label=\"Windows\"");
                dp.AppendLine("assign letter=" + winL);
                dp.AppendLine("exit");
                Diskpart(dp.ToString());
                WaitForDrive(winL);
                WaitForDrive(sysL);

                // 2) WinRE in C:\Windows\System32\Recovery verschieben, damit es mitkopiert wird
                if (takeWinRE)
                {
                    Util.Log("Schritt 2/6: Windows-Wiederherstellungsumgebung (WinRE) vorbereiten …");
                    try { winreDisabled = Util.Run("reagentc.exe", "/disable") == 0; } catch { }
                }

                // 3) Schattenkopie erstellen
                Util.Log("Schritt 3/6: Erstelle Schattenkopie (VSS) von C: …");
                var o = Util.PS(@"
$r = ([wmiclass]'Win32_ShadowCopy').Create('C:\','ClientAccessible')
if ($r.ReturnValue -ne 0) { throw ('VSS-Fehler ' + $r.ReturnValue) }
$s = Get-WmiObject Win32_ShadowCopy | Where-Object { $_.ID -eq $r.ShadowID }
'SHADOW|' + $s.ID + '|' + $s.DeviceObject");
                foreach (var line in o)
                {
                    var f = line.Split('|');
                    if (f[0] == "SHADOW" && f.Length >= 3) { shadowId = f[1]; devPath = f[2]; }
                }
                if (shadowId == null || string.IsNullOrEmpty(devPath)) throw new Exception("Schattenkopie konnte nicht erstellt werden.");
                Util.Log("   Schattenkopie: " + devPath);

                if (winreDisabled)
                {
                    try { Util.Run("reagentc.exe", "/enable"); winreDisabled = false; } catch { }
                }

                string ntDev = devPath.Replace(@"\\?\GLOBALROOT", "");
                if (!Native.DefineDosDevice(Native.DDD_RAW_TARGET_PATH, snapL + ":", ntDev))
                    throw new Exception("Schattenkopie konnte nicht als Laufwerk eingebunden werden.");
                dosDefined = true;

                // 4) Dateien kopieren
                Util.Log("Schritt 4/6: Kopiere Windows und alle Daten (das dauert – je nach Datenmenge 20 min bis mehrere Stunden) …");
                string rlog = Path.Combine(Util.LogDir, "robocopy_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
                string args = snapL + @":\ " + winL + @":\ /MIR /B /COPY:DATSO /DCOPY:DAT /SL /SJ /MT:16 /R:1 /W:1 /NP /NFL /NDL /TEE " +
                              "/XD \"System Volume Information\" \"$Recycle.Bin\" " +
                              "/XF pagefile.sys hiberfil.sys swapfile.sys DumpStack.log DumpStack.log.tmp " +
                              "/LOG:\"" + rlog + "\"";
                long expected = Math.Max(1, fresh.Used - fresh.Excluded);
                var di = new DriveInfo(winL.ToString());
                long baseUsed = di.TotalSize - di.TotalFreeSpace;
                int rc = Util.Run("robocopy.exe", args, null, null, true, () =>
                {
                    var d = new DriveInfo(winL.ToString());
                    long used = d.TotalSize - d.TotalFreeSpace - baseUsed;
                    progress((int)Math.Min(99, used * 100 / expected));
                });
                Util.Log("   robocopy Exitcode " + rc + " – Protokoll: " + rlog);
                if (rc >= 8)
                    Util.Log("   ⚠ Einige Dateien konnten nicht kopiert werden (Details im robocopy-Protokoll). Fahre fort …");
                if (!File.Exists(winL + @":\Windows\System32\config\SYSTEM"))
                    throw new Exception("Windows wurde nicht vollständig kopiert – Abbruch.");

                // 5) Laufwerkszuordnung im Klon anpassen: neue Partition = C:, andere Laufwerke behalten ihre Buchstaben
                Util.Log("Schritt 5/6: Passe Laufwerkszuordnung im Klon an (neue SSD startet als C:, D:/E: … bleiben erhalten) …");
                FixMountedDevices(winL, sysL, gpt);
                if (takeWinRE) AddFirstBootCommand(winL, "PCUmzug_WinRE", @"C:\Windows\System32\reagentc.exe /enable");

                // 6) Bootfähig machen
                Util.Log("Schritt 6/6: Erstelle Bootloader …");
                int brc = Util.Run("bcdboot.exe", winL + ":\\Windows /s " + sysL + ": /f " + (gpt ? "UEFI" : "BIOS"));
                if (brc != 0) throw new Exception("bcdboot fehlgeschlagen (Code " + brc + ").");

                progress(100);
                Util.Log("════════════════════════════════════════════════════════════");
                Util.Log("✔ KLON FERTIG.  Neue SSD = Laufwerk " + winL + ": (wird beim Start von der SSD zu C:).");
                Util.Log("  Alles Nötige ist eingerichtet – die Wiederherstellungsumgebung wird beim ersten Anmelden automatisch aktiviert,");
                Util.Log("  andere Laufwerke (D:, E: …) behalten ihre Buchstaben.");
                Util.Log("  Jetzt nur noch (Hardware, geht nicht per Software):");
                Util.Log("  1. PC herunterfahren, alte Platte abklemmen (oder im BIOS die neue SSD als Startlaufwerk wählen).");
                if (gpt) Util.Log("  2. Im BIOS/UEFI: Boot-Modus = UEFI (CSM/Legacy AUS). Für Win11: TPM (PTT/fTPM) + Secure Boot AN.");
                else Util.Log("  2. Im BIOS: Legacy/CSM-Boot muss aktiv sein.");
                Util.Log("  Hinweis: Der Klon ist nicht BitLocker-verschlüsselt.");
                Util.Log("════════════════════════════════════════════════════════════");
            }
            finally
            {
                if (dosDefined)
                {
                    try { Native.DefineDosDevice(Native.DDD_REMOVE_DEFINITION | Native.DDD_RAW_TARGET_PATH | Native.DDD_EXACT_MATCH_ON_REMOVE,
                                                 snapL + ":", devPath.Replace(@"\\?\GLOBALROOT", "")); } catch { }
                }
                if (shadowId != null)
                {
                    Util.Log("Entferne Schattenkopie …");
                    try { Util.RunPS("Get-WmiObject Win32_ShadowCopy | Where-Object { $_.ID -eq '" + shadowId + "' } | ForEach-Object { $_.Delete() }", null, true); } catch { }
                }
                if (winreDisabled)
                {
                    try { Util.Run("reagentc.exe", "/enable"); } catch { }
                }
                try
                {
                    if (Directory.Exists(sysL + @":\"))
                        Diskpart("select volume " + sysL + "\r\nremove letter=" + sysL + "\r\nexit\r\n");
                }
                catch { }
            }
        }
    }
}
