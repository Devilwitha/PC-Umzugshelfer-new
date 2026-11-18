using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PCUmzug
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
        }
    }

    static class Native
    {
        public const int DDD_RAW_TARGET_PATH = 1;
        public const int DDD_REMOVE_DEFINITION = 2;
        public const int DDD_EXACT_MATCH_ON_REMOVE = 4;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool DefineDosDevice(int flags, string device, string target);

        // 1 = BIOS (Legacy/CSM), 2 = UEFI
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFirmwareType(out int firmwareType);
    }

    static class Util
    {
        public const long GiB = 1024L * 1024L * 1024L;
        public const long MiB = 1024L * 1024L;

        public static Action<string> Log = delegate { };
        public static string LogDir = Path.GetTempPath();

        static readonly object outLock = new object();

        public static Encoding Oem
        {
            get { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        }

        public static string GB(long bytes)
        {
            return (bytes / (double)GiB).ToString("0.0", CultureInfo.CurrentCulture) + " GB";
        }

        static bool IsNoise(string line)
        {
            string t = line.Trim();
            if (t.Length == 0) return true;
            if (t.IndexOf('█') >= 0 || t.IndexOf('▒') >= 0) return true; // winget Fortschrittsbalken
            if (t == "-" || t == "\\" || t == "|" || t == "/") return true;          // winget Spinner
            return false;
        }

        /// <summary>Startet ein Programm, sammelt die Ausgabe und gibt den Exitcode zurück.</summary>
        public static int Run(string file, string args, Encoding enc, List<string> output, bool echo, Action tick = null)
        {
            var psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = enc ?? Oem;
            psi.StandardErrorEncoding = enc ?? Oem;

            using (var p = new Process())
            {
                p.StartInfo = psi;
                DataReceivedEventHandler h = (s, e) =>
                {
                    if (e.Data == null) return;
                    string line = e.Data.TrimStart('﻿').TrimEnd('\r');
                    if (line.StartsWith("#< CLIXML")) return;
                    if (output != null) lock (outLock) output.Add(line);
                    if (echo && !IsNoise(line)) Log("   " + line);
                };
                p.OutputDataReceived += h;
                p.ErrorDataReceived += h;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (tick != null)
                {
                    while (!p.WaitForExit(2000)) { try { tick(); } catch { } }
                }
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        public static int Run(string file, string args)
        {
            return Run(file, args, null, null, true);
        }

        /// <summary>Führt ein PowerShell-Skript aus (Windows PowerShell 5.1).</summary>
        public static int RunPS(string script, List<string> output, bool echo)
        {
            string full =
                "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';" +
                "[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding($false);\n" +
                "try {\n" + script + "\n} catch { Write-Output ('FEHLER: ' + $_.Exception.Message); exit 1 }";
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
            return Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + b64,
                new UTF8Encoding(false), output, echo);
        }

        public static List<string> PS(string script)
        {
            var o = new List<string>();
            int rc = RunPS(script, o, false);
            if (rc != 0)
            {
                string err = string.Join(" ", o.ToArray());
                throw new Exception("PowerShell-Fehler: " + err);
            }
            return o;
        }

        public static string Q(string path)
        {
            // Laufwerkswurzel (z.B. W:\) ohne Anführungszeichen, sonst Pfad ohne abschließenden \ in "..."
            if (path.Length == 3 && path.EndsWith(":\\")) return path;
            return "\"" + path.TrimEnd('\\') + "\"";
        }

        /// <summary>Freie Laufwerksbuchstaben (von Z rückwärts).</summary>
        public static List<char> FreeLetters(int count)
        {
            var used = new HashSet<char>();
            foreach (var d in Directory.GetLogicalDrives()) used.Add(char.ToUpperInvariant(d[0]));
            var res = new List<char>();
            for (char c = 'Z'; c >= 'G' && res.Count < count; c--)
                if (!used.Contains(c)) res.Add(c);
            if (res.Count < count) throw new Exception("Nicht genügend freie Laufwerksbuchstaben.");
            return res;
        }

        public static int FirmwareType()
        {
            int t;
            try { if (Native.GetFirmwareType(out t)) return t; } catch { }
            return 0;
        }
    }
}
