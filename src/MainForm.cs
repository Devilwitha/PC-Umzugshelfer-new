using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace PCUmzug
{
    public class MainForm : Form
    {
        TextBox logBox;
        ProgressBar progress;
        Label statusLbl;
        bool busy;
        volatile bool cancelRequested;
        readonly List<Control> jobControls = new List<Control>();
        readonly object logLock = new object();
        string logFile;

        // Tab Programme
        ListView lv;
        CheckBox chkLocation;
        Label lblListInfo;
        List<AppEntry> apps = new List<AppEntry>();

        // Tab Klonen
        Label lblSource;
        ComboBox cbTarget;
        TextBox txtCheck;
        RadioButton rbGpt, rbMbr;
        CheckBox chkWinre;
        SourceInfo src;
        List<DiskInfo> disks = new List<DiskInfo>();

        // Tab Win11
        TextBox txtWin;
        int sysDisk = -1;
        string sysStyle = "";

        TabControl tabs;
        readonly bool startWin11;

        public MainForm(string[] args)
        {
            startWin11 = args != null && args.Any(a => string.Equals(a, "--win11", StringComparison.OrdinalIgnoreCase));
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = Brand.Product + "  –  Programme · Festplatte klonen · Windows 11 · Aufrüsten  –  " + Brand.UrlText;
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(1180, 820);
            MinimumSize = new Size(950, 650);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            try { Directory.CreateDirectory(logDir); } catch { logDir = Path.GetTempPath(); }
            Util.LogDir = logDir;
            logFile = Path.Combine(logDir, "PCUmzug_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
            Util.Log = AppendLog;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 66));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 5) };
            tabs.TabPages.Add(BuildProgramsTab());
            tabs.TabPages.Add(BuildCloneTab());
            tabs.TabPages.Add(BuildWin11Tab());
            tabs.TabPages.Add(BuildToolsTab());
            root.Controls.Add(tabs, 0, 0);

            root.Controls.Add(new Label { Text = "Protokoll  (wird auch gespeichert unter: " + logFile + ")", AutoSize = true, Margin = new Padding(3, 6, 3, 2) }, 0, 1);
            logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9F), BackColor = Color.FromArgb(250, 250, 250), MaxLength = int.MaxValue
            };
            root.Controls.Add(logBox, 0, 2);

            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLbl = new Label { Text = "Bereit", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) };
            progress = new ProgressBar { Dock = DockStyle.Fill, Margin = new Padding(3, 6, 3, 6) };
            var stop = new Button { Text = "Stopp", AutoSize = true };
            stop.Click += (s, e) => { cancelRequested = true; AppendLog("Stopp angefordert – wird nach dem aktuellen Schritt beendet."); };
            bottom.Controls.Add(statusLbl, 0, 0);
            bottom.Controls.Add(progress, 1, 0);
            bottom.Controls.Add(stop, 2, 0);
            var brand = new LinkLabel
            {
                Text = "© " + Brand.Name + "  ·  " + Brand.UrlText, AutoSize = true, Anchor = AnchorStyles.Right,
                Margin = new Padding(12, 8, 3, 3), Font = new Font(Font, FontStyle.Bold)
            };
            brand.LinkArea = new LinkArea(brand.Text.Length - Brand.UrlText.Length, Brand.UrlText.Length);
            brand.LinkClicked += (s, e) => { try { Process.Start(Brand.Url); } catch { } };
            bottom.Controls.Add(brand, 3, 0);
            root.Controls.Add(bottom, 0, 3);

            Controls.Add(root);
            ResumeLayout(false);
            PerformLayout();

            AppendLog(Brand.Product + "  ·  " + Brand.Url);
            if (startWin11) tabs.SelectedIndex = 2;
            Shown += (s, e) => RunJob("Systemanalyse", () =>
            {
                Tools.EnsureWinRE();
                RefreshDisksWork();
                Win11Work();
                if (startWin11)
                {
                    // nach BIOS-Umstellung automatisch gestartet: Aufgabe entfernen und weiterprüfen
                    Tools.RemoveWin11Recheck();
                    AppendLog("━━━ Windows-11-Assistent (automatische Nachprüfung) ━━━");
                    Win11AssistantWork();
                }
            });
            FormClosing += (s, e) =>
            {
                if (busy && MessageBox.Show("Es läuft noch eine Aufgabe. Wirklich beenden?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) e.Cancel = true;
            };
        }

        // ================================================================== Infrastruktur
        void AppendLog(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
            lock (logLock) { try { File.AppendAllText(logFile, line + Environment.NewLine); } catch { } }
            if (!IsHandleCreated) return;
            try { BeginInvoke((Action)(() => logBox.AppendText(line + Environment.NewLine))); } catch { }
        }

        void UI(Action a)
        {
            if (InvokeRequired) BeginInvoke(a); else a();
        }

        void SetProgress(int value, int max)
        {
            UI(() =>
            {
                progress.Style = ProgressBarStyle.Continuous;
                progress.Maximum = Math.Max(1, max);
                progress.Value = Math.Max(0, Math.Min(value, progress.Maximum));
            });
        }

        void RunJob(string title, Action work)
        {
            if (busy) { MessageBox.Show(this, "Es läuft bereits eine Aufgabe – bitte warten.", Text); return; }
            busy = true;
            cancelRequested = false;
            foreach (var c in jobControls) c.Enabled = false;
            statusLbl.Text = title + " …";
            progress.Style = ProgressBarStyle.Marquee;
            AppendLog("━━━ " + title + " ━━━");
            var t = new Thread(() =>
            {
                try { work(); AppendLog("■ " + title + " beendet."); }
                catch (Exception ex) { AppendLog("✘ FEHLER: " + ex.Message); }
                finally
                {
                    UI(() =>
                    {
                        busy = false;
                        foreach (var c in jobControls) c.Enabled = true;
                        progress.Style = ProgressBarStyle.Continuous;
                        progress.Value = 0;
                        statusLbl.Text = "Bereit";
                    });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        Button Btn(Control parent, string text, EventHandler h)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(3) };
            b.Click += h;
            parent.Controls.Add(b);
            jobControls.Add(b);
            return b;
        }

        static Label Info(string text)
        {
            return new Label { Text = text, AutoSize = true, MaximumSize = new Size(1120, 0), Margin = new Padding(4, 6, 4, 6), ForeColor = Color.FromArgb(60, 60, 60) };
        }

        static FlowLayoutPanel Bar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        }

        string PickFolder(string desc)
        {
            using (var d = new FolderBrowserDialog { Description = desc, ShowNewFolderButton = true })
                return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
        }

        bool Confirm(string msg)
        {
            return MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        /// <summary>Rückfrage aus einem Hintergrund-Job (wartet auf die Antwort).</summary>
        bool AskUI(string msg)
        {
            bool r = false;
            Invoke((Action)(() => r = MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));
            return r;
        }

        void InfoUI(string msg)
        {
            Invoke((Action)(() => MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Information)));
        }

        // ================================================================== Tab 1: Programme
        TabPage BuildProgramsTab()
        {
            var tp = new TabPage("1 · Programme sichern / wiederherstellen");
            var lay = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lay.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            lay.Controls.Add(Info(
                "ALTER PC:  „Installierte Programme speichern“ schreibt alle Programme mit Installationspfad und winget-ID in eine Datei (.json).\n" +
                "NEUER PC:  „Liste laden“ zeigt sofort, was installiert ist (grün) und was fehlt (rot). „Fehlende installieren“ lädt die Programme " +
                "automatisch über winget herunter und installiert sie – wenn möglich in den gespeicherten Pfad.\n" +
                "Doppelklick auf einen Eintrag = winget-ID / Pfad bearbeiten (z.B. wenn ein Programm nicht automatisch gefunden wird)."), 0, 0);

            var bar = Bar();
            Btn(bar, "Installierte Programme speichern …", OnSaveInstalled);
            Btn(bar, "Liste laden …", OnLoadList);
            Btn(bar, "Fehlende installieren", (s, e) => InstallEntries(apps.Where(a => !a.Installed).ToList()));
            Btn(bar, "Markierte installieren", (s, e) => InstallEntries(CheckedEntries().Where(a => !a.Installed).ToList()));
            Btn(bar, "Alle markieren", (s, e) => SetChecks(a => true));
            Btn(bar, "Fehlende markieren", (s, e) => SetChecks(a => !a.Installed));
            Btn(bar, "Keine", (s, e) => SetChecks(a => false));
            Btn(bar, "winget-Suche (Auswahl)", OnWingetSearch);
            Btn(bar, "Liste speichern unter …", OnSaveCurrent);
            chkLocation = new CheckBox { Text = "in gespeicherten Pfad installieren", Checked = true, AutoSize = true, Margin = new Padding(10, 8, 3, 3) };
            bar.Controls.Add(chkLocation);
            lay.Controls.Add(bar, 0, 1);

            lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = true, GridLines = true, HideSelection = false };
            lv.Columns.Add("Programm", 300);
            lv.Columns.Add("Version", 100);
            lv.Columns.Add("Hersteller", 170);
            lv.Columns.Add("Installationspfad", 300);
            lv.Columns.Add("winget-ID", 190);
            lv.Columns.Add("Status", 150);
            lv.DoubleClick += OnEditEntry;
            lay.Controls.Add(lv, 0, 2);

            lblListInfo = new Label { AutoSize = true, Text = "Noch keine Liste geladen.", Margin = new Padding(4) };
            lay.Controls.Add(lblListInfo, 0, 3);
            tp.Controls.Add(lay);
            return tp;
        }

        void FillList()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var a in apps.OrderBy(x => x.Installed).ThenBy(x => x.Name))
            {
                var it = new ListViewItem(new[] { a.Name, a.Version, a.Publisher, a.InstallLocation, a.WingetId, a.Status ?? "" });
                it.Tag = a;
                it.ForeColor = a.Installed ? Color.DarkGreen : Color.Firebrick;
                it.Checked = !a.Installed;
                lv.Items.Add(it);
            }
            lv.EndUpdate();
            int miss = apps.Count(a => !a.Installed);
            lblListInfo.Text = string.Format("{0} Programme  ·  {1} installiert  ·  {2} fehlen  ·  {3} mit winget-ID",
                apps.Count, apps.Count - miss, miss, apps.Count(a => !string.IsNullOrEmpty(a.WingetId)));
        }

        List<AppEntry> CheckedEntries()
        {
            return lv.CheckedItems.Cast<ListViewItem>().Select(i => (AppEntry)i.Tag).ToList();
        }

        void SetChecks(Func<AppEntry, bool> f)
        {
            foreach (ListViewItem i in lv.Items) i.Checked = f((AppEntry)i.Tag);
        }

        void OnSaveInstalled(object sender, EventArgs e)
        {
            string path;
            using (var d = new SaveFileDialog
            {
                Filter = "Programmliste (*.json)|*.json",
                FileName = "Programme_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyy-MM-dd") + ".json"
            })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = d.FileName;
            }
            RunJob("Installierte Programme speichern", () =>
            {
                var list = ProgramManager.ScanAll();
                ProgramManager.Save(path, list);
                AppendLog("✔ " + list.Count + " Programme gespeichert: " + path);
                UI(() => { apps = list; FillList(); });
            });
        }

        void OnSaveCurrent(object sender, EventArgs e)
        {
            if (apps.Count == 0) { MessageBox.Show(this, "Keine Liste vorhanden.", Text); return; }
            using (var d = new SaveFileDialog { Filter = "Programmliste (*.json)|*.json", FileName = "Programme.json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                ProgramManager.Save(d.FileName, apps);
                AppendLog("✔ Liste gespeichert: " + d.FileName);
            }
        }

        void OnLoadList(object sender, EventArgs e)
        {
            string path;
            using (var d = new OpenFileDialog { Filter = "Programmliste (*.json)|*.json|Alle Dateien|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = d.FileName;
            }
            RunJob("Liste laden & vergleichen", () =>
            {
                var list = ProgramManager.Load(path);
                AppendLog("Vergleiche mit den auf diesem PC installierten Programmen …");
                ProgramManager.UpdateStatus(list, ProgramManager.Snapshot());
                AppendLog(list.Count(a => a.Installed) + " installiert, " + list.Count(a => !a.Installed) + " fehlen.");
                UI(() => { apps = list; FillList(); });
            });
        }

        void InstallEntries(List<AppEntry> list)
        {
            if (list.Count == 0) { MessageBox.Show(this, "Keine fehlenden Programme ausgewählt.", Text); return; }
            if (!Confirm(list.Count + " Programm(e) jetzt automatisch herunterladen und installieren?")) return;
            bool loc = chkLocation.Checked;
            var all = apps;
            RunJob("Programme installieren", () => InstallWork(list, all, loc));
        }

        /// <summary>Installiert die Liste vollautomatisch (winget wird bei Bedarf eingerichtet, IDs automatisch gesucht).</summary>
        void InstallWork(List<AppEntry> list, List<AppEntry> all, bool loc)
        {
            if (!ProgramManager.EnsureWinget())
                throw new Exception("winget konnte nicht automatisch eingerichtet werden – bitte Internetverbindung prüfen und erneut starten.");
            int ok = 0, i = 0;
            var failed = new List<string>();
            var withId = list.Where(a => !string.IsNullOrEmpty(a.WingetId)).ToList();
            var noId = list.Where(a => string.IsNullOrEmpty(a.WingetId)).ToList();
            foreach (var a in withId)
            {
                if (cancelRequested) break;
                SetProgress(i++, list.Count);
                AppendLog("[" + i + "/" + list.Count + "] " + a.Name + "  (" + a.WingetId + ")");
                if (ProgramManager.InstallAuto(a, loc)) ok++; else failed.Add(a.Name);
            }
            if (noId.Count > 0 && !cancelRequested)
            {
                // manche sind durch die ID-Installationen schon abgedeckt
                ProgramManager.UpdateStatus(noId, ProgramManager.Snapshot());
                foreach (var a in noId)
                {
                    if (cancelRequested) break;
                    SetProgress(i++, list.Count);
                    if (a.Installed) continue;
                    AppendLog("[" + i + "/" + list.Count + "] " + a.Name + "  (keine winget-ID – wird automatisch gesucht)");
                    if (ProgramManager.InstallAuto(a, loc)) ok++; else failed.Add(a.Name);
                }
            }
            AppendLog("Ergebnis: " + ok + " erfolgreich, " + failed.Count + " nicht automatisch installierbar.");
            if (failed.Count > 0)
            {
                AppendLog("  Nicht über winget erhältlich (z.B. Treiber-Tools, Spiele-Launcher-Inhalte, Lizenzsoftware) – bitte beim Hersteller laden:");
                foreach (var n in failed) AppendLog("   • " + n);
            }
            AppendLog("Aktualisiere Status …");
            ProgramManager.UpdateStatus(all, ProgramManager.Snapshot());
            UI(() => { apps = all; FillList(); });
        }

        void OnWingetSearch(object sender, EventArgs e)
        {
            if (lv.SelectedItems.Count == 0) { MessageBox.Show(this, "Bitte einen Eintrag auswählen.", Text); return; }
            var a = (AppEntry)lv.SelectedItems[0].Tag;
            string q = ProgramManager.CleanName(a.Name);
            RunJob("winget-Suche: " + q, () =>
            {
                if (!ProgramManager.EnsureWinget()) throw new Exception("winget ist nicht verfügbar.");
                string id = ProgramManager.FindWingetId(a.Name);
                if (id != null)
                {
                    a.WingetId = id;
                    AppendLog("✔ winget-ID automatisch eingetragen: " + id);
                    UI(FillList);
                    return;
                }
                Util.Run(ProgramManager.WingetExe, "search \"" + q.Replace("\"", "") + "\" --accept-source-agreements --disable-interactivity", System.Text.Encoding.UTF8, null, true);
                AppendLog("→ Kein eindeutiger Treffer. Passende ID ggf. per Doppelklick auf den Eintrag eintragen.");
            });
        }

        void OnEditEntry(object sender, EventArgs e)
        {
            if (lv.SelectedItems.Count == 0) return;
            var item = lv.SelectedItems[0];
            var a = (AppEntry)item.Tag;
            using (var f = new Form
            {
                Text = "Eintrag bearbeiten – " + a.Name, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(10)
            })
            {
                var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
                var tId = new TextBox { Text = a.WingetId, Width = 450 };
                var tPath = new TextBox { Text = a.InstallLocation, Width = 450 };
                t.Controls.Add(new Label { Text = "winget-ID:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
                t.Controls.Add(tId, 1, 0);
                t.Controls.Add(new Label { Text = "Installationspfad:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
                t.Controls.Add(tPath, 1, 1);
                var okB = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, Anchor = AnchorStyles.Right };
                t.Controls.Add(okB, 1, 2);
                f.Controls.Add(t);
                f.AcceptButton = okB;
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    a.WingetId = tId.Text.Trim();
                    a.InstallLocation = tPath.Text.Trim();
                    item.SubItems[3].Text = a.InstallLocation;
                    item.SubItems[4].Text = a.WingetId;
                }
            }
        }

        // ================================================================== Tab 2: Klonen
        TabPage BuildCloneTab()
        {
            var tp = new TabPage("2 · Festplatte klonen (C: → neue SSD)");
            var lay = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            for (int i = 0; i < 5; i++) lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lay.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            lay.Controls.Add(Info(
                "Die Systemplatte C: wird automatisch erkannt. Geklont wird im laufenden Windows über eine Schattenkopie (VSS) – " +
                "kopiert wird nur der BELEGTE Platz. Beispiel: 1 TB-Platte mit 300 GB belegt → passt auf eine 500 GB-SSD, " +
                "auch ohne C: vorher zu verkleinern. Danach wird die neue SSD automatisch bootfähig gemacht.\n" +
                "Tipp: Zielformat GPT/UEFI wählen – dann ist der Klon gleichzeitig die CSM→UEFI-Umstellung für Windows 11."), 0, 0);

            lblSource = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(4, 4, 4, 8), Text = "Quelle: wird ermittelt …" };
            lay.Controls.Add(lblSource, 0, 1);

            var row = Bar();
            row.Controls.Add(new Label { Text = "Ziel-Datenträger:", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
            cbTarget = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 720, Margin = new Padding(3, 4, 3, 3) };
            row.Controls.Add(cbTarget);
            jobControls.Add(cbTarget);
            Btn(row, "Aktualisieren", (s, e) => RunJob("Datenträger ermitteln", RefreshDisksWork));
            lay.Controls.Add(row, 0, 2);

            var row2 = Bar();
            rbGpt = new RadioButton { Text = "Ziel als GPT / UEFI (empfohlen, Win11)", Checked = true, AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
            rbMbr = new RadioButton { Text = "Ziel als MBR / Legacy", AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
            chkWinre = new CheckBox { Text = "Wiederherstellungsumgebung (WinRE) mitnehmen", Checked = true, AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
            row2.Controls.Add(rbGpt); row2.Controls.Add(rbMbr); row2.Controls.Add(chkWinre);
            lay.Controls.Add(row2, 0, 3);

            var row3 = Bar();
            Btn(row3, "Prüfen: Passt das Ziel?", OnCheckTarget);
            Btn(row3, "C: passend verkleinern (optional)", OnShrink);
            var cloneB = Btn(row3, "KLONEN STARTEN", OnClone);
            cloneB.Font = new Font(Font, FontStyle.Bold);
            cloneB.ForeColor = Color.DarkRed;
            Btn(row3, "Datenträgerverwaltung öffnen", (s, e) => Process.Start("diskmgmt.msc"));
            lay.Controls.Add(row3, 0, 4);

            txtCheck = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9.5F), BackColor = Color.White };
            lay.Controls.Add(txtCheck, 0, 5);
            tp.Controls.Add(lay);
            return tp;
        }

        void RefreshDisksWork()
        {
            AppendLog("Ermittle Datenträger …");
            SourceInfo s; List<DiskInfo> d;
            DiskClone.GetInfo(out s, out d);
            src = s; disks = d;
            UI(() =>
            {
                lblSource.Text = string.Format("Quelle (Systemplatte C:):  Datenträger {0} – {1} – {2} ({3})   ·   C: {4}, davon belegt {5}",
                    s.DiskNumber, s.DiskName, Util.GB(s.DiskSize), s.Style, Util.GB(s.PartSize), Util.GB(s.Used));
                cbTarget.Items.Clear();
                foreach (var x in d.Where(x => !DiskClone.IsForbiddenTarget(s, x))) cbTarget.Items.Add(x);
                if (cbTarget.Items.Count > 0) cbTarget.SelectedIndex = 0;
                txtCheck.Text = cbTarget.Items.Count == 0
                    ? "Kein weiterer Datenträger gefunden. Neue SSD anschließen (SATA, M.2 oder per USB-Adapter) und „Aktualisieren“ klicken."
                    : "Ziel auswählen und „Prüfen“ klicken.";
            });
            AppendLog("Systemplatte: Datenträger " + s.DiskNumber + " (" + s.DiskName + "), " + d.Count + " Datenträger insgesamt.");
        }

        DiskInfo SelectedTarget()
        {
            var t = cbTarget.SelectedItem as DiskInfo;
            if (t == null || src == null) MessageBox.Show(this, "Bitte zuerst einen Ziel-Datenträger auswählen.", Text);
            return t;
        }

        void OnCheckTarget(object sender, EventArgs e)
        {
            var t = SelectedTarget();
            if (t == null) return;
            string rep;
            bool ok = DiskClone.Check(src, t, out rep);
            txtCheck.Text = rep.Replace("\n", "\r\n").Replace("\r\r", "\r");
            txtCheck.ForeColor = ok ? Color.DarkGreen : Color.Firebrick;
            AppendLog("Prüfung Datenträger " + t.Number + ": " + (ok ? "passt" : "passt NICHT"));
        }

        void OnShrink(object sender, EventArgs e)
        {
            var t = SelectedTarget();
            if (t == null) return;
            long fit = DiskClone.FitSize(t);
            if (src.PartSize <= fit) { MessageBox.Show(this, "C: ist bereits kleiner als das Ziel – kein Verkleinern nötig.", Text); return; }
            bool needFree = src.SizeMin > fit;
            bool delRp = false;
            if (needFree)
            {
                var r = MessageBox.Show(this,
                    "Windows kann C: derzeit nur auf " + Util.GB(src.SizeMin) + " verkleinern, das Ziel bietet " + Util.GB(fit) + ".\n\n" +
                    "Soll automatisch Platz geschaffen werden (Ruhezustandsdatei vorübergehend entfernen, C: optimieren)?\n\n" +
                    "Zusätzlich die alten Wiederherstellungspunkte löschen? (hilft meist am meisten)\n" +
                    "   Ja = mit Löschen der Wiederherstellungspunkte\n   Nein = ohne\n   Abbrechen = nichts tun\n\n" +
                    "Hinweis: Für das Klonen ist das Verkleinern NICHT nötig – es wird nur der belegte Platz kopiert.",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
                if (r == DialogResult.Cancel) return;
                delRp = r == DialogResult.Yes;
            }
            else if (!Confirm("C: von " + Util.GB(src.PartSize) + " auf " + Util.GB(fit) + " verkleinern?\n\n" +
                              "Das ist für das Klonen NICHT nötig (es wird nur der belegte Platz kopiert), schadet aber auch nicht.\n" +
                              "Vorher sollte ein Backup existieren.")) return;

            RunJob("C: verkleinern", () =>
            {
                bool hib = Tools.HibernationOn();
                try
                {
                    if (needFree)
                    {
                        Tools.FreeSpaceForShrink(delRp);
                        RefreshDisksWork();
                        if (src.SizeMin > fit)
                        {
                            AppendLog("⚠ Windows kann C: weiterhin nur auf " + Util.GB(src.SizeMin) + " verkleinern (Ziel: " + Util.GB(fit) + ").");
                            AppendLog("  Kein Problem: Einfach „KLONEN STARTEN“ – es wird nur der belegte Platz kopiert.");
                            return;
                        }
                    }
                    DiskClone.ShrinkC(fit);
                    RefreshDisksWork();
                }
                finally
                {
                    if (needFree && hib)
                    {
                        AppendLog("Schalte Ruhezustand wieder ein …");
                        Util.Run("powercfg.exe", "/hibernate on");
                    }
                }
            });
        }

        void OnClone(object sender, EventArgs e)
        {
            var t = SelectedTarget();
            if (t == null) return;
            string rep;
            if (!DiskClone.Check(src, t, out rep)) { txtCheck.Text = rep.Replace("\n", "\r\n").Replace("\r\r", "\r"); txtCheck.ForeColor = Color.Firebrick; return; }

            string answer = Prompt("ACHTUNG – ALLE DATEN auf\n\n   " + t + "\n\nwerden unwiderruflich GELÖSCHT und durch eine Kopie von C: ersetzt.\n\n" +
                                   "Zur Bestätigung die Datenträgernummer (" + t.Number + ") eingeben:");
            if (answer == null || answer.Trim() != t.Number.ToString()) { AppendLog("Klonen abgebrochen."); return; }

            bool gpt = rbGpt.Checked, winre = chkWinre.Checked;
            var s = src;
            RunJob("Klonen C: → Datenträger " + t.Number, () =>
            {
                DiskClone.Clone(s, t, gpt, winre, p => SetProgress(p, 100));
                RefreshDisksWork();
            });
        }

        string Prompt(string text)
        {
            using (var f = new Form
            {
                Text = "Bestätigung", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Font, Padding = new Padding(12)
            })
            {
                var t = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
                t.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(700, 0), ForeColor = Color.DarkRed });
                var tb = new TextBox { Width = 120 };
                t.Controls.Add(tb);
                var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
                var ok = new Button { Text = "Klonen", DialogResult = DialogResult.OK, AutoSize = true };
                var ca = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, AutoSize = true };
                p.Controls.Add(ca); p.Controls.Add(ok);
                t.Controls.Add(p);
                f.Controls.Add(t);
                f.CancelButton = ca;
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
            }
        }

        // ================================================================== Tab 3: Windows 11
        TabPage BuildWin11Tab()
        {
            var tp = new TabPage("3 · Windows 11 / CSM → UEFI");
            var lay = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lay.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            lay.Controls.Add(Info(
                "Windows 11 braucht UEFI-Start (kein CSM/Legacy), einen GPT-Datenträger, TPM 2.0 und Secure Boot. " +
                "Der ASSISTENT prüft alles automatisch (TPM, Startmodus, Partitionsstil, Secure Boot, BitLocker), wandelt die Platte bei Bedarf " +
                "ohne Datenverlust in GPT um und sagt dir Schritt für Schritt, was du im BIOS einstellen musst – das kann kein Programm selbst. " +
                "Nach der BIOS-Umstellung startet er sich beim Anmelden automatisch wieder und prüft nach."), 0, 0);

            var bar0 = Bar();
            var assist = Btn(bar0, "ASSISTENT: Windows 11 / TPM nach Mainboard-Tausch – alles prüfen & erledigen", (s, e) => RunJob("Windows-11-Assistent", Win11AssistantWork));
            assist.Font = new Font(Font, FontStyle.Bold);
            assist.ForeColor = Color.DarkGreen;
            Btn(bar0, "Anleitung anzeigen …", (s, e) => ShowWin11Guide());
            lay.Controls.Add(bar0, 0, 1);

            var bar = Bar();
            Btn(bar, "Status prüfen", (s, e) => RunJob("Windows-11-Check", Win11Work));
            var auto = Btn(bar, "AUTOMATISCH: 1 + 2 + 3", (s, e) =>
            {
                if (sysDisk < 0) { MessageBox.Show(this, "Die Systemanalyse läuft noch – bitte kurz warten.", Text); return; }
                if (sysStyle == "GPT") { MessageBox.Show(this, "Der Systemdatenträger ist bereits GPT – nichts zu konvertieren.", Text); return; }
                if (!Confirm("Jetzt automatisch: BitLocker pausieren → MBR2GPT prüfen → Systemdatenträger " + sysDisk + " in GPT konvertieren?\n\n" +
                             "• Vorher Backup / Klon empfohlen.\n" +
                             "• DANACH MUSST du im BIOS auf UEFI umstellen (CSM aus), sonst startet Windows nicht.")) return;
                int d = sysDisk;
                RunJob("Windows-11-Umstellung (MBR → GPT)", () =>
                {
                    Tools.SuspendBitLocker();
                    Tools.Mbr2Gpt(d, false);
                    Tools.Mbr2Gpt(d, true);
                    Win11Work();
                });
            });
            auto.Font = new Font(Font, FontStyle.Bold);
            Btn(bar, "1. BitLocker pausieren", (s, e) => RunJob("BitLocker pausieren", Tools.SuspendBitLocker));
            Btn(bar, "2. MBR2GPT prüfen", (s, e) =>
            {
                if (sysDisk < 0) { MessageBox.Show(this, "Bitte zuerst „Status prüfen“.", Text); return; }
                int d = sysDisk;
                RunJob("MBR2GPT prüfen", () => Tools.Mbr2Gpt(d, false));
            });
            Btn(bar, "3. In GPT konvertieren", (s, e) =>
            {
                if (sysDisk < 0) { MessageBox.Show(this, "Bitte zuerst „Status prüfen“.", Text); return; }
                if (sysStyle == "GPT") { MessageBox.Show(this, "Der Systemdatenträger ist bereits GPT.", Text); return; }
                if (!Confirm("Systemdatenträger " + sysDisk + " jetzt von MBR nach GPT konvertieren?\n\n" +
                             "• Vorher Backup / Klon empfohlen und BitLocker pausieren.\n" +
                             "• DANACH MUSST du im BIOS auf UEFI umstellen (CSM aus), sonst startet Windows nicht.")) return;
                int d = sysDisk;
                RunJob("MBR2GPT konvertieren", () => { Tools.Mbr2Gpt(d, true); Win11Work(); });
            });
            Btn(bar, "4. Neustart ins BIOS/UEFI", (s, e) =>
            {
                if (Util.FirmwareType() != 2)
                {
                    MessageBox.Show(this, "Direkter Neustart ins Setup geht nur, wenn Windows bereits im UEFI-Modus läuft.\n\n" +
                        "Bitte manuell neu starten und beim Start Entf / F2 (je nach Mainboard) drücken.", Text);
                    return;
                }
                if (Confirm("PC jetzt neu starten und das UEFI-Setup öffnen? Offene Dateien vorher speichern."))
                    Util.Run("shutdown.exe", "/r /fw /t 5");
            });
            Btn(bar, "Windows-11-Download (Microsoft)", (s, e) => Process.Start("https://www.microsoft.com/software-download/windows11"));
            lay.Controls.Add(bar, 0, 2);

            txtWin = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 10F), BackColor = Color.White };
            lay.Controls.Add(txtWin, 0, 3);
            tp.Controls.Add(lay);
            return tp;
        }

        // ------------------------------------------------------------------ Windows-11-Assistent
        static string NL(string s) { return s.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

        /// <summary>
        /// Prüft TPM, Startmodus, Partitionsstil und Secure Boot, erledigt alles, was unter Windows geht,
        /// und sagt dem Benutzer genau, was er im BIOS tun muss.
        /// </summary>
        void Win11AssistantWork()
        {
            AppendLog("Prüfe TPM, Startmodus, Partitionsstil, Secure Boot und BitLocker …");
            var st = Tools.GetWin11State();
            var done = new List<string>();
            var todo = new List<string>();
            var tips = new List<string>();
            bool biosNeeded = false;

            // 1) TPM – nach Mainboard-Tausch oft auf „Discrete TPM“ statt fTPM/PTT
            if (!st.TpmPresent)
            {
                biosNeeded = true;
                todo.Add("Kein TPM gefunden – im BIOS ist vermutlich noch „Discrete TPM“ (Steckmodul) statt des TPM in der CPU gewählt.\n" + Tools.TpmBiosHowTo(st));
            }
            else if (st.TpmVersion.Length > 0 && !st.TpmVersion.StartsWith("2"))
            {
                biosNeeded = true;
                todo.Add("TPM ist nur Version " + st.TpmVersion + " – Windows 11 braucht 2.0.\n" + Tools.TpmBiosHowTo(st));
            }
            else
            {
                done.Add("TPM " + (st.TpmVersion.Length > 0 ? st.TpmVersion : "") + " gefunden" + (st.TpmMaker.Length > 0 ? " (Hersteller " + st.TpmMaker + ")" : "") + ".");
                if (!st.TpmReady)
                    todo.Add("TPM ist vorhanden, aber nicht einsatzbereit: im BIOS „Security Device Support“ aktivieren\n   oder in der TPM-Verwaltung (Button in der Anleitung) „TPM vorbereiten“ wählen.");
            }

            // 2) Startmodus und Partitionsstil
            if (st.Firmware == 1)
            {
                if (st.PartStyle != "GPT")
                {
                    if (AskUI("Windows startet noch im alten Legacy/CSM-Modus, die Systemplatte ist " + st.PartStyle + ".\n" +
                              "Solange CSM aktiv ist, meldet die Windows-11-Prüfung oft fälschlich TPM- oder Secure-Boot-Fehler.\n\n" +
                              "Soll die Systemplatte jetzt automatisch OHNE Datenverlust in GPT umgewandelt werden (MBR2GPT)?\n\n" +
                              "• BitLocker wird vorher pausiert.\n" +
                              "• Danach MUSST du im BIOS CSM ausschalten, sonst startet Windows nicht – das Programm sagt dir genau wie."))
                    {
                        try
                        {
                            if (st.BitLocker) Tools.SuspendBitLocker();
                            Tools.Mbr2Gpt(st.SysDisk, false);
                            Tools.Mbr2Gpt(st.SysDisk, true);
                            st.PartStyle = "GPT";
                            done.Add("Systemplatte ohne Datenverlust von MBR in GPT umgewandelt (MBR2GPT).");
                        }
                        catch (Exception ex)
                        {
                            todo.Add("Automatische Umwandlung in GPT war nicht möglich: " + ex.Message +
                                     "\n   Alternative: Tab 2 „Festplatte klonen“ mit Zielformat GPT/UEFI auf eine neue SSD.\n   CSM im BIOS NICHT ausschalten, solange die Platte MBR ist!");
                        }
                    }
                    else todo.Add("Die Systemplatte ist noch " + st.PartStyle + ". Assistent erneut starten und der Umwandlung zustimmen.\n   CSM im BIOS erst DANACH ausschalten – sonst findet das Mainboard Windows nicht mehr!");
                }
                else done.Add("Systemplatte ist bereits GPT.");

                if (st.PartStyle == "GPT")
                {
                    biosNeeded = true;
                    todo.Add("Im BIOS auf reines UEFI umstellen: Menü „Boot“ → „CSM Support“ = Disabled.\n" +
                             "   Dann „Secure Boot“ aktivieren (unter Boot oder Security; falls gefragt: Modus „Windows UEFI Mode“ / „Standard“).");
                }
            }
            else if (st.Firmware == 2)
            {
                done.Add("Windows startet im UEFI-Modus" + (st.PartStyle == "GPT" ? ", Systemplatte ist GPT." : "."));
                if (st.SecureBoot == "True") done.Add("Secure Boot ist eingeschaltet.");
                else
                {
                    biosNeeded = true;
                    todo.Add("Secure Boot im BIOS aktivieren (unter Boot oder Security; falls gefragt: Modus „Windows UEFI Mode“ / „Standard“).");
                }
            }

            if (biosNeeded)
            {
                if (st.BitLocker)
                {
                    Tools.SuspendBitLocker();
                    done.Add("BitLocker pausiert – nach der BIOS-Änderung kommt keine Abfrage des Wiederherstellungsschlüssels.");
                }
                todo.Add("Im BIOS mit F10 speichern und neu starten.");
                try
                {
                    Tools.ScheduleWin11Recheck(Application.ExecutablePath);
                    done.Add("Nach dem nächsten Anmelden startet dieses Programm automatisch und prüft, ob alles geklappt hat.");
                }
                catch (Exception ex) { AppendLog("⚠ " + ex.Message); todo.Add("Nach dem Neustart dieses Programm wieder öffnen und den Assistenten erneut starten."); }
                todo.Insert(0, st.Firmware == 2
                    ? "BIOS öffnen – das Programm kann gleich direkt ins BIOS neu starten."
                    : "PC neu starten und beim Einschalten Entf oder F2 drücken (je nach Mainboard auch F1, F10 oder Esc), um ins BIOS zu kommen.");
            }

            if (st.MediaType.Equals("HDD", StringComparison.OrdinalIgnoreCase))
                tips.Add("Windows läuft auf einer klassischen Festplatte (HDD). Windows 11 greift deutlich öfter im Hintergrund auf das Laufwerk zu\n" +
                         "   und fühlt sich darauf zäh an. Mit Tab 2 „Festplatte klonen“ auf eine günstige NVMe-SSD umziehen – alle Programme bleiben 1:1 erhalten.");

            bool allOk = !biosNeeded && todo.Count == 0;
            if (allOk)
            {
                Tools.RefreshCompatCheck();
                done.Add("Windows-11-Kompatibilitätsprüfung von Windows Update neu angestoßen (der Status in Windows Update kann bis zu 24 Stunden brauchen).");
            }

            // Bericht
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(allOk ? "✔ ALLES BEREIT FÜR WINDOWS 11" : "WINDOWS-11-ASSISTENT – ERGEBNIS");
            sb.AppendLine();
            sb.AppendLine("Automatisch erledigt / geprüft:");
            foreach (var d in done) sb.AppendLine("  ✔ " + d);
            if (todo.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("DAS MUSST DU TUN (geht nicht per Software):");
                int i = 1;
                foreach (var t in todo) sb.AppendLine("  " + (i++) + ". " + t);
            }
            if (tips.Count > 0)
            {
                sb.AppendLine();
                foreach (var t in tips) sb.AppendLine("  💡 Tipp: " + t);
            }
            string report = sb.ToString();
            UI(() => txtWin.Text = NL(report));
            foreach (var line in report.Split('\n')) AppendLog(line.TrimEnd('\r'));

            // Abschluss: nächste Aktion anbieten
            if (biosNeeded && st.Firmware == 2)
            {
                if (AskUI(report + "\nJetzt direkt ins BIOS neu starten? (Offene Dateien vorher speichern.)"))
                    Util.Run("shutdown.exe", "/r /fw /t 10");
            }
            else if (allOk && Environment.OSVersion.Version.Build >= 22000)
                InfoUI(report + "\nDu verwendest bereits Windows 11.");
            else if (allOk)
            {
                if (AskUI(report + "\nSoll der offizielle Windows-11-Installationsassistent von Microsoft jetzt heruntergeladen und gestartet werden?"))
                {
                    try { Tools.StartWin11InstallAssistant(); }
                    catch (Exception ex)
                    {
                        AppendLog("⚠ Download fehlgeschlagen: " + ex.Message + " – öffne die Microsoft-Seite.");
                        Process.Start("https://www.microsoft.com/software-download/windows11");
                    }
                }
            }
            else InfoUI(report);
        }

        const string Win11Guide =
@"WINDOWS 11: TPM WIRD NACH MAINBOARD-TAUSCH NICHT ERKANNT

Das liegt fast immer an einer von zwei Ursachen:
  • Das BIOS sucht nach einem externen TPM-Chip („Discrete TPM“) statt nach dem in der CPU
    integrierten TPM (AMD fTPM / Intel PTT), oder
  • das System startet noch im alten CSM/Legacy-Modus (wegen der alten Windows-10-Platte),
    wodurch Windows TPM 2.0 nicht richtig initialisieren kann.

Der ASSISTENT erledigt alles, was unter Windows geht, automatisch – und sagt dir genau,
was du im BIOS einstellen musst.  [AUTO] = macht das Programm,  [DU] = musst du im BIOS tun.

────────────────────────────────────────────────────────────────────────
1. CHECK UNTER WINDOWS                                              [AUTO]
   Das Programm prüft, ob Windows das TPM sieht (wie tpm.msc) und in welchem Modus Windows
   startet (wie msinfo32 → „BIOS-Modus“).
   • „Das TPM ist einsatzbereit“, Spezifikationsversion 2.0 → TPM ist aktiv.
   • „Es wurde kein kompatibles TPM gefunden“ → im BIOS ist die falsche TPM-Quelle gewählt.
   • BIOS-Modus „Vorgängerversion (Legacy)“ statt UEFI → die Platte ist noch MBR. Solange CSM
     aktiv ist, meldet die Windows-11-Prüfung oft fälschlich TPM- oder Secure-Boot-Fehler.

────────────────────────────────────────────────────────────────────────
2. IM BIOS VON „DISCRETE TPM“ AUF FIRMWARE-TPM UMSTELLEN               [DU]
   (ca. 2 Min. – wichtig nach einem Mainboard-Wechsel)
   PC neu starten, BIOS öffnen (meist Entf oder F2). Viele Boards stehen ab Werk auf
   „Discrete TPM“ (Steckmodul), obwohl das TPM heute in der CPU sitzt:
   • AMD-CPU:  „AMD fTPM Configuration“ (meist unter Advanced oder Security → Trusted Computing).
               „TPM Device Selection“ = Firmware TPM (fTPM), „Security Device Support“ aktivieren.
   • Intel-CPU: „PCH-FW Configuration“ oder „Trusted Computing“.
               „Intel Platform Trust Technology (PTT)“ und „Security Device Support“ aktivieren.
   Mit F10 speichern und Windows starten.
   Kontrolle [AUTO]: Der Assistent zeigt danach Hersteller (AMD/Intel) und Version 2.0.

────────────────────────────────────────────────────────────────────────
3. PLATTE OHNE DATENVERLUST VON MBR IN GPT UMWANDELN                  [AUTO]
   (nur nötig, wenn Windows im Legacy-Modus startet)
   Das Programm pausiert BitLocker, prüft mit „mbr2gpt /validate /allowFullOS“ und wandelt
   mit „mbr2gpt /convert /allowFullOS“ um. Programme und Daten bleiben erhalten.
   Du musst dafür KEINE Eingabeaufforderung öffnen.

   ⚠ ACHTUNG: CSM im BIOS erst ausschalten, wenn die Platte GPT ist! Sonst findet das
     Mainboard Windows nicht mehr und landet direkt wieder im BIOS.

────────────────────────────────────────────────────────────────────────
4. IM BIOS AUF REINES UEFI UND SECURE BOOT UMSTELLEN                   [DU]
   (ca. 2 Min. – erst NACH Schritt 3)
   PC neu starten, ins BIOS, Menü „Boot“ (oder BIOS / Security):
   • „CSM Support“ = Disabled
   • „Secure Boot“ aktivieren (falls gefragt: Modus „Windows UEFI Mode“ / „Standard“)
   Mit F10 speichern und neu starten.
   Kontrolle [AUTO]: Nach dem Anmelden startet der Assistent von selbst und prüft
   „BIOS-Modus: UEFI“ und „Sicherer Start: Ein“.

────────────────────────────────────────────────────────────────────────
5. WINDOWS-11-PRÜFUNG NEU STARTEN                                     [AUTO]
   Ist alles grün, stößt das Programm die Kompatibilitätsprüfung von Windows Update neu an.
   Windows Update kann bis zu 24 Stunden brauchen, bis der Status aktualisiert ist – das
   Programm bietet an, den offiziellen Windows-11-Installationsassistenten von Microsoft
   herunterzuladen und das Upgrade sofort zu starten.

────────────────────────────────────────────────────────────────────────
TIPP ZUR HDD
   Windows 11 greift deutlich öfter im Hintergrund auf das Laufwerk zu als Windows 10 und
   fühlt sich auf einer klassischen Festplatte (HDD) oft zäh an. Mit Tab 2 „Festplatte klonen“
   auf eine günstige NVMe-SSD umziehen – dabei bleiben alle Programme 1:1 erhalten.";

        void ShowWin11Guide()
        {
            using (var f = new Form
            {
                Text = "Anleitung: Windows 11 / TPM nach Mainboard-Tausch – " + Brand.Product,
                StartPosition = FormStartPosition.CenterParent, Size = new Size(900, 720), MinimumSize = new Size(600, 400),
                Font = Font, Icon = Icon, ShowInTaskbar = false
            })
            {
                var lay = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(8) };
                lay.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                lay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var txt = new TextBox
                {
                    Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true,
                    Font = new Font("Consolas", 10F), BackColor = Color.White, Text = NL(Win11Guide)
                };
                txt.Select(0, 0);
                lay.Controls.Add(txt, 0, 0);

                var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
                var run = new Button { Text = "Assistent jetzt starten", AutoSize = true, Font = new Font(Font, FontStyle.Bold), ForeColor = Color.DarkGreen, DialogResult = DialogResult.OK };
                var tpm = new Button { Text = "TPM-Verwaltung (tpm.msc)", AutoSize = true };
                tpm.Click += (s, e) => { try { Process.Start("tpm.msc"); } catch { } };
                var msi = new Button { Text = "Systeminformationen (msinfo32)", AutoSize = true };
                msi.Click += (s, e) => { try { Process.Start("msinfo32.exe"); } catch { } };
                var close = new Button { Text = "Schließen", AutoSize = true, DialogResult = DialogResult.Cancel };
                bar.Controls.Add(run); bar.Controls.Add(tpm); bar.Controls.Add(msi); bar.Controls.Add(close);
                lay.Controls.Add(bar, 0, 1);
                f.Controls.Add(lay);
                f.CancelButton = close;
                if (f.ShowDialog(this) == DialogResult.OK) RunJob("Windows-11-Assistent", Win11AssistantWork);
            }
        }

        void Win11Work()
        {
            AppendLog("Prüfe Windows-11-Voraussetzungen …");
            int d; string st;
            string txt = Tools.Win11Status(out d, out st);
            sysDisk = d; sysStyle = st;
            UI(() => txtWin.Text = txt.Replace("\n", "\r\n").Replace("\r\r", "\r"));
        }

        // ================================================================== Tab 4: Aufrüsten
        TabPage BuildToolsTab()
        {
            var tp = new TabPage("4 · Aufrüsten ohne Datenverlust");
            var outer = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(4) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            AddHeader(t, "Alles auf einmal");
            AddTool(t, "UMZUGSPAKET ERSTELLEN …",
                "ALTER PC: Speichert in einen Ordner (z.B. USB-Stick): Programmliste, alle Treiber, WLAN-Profile, BitLocker-Schlüssel, Systeminfo, Lizenzinfo – auf Wunsch auch die Benutzerdaten.",
                (s, e) =>
                {
                    string f = PickFolder("Zielordner für das Umzugspaket (z.B. USB-Stick oder externe Platte)");
                    if (f == null) return;
                    var r = MessageBox.Show(this, "Benutzerdaten (Desktop, Dokumente, Bilder, Musik, Videos, Downloads, Favoriten, Programmeinstellungen) " +
                        "auch ins Paket kopieren?\n\nDas kann je nach Datenmenge viel Platz und Zeit brauchen.", Text,
                        MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (r == DialogResult.Cancel) return;
                    bool withData = r == DialogResult.Yes;
                    string dir = Path.Combine(f, "PC-Umzug_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm"));
                    RunJob("Umzugspaket erstellen", () => BuildPackage(dir, withData));
                });
            AddTool(t, "UMZUGSPAKET WIEDERHERSTELLEN …",
                "NEUER PC: Paket-Ordner auswählen – installiert vollautomatisch Treiber, WLAN-Profile, alle fehlenden Programme (winget wird bei Bedarf eingerichtet) und spielt die Benutzerdaten zurück.",
                (s, e) =>
                {
                    string f = PickFolder("Umzugspaket-Ordner „PC-Umzug_…“ auswählen");
                    if (f == null) return;
                    if (!Directory.GetFiles(f, "Programme_*.json").Any() && !Directory.Exists(Path.Combine(f, "Treiber")))
                    {
                        MessageBox.Show(this, "In diesem Ordner wurde kein Umzugspaket gefunden.\nBitte den Ordner „PC-Umzug_<Name>_<Datum>“ auswählen.", Text);
                        return;
                    }
                    if (!Confirm("Umzugspaket jetzt automatisch wiederherstellen?\n\nTreiber, WLAN-Profile, fehlende Programme und ggf. Benutzerdaten " +
                                 "werden ohne weitere Rückfragen installiert bzw. zurückkopiert.")) return;
                    bool loc = chkLocation.Checked;
                    RunJob("Umzugspaket wiederherstellen", () => RestorePackage(f, loc));
                });

            AddHeader(t, "Vor dem Umbau (alter Zustand)");
            AddTool(t, "Wiederherstellungspunkt erstellen", "Windows-Systemwiederherstellungspunkt anlegen – Rückweg, falls nach Treiber-/Hardwareänderungen etwas schiefgeht.",
                (s, e) => RunJob("Wiederherstellungspunkt", Tools.CreateRestorePoint));
            AddTool(t, "BitLocker-Schlüssel sichern …", "WICHTIG vor Mainboard-/CPU-/BIOS-Wechsel: Ohne den 48-stelligen Schlüssel kommst du sonst nicht mehr an deine Daten.",
                (s, e) =>
                {
                    using (var d = new SaveFileDialog { Filter = "Textdatei|*.txt", FileName = "BitLocker-Schluessel_" + Environment.MachineName + ".txt" })
                        if (d.ShowDialog(this) == DialogResult.OK) { string p = d.FileName; RunJob("BitLocker-Schlüssel sichern", () => Tools.SaveBitLockerKeys(p)); }
                });
            AddTool(t, "BitLocker pausieren (3 Neustarts)", "Verhindert die Abfrage des Wiederherstellungsschlüssels nach BIOS-Update, CSM→UEFI oder Mainboard-Tausch.",
                (s, e) => RunJob("BitLocker pausieren", Tools.SuspendBitLocker));
            AddTool(t, "Treiber sichern …", "Exportiert alle installierten Drittanbieter-Treiber (pnputil) – z.B. für WLAN/LAN, wenn nach dem Umbau kein Internet da ist.",
                (s, e) => { string f = PickFolder("Ordner für die Treibersicherung"); if (f != null) RunJob("Treiber sichern", () => Tools.ExportDrivers(f)); });
            AddTool(t, "Benutzerdaten sichern …", "Kopiert Desktop, Dokumente, Bilder, Musik, Videos, Downloads, Favoriten und AppData\\Roaming (Programmeinstellungen).",
                (s, e) => { string f = PickFolder("Ziel für die Benutzerdaten (externe Platte)"); if (f != null) RunJob("Benutzerdaten sichern", () => Tools.BackupUserData(f)); });
            AddTool(t, "WLAN-Profile exportieren …", "Alle gespeicherten WLANs inkl. Passwort exportieren (Achtung: Passwörter im Klartext).",
                (s, e) => { string f = PickFolder("Ordner für WLAN-Profile"); if (f != null) RunJob("WLAN exportieren", () => Tools.ExportWifi(f)); });
            AddTool(t, "Systeminfo / Hardware anzeigen", "CPU, Mainboard, RAM-Riegel (Slots, Takt, Typ), Grafikkarte, Datenträger – hilfreich für die Auswahl neuer Teile.",
                (s, e) => RunJob("Systeminfo", () => AppendLog(Environment.NewLine + Tools.SystemInfo())));
            AddTool(t, "Windows-Lizenz / Aktivierung", "Zeigt Lizenzstatus und den im BIOS hinterlegten Key. Vor Mainboard-Wechsel Lizenz mit Microsoft-Konto verknüpfen!",
                (s, e) => RunJob("Lizenzinfo", () => AppendLog(Environment.NewLine + Tools.LicenseInfo())));
            AddTool(t, "Aktivierungs-Einstellungen öffnen", "Öffnet Einstellungen > System > Aktivierung (Microsoft-Konto verknüpfen / „Hardware gewechselt“).",
                (s, e) => Process.Start("ms-settings:activation"));

            AddHeader(t, "Nach dem Umbau (neuer Zustand)");
            AddTool(t, "Treiber wiederherstellen …", "Installiert alle Treiber aus einem gesicherten Treiber-Ordner.",
                (s, e) => { string f = PickFolder("Gesicherten Treiber-Ordner auswählen"); if (f != null) RunJob("Treiber installieren", () => Tools.ImportDrivers(f)); });
            AddTool(t, "Benutzerdaten zurückspielen …", "Ordner „Benutzerdaten_<Name>“ aus der Sicherung auswählen – Dateien werden in die Benutzerordner kopiert.",
                (s, e) => { string f = PickFolder("Ordner Benutzerdaten_<Name> auswählen"); if (f != null) RunJob("Benutzerdaten zurückspielen", () => Tools.RestoreUserData(f)); });
            AddTool(t, "WLAN-Profile importieren …", "Importiert die exportierten WLAN-Profile (XML-Dateien).",
                (s, e) => { string f = PickFolder("Ordner mit WLAN-Profilen"); if (f != null) RunJob("WLAN importieren", () => Tools.ImportWifi(f)); });
            AddTool(t, "Geräte-Manager öffnen", "Prüfen, ob alle Geräte erkannt werden (gelbe Ausrufezeichen = fehlender Treiber).",
                (s, e) => Process.Start("devmgmt.msc"));
            AddTool(t, "Windows Update öffnen", "Nach dem Umbau Updates und optionale Treiberupdates installieren.",
                (s, e) => Process.Start("ms-settings:windowsupdate"));

            outer.Controls.Add(t);
            tp.Controls.Add(outer);
            return tp;
        }

        void AddHeader(TableLayoutPanel t, string text)
        {
            var l = new Label { Text = text, AutoSize = true, Font = new Font(Font.FontFamily, 10.5F, FontStyle.Bold), Margin = new Padding(3, 12, 3, 4) };
            t.Controls.Add(l);
            t.SetColumnSpan(l, 2);
        }

        void AddTool(TableLayoutPanel t, string text, string desc, EventHandler h)
        {
            var b = new Button { Text = text, Dock = DockStyle.Fill, Height = 30, Margin = new Padding(3) };
            b.Click += h;
            jobControls.Add(b);
            t.Controls.Add(b);
            t.Controls.Add(new Label { Text = desc, AutoSize = true, Anchor = AnchorStyles.Left, MaximumSize = new Size(800, 0), Margin = new Padding(8, 7, 3, 3) });
        }

        void RestorePackage(string dir, bool loc)
        {
            AppendLog("Umzugspaket: " + dir);
            Action<string, Action> step = (name, a) =>
            {
                if (cancelRequested) return;
                try { a(); } catch (Exception ex) { AppendLog("⚠ " + name + ": " + ex.Message); }
            };
            string drv = Path.Combine(dir, "Treiber");
            if (Directory.Exists(drv)) step("Treiber", () => Tools.ImportDrivers(drv));
            string wifi = Path.Combine(dir, "WLAN");
            if (Directory.Exists(wifi)) step("WLAN", () =>
            {
                Tools.ImportWifi(wifi);
                AppendLog("Warte kurz auf die Netzwerkverbindung …");
                Thread.Sleep(10000);
            });
            string json = Directory.GetFiles(dir, "Programme_*.json").FirstOrDefault();
            if (json != null) step("Programme", () =>
            {
                var list = ProgramManager.Load(json);
                AppendLog("Vergleiche mit den auf diesem PC installierten Programmen …");
                ProgramManager.UpdateStatus(list, ProgramManager.Snapshot());
                UI(() => { apps = list; FillList(); });
                var missing = list.Where(a => !a.Installed).ToList();
                AppendLog(missing.Count + " Programm(e) fehlen.");
                if (missing.Count > 0) InstallWork(missing, list, loc);
            });
            foreach (var ud in Directory.GetDirectories(dir, "Benutzerdaten_*"))
                step("Benutzerdaten", () => Tools.RestoreUserData(ud));
            AppendLog("✔ Umzugspaket wiederhergestellt." + (cancelRequested ? " (abgebrochen)" : ""));
            AppendLog("  Tipp: Einmal neu starten, damit alle Treiber aktiv werden.");
        }

        void BuildPackage(string dir, bool withUserData)
        {
            Directory.CreateDirectory(dir);
            AppendLog("Umzugspaket: " + dir);
            Action<string, Action> step = (name, a) =>
            {
                if (cancelRequested) return;
                try { a(); } catch (Exception ex) { AppendLog("⚠ " + name + ": " + ex.Message); }
            };
            step("Programmliste", () =>
            {
                var list = ProgramManager.ScanAll();
                ProgramManager.Save(Path.Combine(dir, "Programme_" + Environment.MachineName + ".json"), list);
                AppendLog("✔ Programmliste (" + list.Count + ")");
                UI(() => { apps = list; FillList(); });
            });
            step("Treiber", () => Tools.ExportDrivers(dir));
            step("WLAN", () => Tools.ExportWifi(dir));
            step("BitLocker", () => Tools.SaveBitLockerKeys(Path.Combine(dir, "BitLocker-Schluessel.txt")));
            step("Systeminfo", () => File.WriteAllText(Path.Combine(dir, "Systeminfo.txt"), Tools.SystemInfo(), System.Text.Encoding.UTF8));
            step("Lizenz", () => File.WriteAllText(Path.Combine(dir, "Windows-Lizenz.txt"), Tools.LicenseInfo(), System.Text.Encoding.UTF8));
            if (withUserData) step("Benutzerdaten", () => Tools.BackupUserData(dir));
            AppendLog("✔ Umzugspaket fertig: " + dir);
            AppendLog("  Achtung: enthält WLAN-Passwörter und BitLocker-Schlüssel – sicher aufbewahren!");
        }
    }
}
