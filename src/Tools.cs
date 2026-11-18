using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PCUmzug
{
    public class Win11State
    {
        public int Firmware;               // 1 = Legacy/CSM, 2 = UEFI
        public int SysDisk = -1;
        public string PartStyle = "";
        public string MediaType = "";      // HDD / SSD / Unspecified
        public string SecureBoot = "N/A";  // True / False / N/A
        public bool TpmPresent, TpmReady;
        public string TpmVersion = "", TpmMaker = "";
        public bool BitLocker;
        public string Cpu = "", CpuMaker = "";
        public bool IsAmd { get { return (CpuMaker + Cpu).IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public bool IsIntel { get { return (CpuMaker + Cpu).IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0; } }
    }

    public static class Tools
    {
        // ---------------------------------------------------------------- Windows-11-Assistent
        public static Win11State GetWin11State()
        {
            var st = new Win11State { Firmware = Util.FirmwareType() };
            const string script = @"
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
'CPU|' + $cpu.Name.Trim() + '|' + $cpu.Manufacturer
$dn = (Get-Partition -DriveLetter C).DiskNumber
$d = Get-Disk -Number $dn
$mt = ''
try { $mt = [string](Get-PhysicalDisk | Where-Object { $_.DeviceId -eq [string]$dn } | Select-Object -First 1).MediaType } catch { }
'DISK|' + $dn + '|' + $d.PartitionStyle + '|' + $mt
try { 'SB|' + (Confirm-SecureBootUEFI) } catch { 'SB|N/A' }
try {
  $t = Get-CimInstance -Namespace root\cimv2\security\microsofttpm -ClassName Win32_Tpm -ErrorAction Stop
  if ($t) { 'TPM|' + ($t.SpecVersion -split ',')[0].Trim() + '|' + $t.ManufacturerIdTxt } else { 'TPM|' }
} catch { 'TPM|' }
try { $g = Get-Tpm; 'TPMR|' + $g.TpmPresent + '|' + $g.TpmReady } catch { 'TPMR|False|False' }
try { $bl = (manage-bde -status C: | Out-String); if ($bl -match '(Protection On|Schutz ein)') { 'BL|1' } else { 'BL|0' } } catch { 'BL|0' }";
            foreach (var l in Util.PS(script))
            {
                var f = l.Split('|');
                switch (f[0])
                {
                    case "CPU": st.Cpu = f[1]; st.CpuMaker = f.Length > 2 ? f[2] : ""; break;
                    case "DISK":
                        int n; if (int.TryParse(f[1], out n)) st.SysDisk = n;
                        st.PartStyle = f[2]; st.MediaType = f.Length > 3 ? f[3] : "";
                        break;
                    case "SB": st.SecureBoot = f[1]; break;
                    case "TPM":
                        st.TpmVersion = f[1].Trim();
                        st.TpmMaker = f.Length > 2 ? f[2].Trim() : "";
                        if (st.TpmVersion.Length > 0) st.TpmPresent = true;
                        break;
                    case "TPMR":
                        if (f[1] == "True") st.TpmPresent = true;
                        st.TpmReady = f.Length > 2 && f[2] == "True";
                        break;
                    case "BL": st.BitLocker = f[1] == "1"; break;
                }
            }
            return st;
        }

        public static string TpmBiosHowTo(Win11State st)
        {
            const string amd =
                "   AMD-CPU: Unter „Advanced“ oder „Security“ → „Trusted Computing“ / „AMD fTPM Configuration“:\n" +
                "   „TPM Device Selection“ = Firmware TPM (fTPM) und „Security Device Support“ = Enabled.";
            const string intel =
                "   Intel-CPU: Unter „PCH-FW Configuration“ oder „Trusted Computing“:\n" +
                "   „Intel Platform Trust Technology (PTT)“ = Enabled und „Security Device Support“ = Enabled.";
            string which = st.IsAmd ? amd : st.IsIntel ? intel : amd + "\n" + intel;
            return "   Im BIOS von „Discrete TPM“ auf das TPM in der CPU umstellen" + (st.Cpu.Length > 0 ? " (deine CPU: " + st.Cpu + ")" : "") + ":\n" +
                   which + "\n   Mit F10 speichern.";
        }

        const string RecheckTask = "BolliSoft Win11-Check";

        /// <summary>Startet das Programm nach dem nächsten Anmelden automatisch (mit Adminrechten) und prüft erneut.</summary>
        public static void ScheduleWin11Recheck(string exe)
        {
            string user = (Environment.UserDomainName + "\\" + Environment.UserName).Replace("'", "''");
            int rc = Util.RunPS(
                "$a = New-ScheduledTaskAction -Execute '" + exe.Replace("'", "''") + "' -Argument '--win11'\n" +
                "$t = New-ScheduledTaskTrigger -AtLogOn -User '" + user + "'\n" +
                "$p = New-ScheduledTaskPrincipal -UserId '" + user + "' -LogonType Interactive -RunLevel Highest\n" +
                "Register-ScheduledTask -TaskName '" + RecheckTask + "' -Action $a -Trigger $t -Principal $p -Force | Out-Null\n'OK'", null, false);
            if (rc != 0) throw new Exception("Automatischer Neustart des Assistenten konnte nicht eingerichtet werden.");
        }

        public static void RemoveWin11Recheck()
        {
            try { Util.RunPS("Unregister-ScheduledTask -TaskName '" + RecheckTask + "' -Confirm:$false -ErrorAction SilentlyContinue; 'OK'", null, false); } catch { }
        }

        /// <summary>Stößt die Windows-11-Kompatibilitätsprüfung von Windows Update neu an.</summary>
        public static void RefreshCompatCheck()
        {
            try { Util.Run("schtasks.exe", "/run /tn \"\\Microsoft\\Windows\\Application Experience\\Microsoft Compatibility Appraiser\"", null, null, false); } catch { }
        }

        /// <summary>Lädt den offiziellen Windows-11-Installationsassistenten von Microsoft und startet ihn.</summary>
        public static void StartWin11InstallAssistant()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) dir = Path.GetTempPath();
            string file = Path.Combine(dir, "Windows11InstallationAssistant.exe");
            Util.Log("Lade Windows-11-Installationsassistent von Microsoft herunter …");
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;
            using (var wc = new System.Net.WebClient())
                wc.DownloadFile("https://go.microsoft.com/fwlink/?linkid=2171764", file);
            Util.Log("✔ Gespeichert: " + file + " – wird gestartet.");
            System.Diagnostics.Process.Start(file);
        }

        // ---------------------------------------------------------------- Windows 11 / UEFI
        // ---------------------------------------------------------------- Windows 11 / UEFI
        public static string Win11Status(out int systemDisk, out string partStyle)
        {
            var sb = new StringBuilder();
            int fw = Util.FirmwareType();
            const string script = @"
$os = Get-CimInstance Win32_OperatingSystem
'OS|' + $os.Caption + ' (Build ' + $os.BuildNumber + ')'
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
'CPU|' + $cpu.Name.Trim()
'RAM|' + [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
$dn = (Get-Partition -DriveLetter C).DiskNumber
$d = Get-Disk -Number $dn
'DISK|' + $dn + '|' + $d.PartitionStyle + '|' + $d.FriendlyName + '|' + [math]::Round($d.Size / 1GB)
try { $sb = Confirm-SecureBootUEFI; 'SB|' + $sb } catch { 'SB|N/A' }
try {
  $t = Get-CimInstance -Namespace root\cimv2\security\microsofttpm -ClassName Win32_Tpm -ErrorAction Stop
  if ($t) { 'TPM|' + ($t.SpecVersion -split ',')[0].Trim() + '|' + $t.IsEnabled_InitialValue } else { 'TPM|none' }
} catch { 'TPM|none' }
try { $bl = (manage-bde -status C: | Out-String); if ($bl -match '(Protection On|Schutz ein)') { 'BL|on' } else { 'BL|off' } } catch { 'BL|?' }";
            var lines = Util.PS(script);
            systemDisk = -1; partStyle = "";
            var issues = new List<string>();
            foreach (var l in lines)
            {
                var f = l.Split('|');
                switch (f[0])
                {
                    case "OS": sb.AppendLine("Windows:            " + f[1]); break;
                    case "CPU": sb.AppendLine("Prozessor:          " + f[1] + "   (Win11 braucht Intel ab 8. Gen. / AMD Ryzen ab 2000)"); break;
                    case "RAM":
                        sb.AppendLine("Arbeitsspeicher:    " + f[1] + " GB");
                        double ram; double.TryParse(f[1].Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out ram);
                        if (ram > 0 && ram < 3.8) issues.Add("Mindestens 4 GB RAM nötig.");
                        break;
                    case "DISK":
                        systemDisk = int.Parse(f[1]); partStyle = f[2];
                        sb.AppendLine("Systemdatenträger:  Nr. " + f[1] + " – " + f[3] + " – " + f[4] + " GB – Partitionsstil: " + f[2]);
                        if (f[2] != "GPT") issues.Add("Datenträger ist " + f[2] + " → mit „In GPT konvertieren“ (MBR2GPT) umstellen.");
                        break;
                    case "SB":
                        if (f[1] == "True") sb.AppendLine("Secure Boot:        AN ✔");
                        else if (f[1] == "False") { sb.AppendLine("Secure Boot:        AUS"); issues.Add("Secure Boot im UEFI-Setup aktivieren."); }
                        else { sb.AppendLine("Secure Boot:        nicht verfügbar (Legacy/CSM-Modus)"); }
                        break;
                    case "TPM":
                        if (f[1] == "none") { sb.AppendLine("TPM:                nicht gefunden ✘"); issues.Add("TPM im BIOS aktivieren (Intel: PTT, AMD: fTPM)."); }
                        else
                        {
                            sb.AppendLine("TPM:                Version " + f[1] + (f.Length > 2 && f[2] == "True" ? " – aktiviert" : ""));
                            if (!f[1].StartsWith("2")) issues.Add("Windows 11 braucht TPM 2.0.");
                        }
                        break;
                    case "BL":
                        sb.AppendLine("BitLocker auf C:    " + (f[1] == "on" ? "AKTIV – vor BIOS-Änderungen pausieren!" : "aus / nicht aktiv"));
                        break;
                    default:
                        if (l.StartsWith("FEHLER")) sb.AppendLine(l);
                        break;
                }
            }
            string fwText = fw == 2 ? "UEFI ✔" : fw == 1 ? "Legacy BIOS / CSM ✘" : "unbekannt";
            sb.Insert(0, "Startmodus:         " + fwText + Environment.NewLine);
            if (fw == 1) issues.Insert(0, "PC startet im Legacy/CSM-Modus → erst MBR2GPT, dann im BIOS CSM AUS / UEFI AN.");

            sb.AppendLine();
            if (issues.Count == 0) sb.AppendLine("ERGEBNIS: ✔ Startmodus/Datenträger sind bereit für Windows 11.");
            else
            {
                sb.AppendLine("TO-DO für Windows 11:");
                int i = 1;
                foreach (var s in issues) sb.AppendLine("  " + (i++) + ". " + s);
            }
            sb.AppendLine();
            sb.AppendLine("Ablauf CSM → UEFI:  1) BitLocker pausieren   2) MBR2GPT prüfen   3) In GPT konvertieren");
            sb.AppendLine("                    4) Neustart ins BIOS → CSM AUS, Boot-Modus UEFI, TPM + Secure Boot AN");
            return sb.ToString();
        }

        public static void Mbr2Gpt(int disk, bool convert)
        {
            string args = (convert ? "/convert" : "/validate") + " /disk:" + disk + " /allowFullOS";
            int rc = Util.Run("mbr2gpt.exe", args);
            if (rc == 0)
            {
                if (convert)
                {
                    Util.Log("✔ Konvertierung erfolgreich!");
                    Util.Log("  JETZT: Neustart → BIOS/UEFI-Setup öffnen (Entf/F2) → CSM/Legacy AUS, Boot-Modus UEFI,");
                    Util.Log("  TPM (PTT/fTPM) und Secure Boot AN. Sonst startet Windows nicht mehr!");
                }
                else Util.Log("✔ Datenträger kann konvertiert werden.");
            }
            else
                throw new Exception("MBR2GPT meldet Fehler (Code " + rc + "). Häufige Ursachen: mehr als 3 Partitionen, " +
                                    "kein freier Platz für EFI-Partition, Datenträger ist bereits GPT.");
        }

        // ---------------------------------------------------------------- WinRE / Platz schaffen
        /// <summary>
        /// Liegt Winre.wim noch in System32\Recovery, ist die Wiederherstellungsumgebung deaktiviert
        /// (typisch direkt nach dem Klonen) – dann automatisch aktivieren.
        /// </summary>
        public static void EnsureWinRE()
        {
            try
            {
                string wim = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"Recovery\Winre.wim");
                if (!File.Exists(wim)) return;
                Util.Log("Wiederherstellungsumgebung (WinRE) ist deaktiviert – wird automatisch aktiviert …");
                int rc = Util.Run("reagentc.exe", "/enable", null, null, false);
                Util.Log(rc == 0 ? "✔ WinRE aktiviert." : "⚠ WinRE konnte nicht aktiviert werden (Code " + rc + ").");
            }
            catch { }
        }

        public static bool HibernationOn()
        {
            try { return File.Exists(@"C:\hiberfil.sys"); } catch { return false; }
        }

        /// <summary>Gibt unverschiebbare Bereiche auf C: frei, damit Windows die Partition weiter verkleinern kann.</summary>
        public static void FreeSpaceForShrink(bool deleteRestorePoints)
        {
            Util.Log("Schalte Ruhezustand vorübergehend aus (hiberfil.sys wird entfernt) …");
            Util.Run("powercfg.exe", "/hibernate off");
            if (deleteRestorePoints)
            {
                Util.Log("Lösche alte Wiederherstellungspunkte / Schattenkopien auf C: …");
                Util.Run("vssadmin.exe", "delete shadows /for=C: /all /quiet");
            }
            Util.Log("Optimiere C: (Defrag/Trim, damit Daten am Ende der Partition freigegeben werden) …");
            Util.Run("defrag.exe", "C: /O /U", null, null, false);
        }

        // ---------------------------------------------------------------- BitLocker
        public static void SuspendBitLocker()
        {
            int rc = Util.Run("manage-bde.exe", "-protectors -disable C: -RebootCount 3");
            if (rc != 0) Util.Log("Hinweis: BitLocker ist evtl. nicht aktiv oder nicht verfügbar (Code " + rc + ").");
            else Util.Log("✔ BitLocker für die nächsten 3 Neustarts pausiert.");
        }

        public static void SaveBitLockerKeys(string file)
        {
            var sb = new StringBuilder();
            sb.AppendLine("BitLocker-Wiederherstellungsschlüssel – " + Environment.MachineName + " – " + DateTime.Now);
            sb.AppendLine("SICHER AUFBEWAHREN (nicht auf dem verschlüsselten Laufwerk selbst)!");
            sb.AppendLine();
            foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed))
            {
                var o = new List<string>();
                try { Util.Run("manage-bde.exe", "-protectors -get " + d.Name.TrimEnd('\\'), null, o, false); }
                catch (Exception ex) { o.Add("Fehler: " + ex.Message); }
                sb.AppendLine("===== " + d.Name + " =====");
                foreach (var l in o) sb.AppendLine(l);
                sb.AppendLine();
            }
            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
            Util.Log("✔ Gespeichert: " + file);
        }

        // ---------------------------------------------------------------- Treiber
        public static void ExportDrivers(string folder)
        {
            string dir = Path.Combine(folder, "Treiber");
            Directory.CreateDirectory(dir);
            Util.Log("Exportiere alle Drittanbieter-Treiber nach " + dir + " …");
            int rc = Util.Run("pnputil.exe", "/export-driver * \"" + dir + "\"", null, null, false);
            Util.Log(rc == 0 ? "✔ Treiber exportiert." : "⚠ pnputil Code " + rc);
        }

        public static void ImportDrivers(string folder)
        {
            Util.Log("Installiere Treiber aus " + folder + " …");
            int rc = Util.Run("pnputil.exe", "/add-driver \"" + Path.Combine(folder, "*.inf") + "\" /subdirs /install");
            Util.Log("pnputil Code " + rc + (rc == 3010 ? " (Neustart erforderlich)" : ""));
        }

        // ---------------------------------------------------------------- Wiederherstellungspunkt
        public static void CreateRestorePoint()
        {
            int rc = Util.RunPS(@"
New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore' -Name SystemRestorePointCreationFrequency -Value 0 -PropertyType DWord -Force | Out-Null
Enable-ComputerRestore -Drive 'C:\'
Checkpoint-Computer -Description 'PC-Umzugshelfer: vor Aufruestung' -RestorePointType MODIFY_SETTINGS
'Wiederherstellungspunkt erstellt.'", null, true);
            if (rc != 0) throw new Exception("Wiederherstellungspunkt konnte nicht erstellt werden.");
        }

        // ---------------------------------------------------------------- Benutzerdaten
        static List<KeyValuePair<string, string>> UserFolders()
        {
            string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var l = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                new KeyValuePair<string, string>("Dokumente", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                new KeyValuePair<string, string>("Bilder", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                new KeyValuePair<string, string>("Musik", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
                new KeyValuePair<string, string>("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
                new KeyValuePair<string, string>("Downloads", Path.Combine(prof, "Downloads")),
                new KeyValuePair<string, string>("Favoriten", Environment.GetFolderPath(Environment.SpecialFolder.Favorites)),
                new KeyValuePair<string, string>("AppData_Roaming", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
            };
            return l.Where(x => !string.IsNullOrEmpty(x.Value) && Directory.Exists(x.Value)).ToList();
        }

        static int Robo(string from, string to)
        {
            return Util.Run("robocopy.exe", Util.Q(from) + " " + Util.Q(to) +
                " /E /XJ /R:1 /W:1 /MT:8 /NP /NFL /NDL /XF desktop.ini /XD Temp \"Temporary Internet Files\" Cache", null, null, true);
        }

        public static void BackupUserData(string folder)
        {
            string dst = Path.Combine(folder, "Benutzerdaten_" + Environment.UserName);
            foreach (var f in UserFolders())
            {
                Util.Log("Sichere " + f.Key + " (" + f.Value + ") …");
                int rc = Robo(f.Value, Path.Combine(dst, f.Key));
                if (rc >= 8) Util.Log("⚠ Fehler beim Kopieren von " + f.Key + " (Code " + rc + ")");
            }
            Util.Log("✔ Benutzerdaten gesichert in " + dst);
        }

        public static void RestoreUserData(string backupFolder)
        {
            foreach (var f in UserFolders())
            {
                string from = Path.Combine(backupFolder, f.Key);
                if (!Directory.Exists(from)) continue;
                Util.Log("Stelle " + f.Key + " wieder her → " + f.Value + " …");
                Robo(from, f.Value);
            }
            Util.Log("✔ Wiederherstellung abgeschlossen.");
        }

        // ---------------------------------------------------------------- WLAN
        public static void ExportWifi(string folder)
        {
            string dir = Path.Combine(folder, "WLAN");
            Directory.CreateDirectory(dir);
            Util.Run("netsh.exe", "wlan export profile key=clear folder=\"" + dir + "\"");
            Util.Log("✔ WLAN-Profile exportiert (enthält Passwörter im Klartext!): " + dir);
        }

        public static void ImportWifi(string folder)
        {
            var files = Directory.GetFiles(folder, "*.xml", SearchOption.AllDirectories);
            foreach (var f in files) Util.Run("netsh.exe", "wlan add profile filename=\"" + f + "\" user=all");
            Util.Log("✔ " + files.Length + " WLAN-Profil(e) importiert.");
        }

        // ---------------------------------------------------------------- Systeminfo / Lizenz
        public static string SystemInfo()
        {
            const string script = @"
$cs = Get-CimInstance Win32_ComputerSystem; $bb = Get-CimInstance Win32_BaseBoard; $bios = Get-CimInstance Win32_BIOS; $os = Get-CimInstance Win32_OperatingSystem
'Computer:   ' + $cs.Name
'Hersteller: ' + $cs.Manufacturer + ' ' + $cs.Model
'Mainboard:  ' + $bb.Manufacturer + ' ' + $bb.Product
'BIOS:       ' + $bios.Manufacturer + ' ' + $bios.SMBIOSBIOSVersion
'Windows:    ' + $os.Caption + ' ' + $os.Version
''
'--- CPU ---'
Get-CimInstance Win32_Processor | ForEach-Object { $_.Name.Trim() + ' | Kerne: ' + $_.NumberOfCores + ' | Threads: ' + $_.NumberOfLogicalProcessors }
'--- RAM ---'
Get-CimInstance Win32_PhysicalMemory | ForEach-Object { $_.DeviceLocator + ' | ' + [math]::Round($_.Capacity / 1GB) + ' GB | ' + $_.ConfiguredClockSpeed + ' MHz | ' + $_.Manufacturer + ' ' + $_.PartNumber }
'--- Grafik ---'
Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name + ' | Treiber ' + $_.DriverVersion }
'--- Datenträger ---'
Get-Disk | ForEach-Object { [string]$_.Number + ': ' + $_.FriendlyName + ' | ' + [math]::Round($_.Size / 1GB) + ' GB | ' + $_.PartitionStyle + ' | ' + $_.BusType }
'--- Laufwerke ---'
Get-Volume | Where-Object { [string]$_.DriveLetter -match '^[A-Z]$' } | ForEach-Object { [string]$_.DriveLetter + ': ' + $_.FileSystemLabel + ' | ' + $_.FileSystem + ' | ' + [math]::Round($_.SizeRemaining / 1GB, 1) + ' GB frei von ' + [math]::Round($_.Size / 1GB, 1) + ' GB' }
'--- Netzwerk ---'
Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True' | ForEach-Object { $_.Name + ' | MAC ' + $_.MACAddress }";
            return string.Join(Environment.NewLine, Util.PS(script).ToArray());
        }

        public static string LicenseInfo()
        {
            const string script = @"
$k = (Get-CimInstance SoftwareLicensingService).OA3xOriginalProductKey
if ($k) { 'Im BIOS/UEFI hinterlegter Windows-Key: ' + $k } else { 'Kein Windows-Key im BIOS/UEFI hinterlegt (digitale Lizenz oder Retail-Key).' }
$st = @('Nicht lizenziert','Lizenziert','Kulanzzeit','Kulanzzeit','Nicht original','Benachrichtigung','Erweiterte Kulanz')
Get-CimInstance SoftwareLicensingProduct -Filter 'PartialProductKey IS NOT NULL' | Where-Object { $_.Name -like 'Windows*' } | ForEach-Object {
  'Produkt:    ' + $_.Name
  'Kanal:      ' + $_.Description
  'Teil-Key:   *****-' + $_.PartialProductKey
  'Status:     ' + $st[[int]$_.LicenseStatus]
}
''
'TIPP: Vor einem Mainboard-Wechsel unter Einstellungen > System > Aktivierung die Lizenz mit dem Microsoft-Konto verknüpfen.'
'Danach auf dem neuen Board: Aktivierung > Problembehandlung > ""Ich habe kürzlich die Hardware gewechselt"".'";
            return string.Join(Environment.NewLine, Util.PS(script).ToArray());
        }
    }
}
