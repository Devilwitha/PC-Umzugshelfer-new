using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace PCUmzug
{
    public class AppEntry
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        public string InstallLocation { get; set; }
        public string WingetId { get; set; }
        [ScriptIgnore] public bool Installed { get; set; }
        [ScriptIgnore] public string Status { get; set; }
    }

    public class AppListFile
    {
        public string Tool { get; set; }
        public int FormatVersion { get; set; }
        public string Computer { get; set; }
        public string Created { get; set; }
        public string Windows { get; set; }
        public List<AppEntry> Programs { get; set; }
    }

    /// <summary>Momentaufnahme des aktuell installierten Zustands (für Statusvergleich).</summary>
    public class InstalledSnapshot
    {
        public HashSet<string> Ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> NameKeys = new HashSet<string>();
    }

    public static class ProgramManager
    {
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        // ---------------------------------------------------------------- Scan
        public static List<AppEntry> ScanRegistry()
        {
            var result = new List<AppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sources = new[]
            {
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64),
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32),
                Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64)
            };
            foreach (var src in sources)
            {
                try
                {
                    using (var bk = RegistryKey.OpenBaseKey(src.Item1, src.Item2))
                    using (var k = bk.OpenSubKey(UninstallKey))
                    {
                        if (k == null) continue;
                        foreach (var sub in k.GetSubKeyNames())
                        {
                            using (var e = k.OpenSubKey(sub))
                            {
                                if (e == null) continue;
                                string name = S(e.GetValue("DisplayName")).Trim();
                                if (name.Length == 0) continue;
                                if (I(e.GetValue("SystemComponent")) == 1) continue;
                                if (S(e.GetValue("ParentKeyName")).Length > 0) continue;
                                string rt = S(e.GetValue("ReleaseType"));
                                if (rt == "Update" || rt == "Hotfix" || rt == "Security Update") continue;
                                if (Regex.IsMatch(name, @"\(KB\d+\)")) continue;
                                string ver = S(e.GetValue("DisplayVersion"));
                                if (!seen.Add(name + "|" + ver)) continue;
                                result.Add(new AppEntry
                                {
                                    Name = name,
                                    Version = ver,
                                    Publisher = S(e.GetValue("Publisher")),
                                    InstallLocation = DerivePath(S(e.GetValue("InstallLocation")),
                                                                 S(e.GetValue("DisplayIcon")),
                                                                 S(e.GetValue("UninstallString"))),
                                    WingetId = ""
                                });
                            }
                        }
                    }
                }
                catch (Exception ex) { Util.Log("Registry-Fehler: " + ex.Message); }
            }
            return result;
        }

        static string S(object o) { return o == null ? "" : o.ToString(); }
        static int I(object o)
        {
            if (o is int) return (int)o;
            int v; return int.TryParse(S(o), out v) ? v : 0;
        }

        static readonly Regex PathRx = new Regex(@"^\s*""?([A-Za-z]:\\[^"",]+?\.(exe|ico|dll))", RegexOptions.IgnoreCase);

        static string DerivePath(string loc, string icon, string uninst)
        {
            string p = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(loc)) p = loc.Trim().Trim('"');
                else
                {
                    foreach (var c in new[] { icon, uninst })
                    {
                        if (string.IsNullOrEmpty(c) || c.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        var m = PathRx.Match(c);
                        if (m.Success) { p = Path.GetDirectoryName(m.Groups[1].Value); break; }
                    }
                }
                if (string.IsNullOrEmpty(p)) return "";
                p = p.TrimEnd('\\');
                // Deinstallations-Unterordner -> Programmordner
                string last = Path.GetFileName(p).ToLowerInvariant();
                if (last.StartsWith("unins") || last == "uninstall" || last == "_uninst")
                    p = Path.GetDirectoryName(p) ?? p;
                if (p.Length == 2) p += "\\";
                string low = p.ToLowerInvariant();
                if (low.Contains(@"\package cache") || low.Contains(@"\windows\installer") || low.Contains(@"\temp\") ||
                    low.Contains(@"installshield installation information") || low.EndsWith(@"\windows\system32"))
                    return "";
                return p;
            }
            catch { return ""; }
        }

        // ---------------------------------------------------------------- winget
        static bool? wingetOk;
        static string wingetExe = "winget";

        /// <summary>Pfad zu winget.exe (nach WingetAvailable/EnsureWinget gültig).</summary>
        public static string WingetExe { get { return wingetExe; } }

        static List<string> WingetCandidates()
        {
            var l = new List<string> { "winget" };
            try { l.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe")); } catch { }
            try
            {
                string wa = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                foreach (var d in Directory.GetDirectories(wa, "Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe").OrderByDescending(x => x))
                    l.Add(Path.Combine(d, "winget.exe"));
            }
            catch { }
            return l;
        }

        public static bool WingetAvailable()
        {
            if (wingetOk.HasValue) return wingetOk.Value;
            wingetOk = false;
            foreach (var exe in WingetCandidates())
            {
                try
                {
                    if (exe != "winget" && !File.Exists(exe)) continue;
                    if (Util.Run(exe, "--version", Encoding.UTF8, new List<string>(), false) == 0) { wingetExe = exe; wingetOk = true; break; }
                }
                catch { }
            }
            return wingetOk.Value;
        }

        /// <summary>Prüft winget und richtet es bei Bedarf automatisch ein (ohne Microsoft Store).</summary>
        public static bool EnsureWinget()
        {
            if (WingetAvailable()) return true;
            Util.Log("winget fehlt – wird automatisch eingerichtet …");
            try { Util.RunPS("Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe; 'App-Installer registriert.'", null, true); } catch { }
            wingetOk = null;
            if (WingetAvailable()) { Util.Log("✔ winget ist jetzt verfügbar."); return true; }

            Util.Log("Lade winget über das offizielle Microsoft-Modul (Microsoft.WinGet.Client) herunter – das kann einige Minuten dauern …");
            try
            {
                Util.RunPS(@"
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force | Out-Null
Install-Module -Name Microsoft.WinGet.Client -Force -AllowClobber -Repository PSGallery -Scope AllUsers
Import-Module Microsoft.WinGet.Client -Force
Repair-WinGetPackageManager -AllUsers -Force -Latest
'winget installiert.'", null, true);
            }
            catch (Exception ex) { Util.Log("   " + ex.Message); }
            wingetOk = null;
            bool ok = WingetAvailable();
            Util.Log(ok ? "✔ winget ist jetzt verfügbar." : "✘ winget konnte nicht eingerichtet werden (Internetverbindung?).");
            return ok;
        }

        /// <summary>
        /// Sucht per „winget search“ automatisch die passende Paket-ID zu einem Programmnamen.
        /// Gibt nur eindeutige Treffer zurück, damit nie ein falsches Programm installiert wird.
        /// </summary>
        public static string FindWingetId(string name)
        {
            string q = CleanName(name);
            string key = Norm(q);
            if (key.Length < 2 || !WingetAvailable()) return null;
            var o = new List<string>();
            try
            {
                Util.Run(wingetExe, "search \"" + q.Replace("\"", "") + "\" --source winget --accept-source-agreements --disable-interactivity",
                         Encoding.UTF8, o, false);
            }
            catch { return null; }

            int sep = -1;
            for (int i = 1; i < o.Count; i++)
            {
                string t = o[i].Trim();
                if (t.Length >= 10 && t.Trim('-').Length == 0) { sep = i; break; }
            }
            if (sep < 1) return null;
            string header = o[sep - 1];
            int cut = Math.Max(header.LastIndexOf('\r'), header.LastIndexOf('\b'));
            int shift = cut + 1;
            header = header.Substring(shift);
            var starts = new List<int>();
            for (int i = 0; i < header.Length; i++)
                if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) starts.Add(i);
            if (starts.Count < 3) return null;

            var exact = new List<string>();
            var partial = new List<string>();
            for (int i = sep + 1; i < o.Count; i++)
            {
                string row = o[i];
                if (row.Length <= starts[1]) continue;
                string rName = row.Substring(0, starts[1]).Trim();
                string rId = row.Substring(starts[1]).TrimStart().Split(' ')[0].Trim();
                if (!Regex.IsMatch(rId, @"^[\w\-+]+(\.[\w\-+]+)+$")) continue;
                bool truncated = rName.EndsWith("…") || rName.EndsWith("...");
                string rk = Norm(CleanName(rName.TrimEnd('…', '.')));
                string idRest = Norm(rId.Substring(rId.IndexOf('.') + 1));
                if (rk == key || idRest == key || Norm(rId) == key) exact.Add(rId);
                else if (truncated && rk.Length >= 8 && key.StartsWith(rk)) partial.Add(rId);
            }
            exact = exact.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (exact.Count >= 1) return exact.OrderBy(x => x.Length).First();
            partial = partial.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return partial.Count == 1 ? partial[0] : null;
        }

        public static List<string> GetWingetIds()
        {
            var ids = new List<string>();
            if (!WingetAvailable()) return ids;
            string tmp = Path.Combine(Path.GetTempPath(), "pcumzug_winget_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Util.Run(wingetExe, "export -o \"" + tmp + "\" --accept-source-agreements --disable-interactivity", Encoding.UTF8, new List<string>(), false);
                if (File.Exists(tmp))
                    foreach (Match m in Regex.Matches(File.ReadAllText(tmp), "\"PackageIdentifier\"\\s*:\\s*\"([^\"]+)\""))
                        ids.Add(m.Groups[1].Value);
            }
            catch (Exception ex) { Util.Log("winget export fehlgeschlagen: " + ex.Message); }
            finally { try { File.Delete(tmp); } catch { } }
            return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        /// <summary>Entfernt Versionsnummern, Architekturangaben und Klammern: "7-Zip 23.01 (x64)" -> "7-Zip".</summary>
        public static string CleanName(string s)
        {
            s = s ?? "";
            s = Regex.Replace(s, @"\([^)]*\)", " ");
            s = Regex.Replace(s, @"\bv?\d+(\.\d+)+[\w\-]*", " ");
            s = Regex.Replace(s, @"\b(x64|x86|64-bit|32-bit|amd64|arm64)\b", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '–', ',');
            return s;
        }

        public static string NameKey(string name) { return Norm(CleanName(name)); }

        /// <summary>Ordnet winget-IDs den Registry-Einträgen zu; nicht zuordenbare IDs werden als eigene Einträge angehängt.</summary>
        public static void AssignIds(List<AppEntry> entries, List<string> ids)
        {
            var free = entries.Where(e => string.IsNullOrEmpty(e.WingetId)).ToList();
            var leftover = new List<string>();
            foreach (var id in ids.OrderByDescending(x => x.Length))
            {
                if (entries.Any(e => string.Equals(e.WingetId, id, StringComparison.OrdinalIgnoreCase))) continue;
                string[] parts = id.Split('.');
                string pub = Norm(parts[0]);
                string rest = parts.Length > 1 ? Norm(string.Join("", parts, 1, parts.Length - 1)) : pub;
                AppEntry best = null; int bestScore = 0;
                foreach (var e in free)
                {
                    string n = Norm(e.Name.Replace("&", "and"));
                    int score = 0;
                    if (rest.Length >= 2 && n.Contains(rest)) score = 3;
                    else if (parts.Length > 1 && parts.Skip(1).All(p => Norm(p).Length == 0 || n.Contains(Norm(p)))) score = 2;
                    if (score == 0) continue;
                    if (pub.Length >= 2 && (n.Contains(pub) || Norm(e.Publisher).Contains(pub))) score++;
                    if (score > bestScore || (score == bestScore && best != null && e.Name.Length < best.Name.Length))
                    { best = e; bestScore = score; }
                }
                if (best != null && bestScore >= 3) { best.WingetId = id; free.Remove(best); }
                else leftover.Add(id);
            }
            foreach (var id in leftover)
                entries.Add(new AppEntry { Name = id, Version = "", Publisher = "", InstallLocation = "", WingetId = id });
        }

        public static List<AppEntry> ScanAll()
        {
            Util.Log("Lese installierte Programme aus der Registry …");
            var list = ScanRegistry();
            Util.Log(list.Count + " Programme in der Registry gefunden.");
            if (EnsureWinget())
            {
                Util.Log("Ermittle winget-Paket-IDs (kann etwas dauern) …");
                var ids = GetWingetIds();
                Util.Log(ids.Count + " winget-Pakete erkannt.");
                AssignIds(list, ids);
            }
            else Util.Log("winget nicht gefunden – Liste wird ohne winget-IDs gespeichert.");
            foreach (var a in list) { a.Installed = true; a.Status = "installiert"; }
            return list.OrderBy(a => a.Name).ToList();
        }

        public static InstalledSnapshot Snapshot()
        {
            var snap = new InstalledSnapshot();
            foreach (var c in ScanRegistry())
            {
                string k = NameKey(c.Name);
                if (k.Length >= 2) snap.NameKeys.Add(k);
            }
            foreach (var id in GetWingetIds()) snap.Ids.Add(id);
            return snap;
        }

        public static void UpdateStatus(List<AppEntry> list, InstalledSnapshot snap)
        {
            foreach (var e in list)
            {
                bool byId = !string.IsNullOrEmpty(e.WingetId) && snap.Ids.Contains(e.WingetId);
                string key = NameKey(e.Name);
                bool byName = key.Length >= 2 && snap.NameKeys.Contains(key);
                e.Installed = byId || byName;
                if (e.Installed) e.Status = "installiert";
                else if (!string.IsNullOrEmpty(e.InstallLocation) && SafeDirExists(e.InstallLocation) && e.InstallLocation.Length > 3)
                    e.Status = "FEHLT (Ordner vorhanden)";
                else e.Status = "FEHLT";
            }
        }

        static bool SafeDirExists(string p) { try { return Directory.Exists(p); } catch { return false; } }

        // ---------------------------------------------------------------- Installation
        static readonly int[] OkCodes =
        {
            0, 3010, 1641,
            unchecked((int)0x8A15002B), // keine anwendbare Aktualisierung (bereits installiert)
            unchecked((int)0x8A150061), // Paket bereits installiert
            unchecked((int)0x8A150109)  // Neustart erforderlich
        };

        /// <summary>
        /// Installiert mit automatischen Ausweichversuchen: ohne festen Pfad, dann mit automatisch gesuchter winget-ID.
        /// </summary>
        public static bool InstallAuto(AppEntry e, bool useLocation)
        {
            bool locUsed;
            if (Install(e, useLocation, out locUsed)) return true;
            if (locUsed)
            {
                Util.Log("   Neuer Versuch im Standardpfad …");
                if (Install(e, false, out locUsed)) return true;
            }
            Util.Log("   Suche automatisch nach dem passenden winget-Paket …");
            string id = FindWingetId(e.Name);
            if (id == null || string.Equals(id, e.WingetId, StringComparison.OrdinalIgnoreCase))
            {
                Util.Log("   Kein eindeutiges winget-Paket gefunden.");
                return false;
            }
            Util.Log("   Gefunden: " + id);
            string old = e.WingetId;
            e.WingetId = id;
            if (Install(e, useLocation, out locUsed)) return true;
            if (locUsed && Install(e, false, out locUsed)) return true;
            e.WingetId = old;
            return false;
        }

        public static bool Install(AppEntry e, bool useLocation)
        {
            bool locUsed;
            return Install(e, useLocation, out locUsed);
        }

        public static bool Install(AppEntry e, bool useLocation, out bool locationUsed)
        {
            locationUsed = false;
            var sb = new StringBuilder("install ");
            if (!string.IsNullOrEmpty(e.WingetId))
                sb.Append("--id \"" + e.WingetId + "\" --exact ");
            else
            {
                string q = CleanName(e.Name);
                if (q.Length < 2) { Util.Log("   übersprungen – kein brauchbarer Name."); return false; }
                sb.Append("--name \"" + q.Replace("\"", "") + "\" --exact ");
            }
            sb.Append("--silent --accept-package-agreements --accept-source-agreements --disable-interactivity ");

            string loc = (e.InstallLocation ?? "").Trim();
            if (useLocation && loc.Length > 3)
            {
                string root = null;
                try { root = Path.GetPathRoot(loc); } catch { }
                if (root == null || !Directory.Exists(root))
                    Util.Log("   Hinweis: Laufwerk " + root + " existiert nicht – Standardpfad wird verwendet.");
                else if (loc.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0)
                    { /* Store-Apps haben festen Pfad */ }
                else
                {
                    sb.Append("--location \"" + loc.TrimEnd('\\') + "\" ");
                    locationUsed = true;
                }
            }

            int rc;
            try { rc = Util.Run(wingetExe, sb.ToString(), Encoding.UTF8, null, true); }
            catch (Exception ex) { Util.Log("   winget-Fehler: " + ex.Message); return false; }

            bool ok = OkCodes.Contains(rc);
            Util.Log(ok ? "   ✔ installiert" : "   ✘ fehlgeschlagen (Code 0x" + rc.ToString("X8") + ")");
            return ok;
        }

        // ---------------------------------------------------------------- Datei
        public static void Save(string path, List<AppEntry> list)
        {
            var f = new AppListFile
            {
                Tool = Brand.Product + " (" + Brand.UrlText + ")",
                FormatVersion = 1,
                Computer = Environment.MachineName,
                Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Windows = Environment.OSVersion.VersionString,
                Programs = list.OrderBy(a => a.Name).ToList()
            };
            var js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            File.WriteAllText(path, PrettyJson(js.Serialize(f)), new UTF8Encoding(false));
        }

        public static List<AppEntry> Load(string path)
        {
            var js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            var f = js.Deserialize<AppListFile>(File.ReadAllText(path, Encoding.UTF8));
            if (f == null || f.Programs == null) throw new Exception("Die Datei enthält keine Programmliste.");
            Util.Log("Liste von PC \"" + f.Computer + "\" vom " + f.Created + " (" + f.Programs.Count + " Programme).");
            foreach (var a in f.Programs)
            {
                a.Name = a.Name ?? ""; a.Version = a.Version ?? ""; a.Publisher = a.Publisher ?? "";
                a.InstallLocation = a.InstallLocation ?? ""; a.WingetId = a.WingetId ?? "";
            }
            return f.Programs.Where(a => a.Name.Length > 0).ToList();
        }

        static string PrettyJson(string json)
        {
            var sb = new StringBuilder();
            int ind = 0; bool q = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (q)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                    else if (c == '"') q = false;
                    continue;
                }
                switch (c)
                {
                    case '"': q = true; sb.Append(c); break;
                    case '{': case '[': sb.Append(c).AppendLine(); ind++; sb.Append(' ', ind * 2); break;
                    case '}': case ']': sb.AppendLine(); ind--; sb.Append(' ', ind * 2); sb.Append(c); break;
                    case ',': sb.Append(c).AppendLine(); sb.Append(' ', ind * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
