using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Global Settings (RetroSync 3.0): PS5 connection, global backup root & retention, remote power-on,
// updates, startup/tray, and language. Platform-specific paths live inside each platform section.
namespace RetroSync
{
    class SettingsPage : Page
    {
        const int LabelW = 256;
        const int FieldX = 280;

        readonly Panel body;
        readonly List<CardPanel> cards = new List<CardPanel>();
        readonly Panel footer;
        readonly DarkButton save, revert;
        readonly Label dirtyLbl;
        CardPanel wakeCard, debugCard;
        DarkButton debugToggle;
        Panel debugBody;
        Toggle simUpdate, simPs5;
        bool debugOpen;

        DarkTextField host, port, user, pass, timeout, backup, keep, emuKeep;
        Toggle autoStart, toTray, checkUpd;
        DarkTextField cred, waitS, settleS, pollS;
        Segmented after, langSeg;
        Toggle useDdp, signInAfterWake, keepAwake, restNotice;
        Label wakeResult, connResult, agentStatus, updResult;
        DarkButton pairBtn, restBtn, probeBtn, testWakeBtn, connBtn, updBtn;

        public SettingsPage(MainWindow w) : base(w, "settings", "Settings")
        {
            body = new Panel { AutoScroll = true, BackColor = Theme.Content };
            body.HandleCreated += (s, e) => Theme.DarkScrollbars(body);
            Controls.Add(body);
            footer = new Panel { BackColor = Theme.Content };
            Controls.Add(footer);
            save = new DarkButton(Lang.T("Save", "Salva"), BtnKind.Primary, Ico.Check) { Width = 110 };
            save.Click += (s, e) => Save();
            revert = new DarkButton(Lang.T("Discard changes", "Annulla modifiche")) { };
            revert.Click += (s, e) => Load();
            dirtyLbl = Ui.Label(footer, "Platform folders are configured directly inside each section (Paths panel).", Theme.F12, Theme.Muted, 0, 10);
            footer.Controls.Add(save); footer.Controls.Add(revert);
            Build();
            Load();
        }

        public override string Subtitle { get { return Demo.On ? @"C:\Users\User\Documents\RetroSync\RetroSync.settings.json" : SettingsStore.SettingsPath; } }
        public override void SettingsChanged() { Load(); }

        // ------------------------------------------------------------------ building
        CardPanel Card(string title, string hint = null)
        {
            var c = new CardPanel(title) { Hint = hint, Width = 900 };
            cards.Add(c); body.Controls.Add(c);
            return c;
        }

        DarkTextField Row(CardPanel c, ref int y, string label, string placeholder = null, bool pwd = false, int width = 0, string helpTitle = null, string helpBody = null)
        {
            Ui.Label(c, label, Theme.F13, Theme.TextSoft, 18, y + 7, LabelW, 20);
            var f = new DarkTextField("", placeholder, pwd) { BackColor = Theme.Card };
            int rightReserve = !string.IsNullOrEmpty(helpBody) ? 44 : 18;
            int fw = width > 0 ? width : c.Width - FieldX - rightReserve;
            f.SetBounds(FieldX, y, fw, 32);
            if (width == 0) f.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            c.Controls.Add(f);
            if (!string.IsNullOrEmpty(helpBody))
            {
                var hb = new HelpBadge(helpTitle ?? label, helpBody) { BackColor = Theme.Card };
                hb.Location = new Point(f.Right + 8, y + 7);
                if (width == 0) hb.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                c.Controls.Add(hb);
            }
            y += 40;
            return f;
        }

        Toggle ToggleRow(CardPanel c, ref int y, string label, bool initial, string helpTitle = null, string helpBody = null)
        {
            var t = Ui.Add(c, new Toggle(label, initial), FieldX, y + 2);
            int maxW = c.Width - FieldX - (!string.IsNullOrEmpty(helpBody) ? 46 : 20);
            if (t.Width > maxW) t.Width = maxW;
            if (!string.IsNullOrEmpty(helpBody))
            {
                var hb = new HelpBadge(helpTitle ?? label, helpBody) { BackColor = Theme.Card };
                hb.Location = new Point(t.Right + 6, y + 5);
                c.Controls.Add(hb);
            }
            y += 34;
            return t;
        }

        void Folder(DarkTextField f)
        {
            f.AddBrowse(() => { using (var d = new FolderBrowserDialog { SelectedPath = f.Text }) if (d.ShowDialog(FindForm()) == DialogResult.OK) f.Text = d.SelectedPath; });
        }

        void Build()
        {
            int y;
            var c = Card("Connection PS5", "payload FTP server (e.g. ftpsrv / etaHEN)");
            y = 50;
            host = Row(c, ref y, "PS5 IP address", "192.168.1.50", false, 220, "PS5 IP address", "Local network IP of your PS5 (e.g. 192.168.1.50). Use a static IP or DHCP reservation so it never changes.");
            port = Row(c, ref y, "FTP port", "2121", false, 100);
            user = Row(c, ref y, "FTP user", "anonymous", false, 220);
            pass = Row(c, ref y, "FTP password", "", true, 220);
            timeout = Row(c, ref y, "FTP timeout (s)", "20", false, 100, "FTP timeout (s)", "Seconds to wait for the PS5 FTP server before reporting a connection timeout. Increase if you use slow Wi-Fi.");
            connBtn = Ui.Add(c, new DarkButton(Lang.T("Test connection", "Prova connessione"), BtnKind.Normal, Ico.Link, true), FieldX, y);
            connBtn.Click += (s, e) => TestConnection();
            connResult = Ui.Label(c, "", Theme.F125, Theme.Muted, FieldX + connBtn.Width + 10, y + 5, 480, 20);
            connResult.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            c.Height = y + 44;

            c = Card("Backup", "global backup root and retention");
            y = 50;
            backup = Row(c, ref y, "Backup folder", null, false, 0, "Backup folder", "Global folder where RetroSync stores dated safety copies before overwriting saves, plus Recomp and per-emulator backups.");
            Folder(backup);
            keep = Row(c, ref y, "Backups to keep", "20", false, 100, "Backups to keep", "Maximum number of dated safety backup folders to keep per sync module before pruning the oldest ones.");
            emuKeep = Row(c, ref y, "Versions per emulator", "10", false, 100, "Versions per emulator", "Maximum number of dated folder snapshots to keep for each per-emulator backup.");
            Ui.Label(c, "Mirror folders and emulator paths are configured inside each section's Paths panel.", Theme.F12, Theme.Muted, FieldX, y, 560, 20).Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            c.Height = y + 32;

            wakeCard = c = Card("Remote power-on", "PS5 Remote Play · UDP 9302 / 9295");
            y = 50;
            c.PaintExtra = PaintWakeStatus;
            y += 56;
            Ui.Label(c, Lang.T("1. Pair once (recommended)", "1. Associa una volta (consigliato)"), Theme.S13, Theme.Text, 18, y, 400, 22); y += 28;
            pairBtn = Ui.Add(c, new DarkButton(Lang.T("Pair PS5"), BtnKind.Primary, Ico.Link, true), FieldX, y);
            pairBtn.Click += (s, e) => Pair();
            Ui.Label(c, "The PS5 must be on, with your user signed in, Remote Play enabled and the ELF loader listening on port 9021 (jailbreak started). " +
                "RetroSync sends a small payload that reads the Account ID and PIN, then pairs by itself — nothing to type.",
                Theme.F12, Theme.Muted, FieldX, y + 38, 580, 40).Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            y += 84;
            Ui.Label(c, Lang.T("2. Or enter a wake credential", "2. Oppure inserisci un codice di accensione"), Theme.S13, Theme.Text, 18, y, 400, 22); y += 28;
            cred = Row(c, ref y, "Credential (user-credential)", "decimal, or PS5-RegistKey (hex)", false, 360, "Credential (user-credential)", "Optional manual Remote Play credential (decimal user-credential or hex PS5-RegistKey from chiaki-ng or similar tools) if you prefer not to use Pair PS5.");
            y += 6;
            Ui.Label(c, Lang.T("3. Behaviour", "3. Comportamento"), Theme.S13, Theme.Text, 18, y, 400, 22); y += 28;
            Ui.Label(c, Lang.T("After wake", "Dopo l'accensione"), Theme.F13, Theme.TextSoft, 18, y + 7, LabelW, 20);
            after = new Segmented();
            after.Add("Sync saves", Ico.Save); after.Add("Sync RetroArch", Ico.Gamepad); after.Add("Sync all", Ico.Sync); after.Add("Wake only", Ico.Power);
            after.ItemClicked += i => after.SelectedIndex = i;
            Ui.Add(c, after, FieldX, y);
            var afterHelp = new HelpBadge("After wake", "Chooses which action runs automatically when you click 'Wake and sync' once the PS5 FTP server comes online.") { BackColor = Theme.Card };
            afterHelp.Location = new Point(after.Right + 8, y + 9);
            c.Controls.Add(afterHelp);
            y += 44;
            waitS = Row(c, ref y, "Max FTP wait (s)", "180", false, 100, "Max FTP wait (s)", "How many seconds to wait for the PS5 FTP server to start after waking the console from rest mode.");
            settleS = Row(c, ref y, "Wait after FTP (s)", "8", false, 100, "Wait after FTP (s)", "Extra pause in seconds after FTP answers, giving payloads and USB drives time to finish mounting.");
            useDdp = ToggleRow(c, ref y, "Read PS5 status over the network (rest / awake / firmware)", true, "Network status", "Queries the PS5 via UDP 9302 (Remote Play discovery) to distinguish rest mode, awake, and firmware version.");
            signInAfterWake = ToggleRow(c, ref y, Lang.T("After wake: sign in (Remote Play session, no video) — experimental",
                "Dopo l'accensione: accedi (sessione Remote Play, senza video) — sperimentale"), true, "Sign in after wake", "Opens a headless Remote Play session right after network wake so the PS5 signs in and does not return to rest mode after 5 minutes.");
            keepAwake = ToggleRow(c, ref y, Lang.T("During sync/backup: keep the PS5 awake (console agent or helper)",
                "Durante sync/backup: tieni il PS5 sveglio (agent sulla console o helper)"), true, "Keep PS5 awake", "Resets the PS5 idle timer during long sync or backup operations using retrosync-agent or the awake helper.");
            restNotice = ToggleRow(c, ref y, Lang.T("Show rest mode notice", "Mostra l'avviso della modalità riposo"), true, "Rest mode notice", "Shows a confirmation notice before sending the PS5 into rest mode.");
            restNotice.CheckedChanged += (s, e) =>
            {
                S.Wake.ShowRestNotice = restNotice.Checked;
                if (!Demo.On) { try { SettingsStore.Save(S); } catch (Exception ex) { W.Log("ERROR saving settings: " + ex.Message); } }
            };
            agentStatus = Ui.Label(c, Lang.T("Console agent: not checked yet", "Agent sulla console: non ancora verificato"), Theme.F12, Theme.Muted, FieldX, y, 580, 20);
            agentStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            y += 28;
            pollS = Row(c, ref y, "Status check every (s)", "20 (0 = never)", false, 100, "Status check every (s)", "Background polling interval in seconds to check whether the PS5 is online or in rest mode. Set 0 to disable.");
            probeBtn = Ui.Add(c, new DarkButton(Lang.T("Check status"), BtnKind.Normal, Ico.Search, true), FieldX, y);
            probeBtn.Click += (s, e) => Probe();
            testWakeBtn = Ui.Add(c, new DarkButton(Lang.T("Test wake"), BtnKind.Normal, Ico.Power, true), FieldX + probeBtn.Width + 8, y);
            testWakeBtn.Click += (s, e) => TestWake();
            restBtn = Ui.Add(c, new DarkButton(Lang.T("Rest mode"), BtnKind.Normal, Ico.Power, true), testWakeBtn.Right + 8, y);
            restBtn.Click += (s, e) => W.Rest();
            wakeResult = Ui.Label(c, "", Theme.F125, Theme.Muted, restBtn.Right + 10, y + 5, 280, 20);
            wakeResult.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            y += 40;
            var chk = Ui.Label(c, MainWindow.WakeChecklist, Theme.F12, Theme.Muted, FieldX, y, 580, 92);
            chk.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            y += 96;
            c.Height = y + 8;

            c = Card("Application & Updates");
            y = 48;
            Ui.Label(c, "Language / Lingua", Theme.F13, Theme.TextSoft, 18, y + 7, LabelW, 20);
            langSeg = new Segmented();
            foreach (var n in Lang.Names) langSeg.Add(n);
            langSeg.ItemClicked += i => langSeg.SelectedIndex = i;
            Ui.Add(c, langSeg, FieldX, y); y += 44;
            Ui.Label(c, "Updates", Theme.F13, Theme.TextSoft, 18, y + 4, LabelW, 20);
            checkUpd = ToggleRow(c, ref y, "Check GitHub for a newer version at start (once a day)", true, "Automatic updates", "Checks the latest GitHub release of aleksejsgx/RetroSync once a day at startup. Nothing is installed without your confirmation.");
            updBtn = Ui.Add(c, new DarkButton("Check for updates now", BtnKind.Normal, Ico.Download, true), FieldX, y);
            updBtn.Click += (s, e) => W.CheckForUpdates(true, r => { if (updResult != null) updResult.Text = r; });
            updResult = Ui.Label(c, "", Theme.F125, Theme.Muted, FieldX + updBtn.Width + 10, y + 5, 380, 20);
            updResult.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            y += 40;
            if (Program.SponsorsEnabled)
            {
                var sp = Ui.Add(c, new DarkButton("Support RetroSync (GitHub Sponsors)", BtnKind.Normal, Ico.Link, true), FieldX, y);
                sp.Click += (s, e) => { try { Process.Start(Program.SponsorsUrl); } catch { } };
                y += 40;
            }

            autoStart = ToggleRow(c, ref y, Lang.T("Start with Windows (this exe, hidden in the tray)", "Avvia con Windows (questo exe, nascosto nell'area di notifica)"), false, "Start with Windows", "Launches RetroSync automatically when you sign in to Windows, starting hidden in the notification area.");
            toTray = ToggleRow(c, ref y, Lang.T("Close (X) to the notification area (tray icon)", "Chiudi (X) nell'area di notifica (icona)"), false, "Close to tray", "Clicking X hides RetroSync in the system tray instead of exiting. Clicking minimize (-) always minimizes normally to the taskbar. Use Exit in the tray menu to quit.");
            y += 6;

            Ui.Label(c, "Advanced rules (key filters, exclusions, path mappings): editable in RetroSync.settings.json.", Theme.F125, Theme.Muted, 18, y, 640, 20).Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var open = Ui.Add(c, new DarkButton(Lang.T("Open RetroSync.settings.json", "Apri RetroSync.settings.json"), BtnKind.Normal, Ico.Folder, true), 18, y + 28);
            open.Click += (s, e) =>
            {
                try { if (!File.Exists(SettingsStore.SettingsPath)) SettingsStore.Save(S); Process.Start("notepad.exe", "\"" + SettingsStore.SettingsPath + "\""); }
                catch (Exception ex) { DarkDialog.Info(FindForm(), "Could not open", ex.Message, Ico.Warning, Theme.Warn); }
            };
            var folder = Ui.Add(c, new DarkButton(Lang.T("Open program folder", "Apri cartella del programma"), BtnKind.Normal, Ico.Folder, true), 28 + open.Width, y + 28);
            folder.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + SettingsStore.ExeDir + "\""); } catch { } };
            c.Height = y + 72;

            BuildDebug();
        }

        // ------------------------------------------------------------------ debug options (collapsed by default, never saved)
        const int DebugHeaderH = 44, DebugBodyH = 96;

        void BuildDebug()
        {
            debugCard = new CardPanel("") { Width = 900, Height = DebugHeaderH };
            cards.Add(debugCard); body.Controls.Add(debugCard);
            debugToggle = new DarkButton(Lang.T("Show debug options"), BtnKind.Ghost, null, true) { BackColor = Theme.Card };
            debugToggle.Location = new Point(10, 6);
            debugToggle.Click += (s, e) => SetDebugOpen(!debugOpen);
            debugCard.Controls.Add(debugToggle);
            var hb = new HelpBadge(Lang.T("Debug options"), Lang.T("Tools for testing the interface without waiting for a real event. They are not saved: everything returns to normal when RetroSync is restarted.")) { BackColor = Theme.Card };
            hb.Location = new Point(debugToggle.Right + 8, 13);
            debugCard.Controls.Add(hb);

            debugBody = new Panel { BackColor = Theme.Card, Visible = false };
            debugCard.Controls.Add(debugBody);
            simUpdate = new Toggle(Lang.T("Simulate available update"), Demo.UpdatePreview) { BackColor = Theme.Card };
            simUpdate.Location = new Point(FieldX - 10, 6);
            simUpdate.CheckedChanged += (s, e) => W.SetSimulatedUpdate(simUpdate.Checked);
            debugBody.Controls.Add(simUpdate);
            var h1 = new HelpBadge(Lang.T("Simulate available update"), Lang.T("Shows the update badge in the top bar for a simulated release (3.1.0). Click the badge to preview the update dialog: the download and installation are simulated and no file is downloaded, changed or installed. Turn it off to hide the badge.")) { BackColor = Theme.Card };
            h1.Location = new Point(simUpdate.Right + 6, 5);
            debugBody.Controls.Add(h1);
            simPs5 = new Toggle(Lang.T("Simulate PS5 online (green LED)"), Demo.SimulatePs5) { BackColor = Theme.Card };
            simPs5.Location = new Point(FieldX - 10, 44);
            simPs5.CheckedChanged += (s, e) => W.SetSimulatedPs5(simPs5.Checked);
            debugBody.Controls.Add(simPs5);
            var h2 = new HelpBadge(Lang.T("Simulate PS5 online (green LED)"), Lang.T("Lets you try the program while the PS5 is off: the top bar, sidebar and Dashboard report the PS5 as online and the sections show sample data instead of connection errors. Nothing is read from or written to the PS5 or your files; sync, backup, wake and rest mode only show a notice. Turn it off to restore the real PS5 detection immediately.")) { BackColor = Theme.Card };
            h2.Location = new Point(simPs5.Right + 6, 43);
            debugBody.Controls.Add(h2);
        }

        void SetDebugOpen(bool open)
        {
            debugOpen = open;
            debugToggle.Text = Lang.T(open ? "Hide debug options" : "Show debug options");
            debugToggle.Width = debugToggle.PreferredWidth;
            foreach (Control c in debugCard.Controls) { var hb = c as HelpBadge; if (hb != null) hb.Left = debugToggle.Right + 8; }
            debugCard.Height = open ? DebugHeaderH + DebugBodyH : DebugHeaderH;
            debugBody.Visible = open;
            if (simUpdate != null) simUpdate.SetSilently(Demo.UpdatePreview);
            if (simPs5 != null) simPs5.SetSilently(Demo.SimulatePs5);
            DoLayout();
            if (open) body.ScrollControlIntoView(debugCard);
        }

        public void ExpandDebug() { SetDebugOpen(true); }

        protected override void DoLayout()
        {
            footer.SetBounds(0, Height - 44, Width, 44);
            save.Width = Math.Max(100, save.PreferredWidth);
            revert.Width = revert.PreferredWidth;
            save.Location = new Point(Width - save.Width, 8);
            revert.Location = new Point(save.Left - 10 - revert.Width, 8);
            dirtyLbl.Location = new Point(0, 14);
            dirtyLbl.Width = Math.Max(80, revert.Left - 14);
            body.SetBounds(0, 0, Width, Height - 54);
            int y = -body.VerticalScroll.Value;
            int cw = Width - 22;
            foreach (var c in cards)
            {
                c.SetBounds(0, y, cw, c.Height);
                y += c.Height + 14;
            }
            if (debugBody != null) debugBody.SetBounds(0, DebugHeaderH, debugCard.Width, DebugBodyH);
        }

        public void ScrollToCard(string prefix)
        {
            var c = cards.Find(x => x.Title != null && x.Title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (c == null) return;
            body.AutoScrollPosition = new Point(0, c.Top - body.AutoScrollPosition.Y - 4);
        }

        public void ScrollToWake()
        {
            if (wakeCard == null) return;
            body.ScrollControlIntoView(wakeCard);
            body.AutoScrollPosition = new Point(0, wakeCard.Top - body.AutoScrollPosition.Y);
            pairBtn.Focus();
        }

        // ------------------------------------------------------------------ load / save
        void Load()
        {
            var s = S;
            host.Text = s.FtpHost; port.Text = s.FtpPort.ToString(); user.Text = s.FtpUser; pass.Text = s.FtpPassword; timeout.Text = s.FtpTimeoutSeconds.ToString();
            backup.Text = s.BackupRoot; keep.Text = s.BackupKeep.ToString(); emuKeep.Text = s.Ui.EmulatorBackupKeep.ToString();
            cred.Text = !string.IsNullOrEmpty(s.Wake.Credential) ? s.Wake.Credential : s.Wake.RegistKey;
            after.SelectedIndex = s.Wake.AfterWake == "saves" ? 0 : s.Wake.AfterWake == "config" ? 1 : s.Wake.AfterWake == "none" ? 3 : 2;
            waitS.Text = s.Wake.WaitSeconds.ToString(); settleS.Text = s.Wake.SettleSeconds.ToString();
            useDdp.SetSilently(s.Wake.UseDiscovery);
            signInAfterWake.SetSilently(s.Wake.SignInAfterWake); keepAwake.SetSilently(s.Wake.KeepAwakeDuringJobs);
            restNotice.SetSilently(s.Wake.ShowRestNotice);
            pollS.Text = s.Ui.StatusPollSeconds.ToString();
            autoStart.SetSilently(Autostart.IsEnabled()); toTray.SetSilently(s.Ui.MinimizeToTray);
            langSeg.SelectedIndex = Lang.IndexOf(s.Ui.Language);
            checkUpd.SetSilently(s.Ui.CheckForUpdates);
            wakeCard.Invalidate();
            RefreshAgentStatus();
        }

        static bool Int(DarkTextField f, int min, int max, out int v) { return int.TryParse(f.Text.Trim(), out v) && v >= min && v <= max; }

        bool Save()
        {
            int p, k, to, ek, ws, ss, ps;
            if (!Int(port, 1, 65535, out p)) return Fail("Port must be a number between 1 and 65535.");
            if (!Int(keep, 1, 100000, out k)) return Fail("Backups to keep must be at least 1.");
            if (!Int(timeout, 3, 600, out to)) return Fail("FTP timeout must be between 3 and 600 seconds.");
            if (!Int(emuKeep, 1, 1000, out ek)) return Fail("Versions per emulator must be at least 1.");
            if (!Int(waitS, 20, 1800, out ws)) return Fail("Max wait must be between 20 and 1800 seconds.");
            if (!Int(settleS, 0, 300, out ss)) return Fail("Wait after FTP must be between 0 and 300 seconds.");
            if (!Int(pollS, 0, 3600, out ps)) return Fail("Status check must be between 0 (never) and 3600 seconds.");
            string credErr;
            if (!ApplyCredential(cred.Text, out credErr)) return Fail(credErr);
            var s = S;
            s.FtpHost = host.Text.Trim(); s.FtpPort = p; s.FtpUser = user.Text.Trim(); s.FtpPassword = pass.Text; s.FtpTimeoutSeconds = to;
            s.BackupRoot = backup.Text.Trim().TrimEnd('\\'); s.BackupKeep = k;
            s.Ui.EmulatorBackupKeep = ek;
            s.Wake.AfterWake = after.SelectedIndex == 0 ? "saves" : after.SelectedIndex == 1 ? "config" : after.SelectedIndex == 3 ? "none" : "all";
            s.Wake.WaitSeconds = ws; s.Wake.SettleSeconds = ss; s.Wake.UseDiscovery = useDdp.Checked;
            s.Wake.SignInAfterWake = signInAfterWake.Checked; s.Wake.KeepAwakeDuringJobs = keepAwake.Checked;
            s.Wake.ShowRestNotice = restNotice.Checked;
            s.Ui.StatusPollSeconds = ps;
            s.Ui.MinimizeToTray = toTray.Checked; s.Ui.StartWithWindows = autoStart.Checked;
            string oldLang = Lang.Normalize(s.Ui.Language);
            s.Ui.Language = Lang.Codes[Math.Max(0, Math.Min(Lang.Codes.Length - 1, langSeg.SelectedIndex))];
            bool langChanged = oldLang != s.Ui.Language;
            s.Ui.CheckForUpdates = checkUpd.Checked;
            if (!Demo.On && autoStart.Checked != Autostart.IsEnabled())
            {
                try { Autostart.Set(autoStart.Checked); W.Log(autoStart.Checked ? "Start with Windows: on (" + Autostart.Command + ")" : "Start with Windows: off"); }
                catch (Exception ex) { W.Log("ERROR autostart: " + ex.Message); }
            }
            if (Demo.On) { W.Log("Demo: settings not written to disk."); W.SettingsSaved(); return true; }
            try { SettingsStore.Save(s); W.Log("Settings saved."); }
            catch (Exception ex) { W.Log("ERROR saving settings: " + ex.Message); return Fail(Lang.T("Could not save:") + " " + ex.Message); }
            W.SettingsSaved();
            Load();
            if (langChanged && !Demo.On)
            {
                if (DarkDialog.Ask(FindForm(), Lang.T("Language changed"), Lang.T("Restart RetroSync now to show every page in the new language?"), Lang.T("Restart now"), Lang.T("Later"), Ico.Gear) == DialogResult.OK)
                    W.RestartApp();
            }
            return true;
        }

        bool ApplyCredential(string text, out string err)
        {
            err = null;
            text = (text ?? "").Trim();
            var w = S.Wake;
            if (text.Length == 0) { w.Credential = ""; w.RegistKey = ""; return true; }
            ulong v;
            if (text.All(char.IsDigit) && ulong.TryParse(text, out v) && v > 0)
            {
                if (text != w.Credential) { w.Credential = text; if (w.RegistKey.Length > 0 && SafeCred(w.RegistKey) != v) w.RegistKey = ""; }
                return true;
            }
            try
            {
                v = RemotePlay.CredentialFromRegistKey(text);
                if (v == 0) throw new Exception();
                w.RegistKey = text; w.Credential = v.ToString();
                return true;
            }
            catch { err = "The wake credential must be a decimal number (user-credential) or the hex PS5-RegistKey."; return false; }
        }

        static ulong SafeCred(string rk) { try { return RemotePlay.CredentialFromRegistKey(rk); } catch { return 0; } }
        bool Fail(string msg) { DarkDialog.Info(FindForm(), "Settings", msg, Ico.Warning, Theme.Warn); return false; }

        void TestConnection()
        {
            string h = host.Text.Trim(); int p;
            if (!int.TryParse(port.Text.Trim(), out p)) { connResult.Text = Lang.T("Invalid port"); return; }
            connResult.ForeColor = Theme.Muted; connResult.Text = Lang.F("Testing {0}:{1}…", h, p);
            connBtn.Enabled = false;
            Task.Factory.StartNew(() => { int ms; bool ok = Ps5Probe.FtpAnswers(h, p, 2500, out ms); return ok ? ms : -1; }).ContinueWith(t =>
            {
                connBtn.Enabled = true;
                int ms = t.IsFaulted ? -1 : t.Result;
                connResult.ForeColor = ms >= 0 ? Theme.Ok : Theme.Bad;
                connResult.Text = ms >= 0 ? "✔ " + Lang.F("FTP answers ({0} ms)", ms) : "✖ " + Lang.F("No reply on {0}:{1}", h, p);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Probe()
        {
            string h = host.Text.Trim();
            wakeResult.ForeColor = Theme.Muted; wakeResult.Text = "Asking status from " + h + " (UDP 9302)…";
            probeBtn.Enabled = false;
            Task.Factory.StartNew(() => Ddp.Probe(h, 1500, 3)).ContinueWith(t =>
            {
                probeBtn.Enabled = true;
                var d = t.IsFaulted ? null : t.Result;
                if (d == null) { wakeResult.ForeColor = Theme.Bad; wakeResult.Text = "No reply (PS5 fully off, wrong IP or different network)"; return; }
                wakeResult.ForeColor = d.Standby ? Theme.Blue : d.Awake ? Theme.Ok : Theme.Warn;
                wakeResult.Text = (d.Standby ? Lang.T("In rest mode") : d.Awake ? Lang.T("Awake") : d.Code + " " + d.StatusText) +
                    (d.HostName.Length > 0 ? " · " + d.HostName : "") + (d.Firmware.Length > 0 ? " · firmware " + d.Firmware : "");
                W.Log("Remote Play status: " + wakeResult.Text);
                RefreshAgentStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        public void SyncRestNotice() { if (restNotice != null) restNotice.SetSilently(S.Wake.ShowRestNotice); }

        void TestWake()
        {
            string err;
            if (cred.Text.Trim() != (S.Wake.Credential ?? "") && cred.Text.Trim() != (S.Wake.RegistKey ?? ""))
            {
                if (!ApplyCredential(cred.Text, out err)) { Fail(err); return; }
                if (!Demo.On) { try { SettingsStore.Save(S); } catch { } }
            }
            if (!S.Wake.IsConfigured()) { Fail("Pair the PS5 first, or enter a wake credential."); return; }
            W.Wake(false);
        }

        void Pair()
        {
            if (W.Busy) return;
            string h = host.Text.Trim();
            if (h.Length == 0) { Fail(Lang.T("Enter the PS5 IP first (Connection section).")); return; }
            if (Demo.Sample) { DarkDialog.Info(FindForm(), Demo.NoticeTitle, Demo.NoticeText("Demo mode does not send anything.")); return; }
            W.SetBusy(true);
            pairBtn.Enabled = false;
            wakeResult.ForeColor = Theme.Muted; wakeResult.Text = "Pairing with " + h + "…";
            W.Log("Pairing automatica con " + h + "…");
            string acc = null;
            Task.Factory.StartNew(() => PairHelper.Pair(h, W.Log, out acc)).ContinueWith(t =>
            {
                W.SetBusy(false);
                pairBtn.Enabled = true;
                if (t.IsFaulted)
                {
                    string m = MainWindow.Root(t.Exception);
                    W.Log("ERROR pairing: " + m);
                    wakeResult.ForeColor = Theme.Bad; wakeResult.Text = "Pairing failed";
                    DarkDialog.Info(FindForm(), "Pairing failed", m, Ico.Warning, Theme.Bad);
                    return;
                }
                var r = t.Result;
                var w = S.Wake;
                w.AccountId = acc ?? ""; w.RegistKey = r.RegistKey; w.RpKey = r.RpKey; w.Mac = r.Mac; w.Nickname = r.Nickname;
                w.Credential = RemotePlay.CredentialFromRegistKey(r.RegistKey).ToString();
                w.PairedOn = DateTime.Now.ToString("dd/MM/yyyy HH:mm");
                try { SettingsStore.Save(S); } catch (Exception ex) { W.Log("ERROR saving settings: " + ex.Message); }
                W.Log("Paired with " + (r.Nickname.Length > 0 ? r.Nickname : "PS5") + " (" + r.Mac + "). Wake credential saved.");
                ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Pairing PS5", Detail = "paired with " + r.Nickname, Status = "ok" });
                cred.Text = w.Credential;
                wakeResult.ForeColor = Theme.Ok; wakeResult.Text = "✔ " + Lang.F("Paired with {0}", r.Nickname);
                wakeCard.Invalidate();
                W.SettingsSaved();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void RefreshAgentStatus()
        {
            if (agentStatus == null) return;
            if (Demo.On) { agentStatus.ForeColor = Theme.Muted; agentStatus.Text = Lang.T("Console agent: (demo)", "Agent sulla console: (demo)"); return; }
            string ip = host.Text.Trim();
            if (ip.Length == 0) { agentStatus.ForeColor = Theme.Muted; agentStatus.Text = Lang.T("Console agent: set the PS5 IP first", "Agent sulla console: imposta prima l'IP del PS5"); return; }
            agentStatus.ForeColor = Theme.Muted;
            agentStatus.Text = Lang.T("Console agent: checking…", "Agent sulla console: verifica…");
            var snap = S; snap.FtpHost = ip;
            Task.Factory.StartNew(() => { AgentStatus st; bool ok = AgentClient.TryProbe(snap, out st); return new object[] { ok, st }; }).ContinueWith(t =>
            {
                if (t.IsFaulted || agentStatus == null) return;
                bool ok = (bool)((object[])t.Result)[0];
                var st = (AgentStatus)((object[])t.Result)[1];
                if (ok)
                {
                    agentStatus.ForeColor = Theme.Ok;
                    agentStatus.Text = Lang.T("Console agent: online", "Agent sulla console: online") +
                        " · v" + st.Version + " · port " + st.Port + " · up " + st.UptimeSec + " s" +
                        (st.KeepAwakeLeft > 0 ? " · keep-awake " + st.KeepAwakeLeft + " s" : "");
                }
                else
                {
                    agentStatus.ForeColor = Theme.Warn;
                    agentStatus.Text = Lang.T("Console agent: not reachable", "Agent sulla console: non raggiungibile") +
                        " (port " + AgentClient.PortOf(snap) + ") — " + Lang.T("add retrosync-agent to Payload Manager autoload", "aggiungi retrosync-agent all'autoload di Payload Manager");
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void PaintWakeStatus(Graphics g)
        {
            var w = S.Wake;
            var r = new Rectangle(18, 48, wakeCard.Width - 36, 46);
            bool ok = w.IsConfigured();
            Theme.FillRound(g, Theme.Alpha(ok ? Theme.Ok : Theme.Muted, 22), r, 6);
            Theme.DrawRound(g, Theme.Alpha(ok ? Theme.Ok : Theme.Muted, 80), r, 6);
            Icons.Draw(g, ok ? Ico.Check : Ico.Power, new RectangleF(r.X + 14, r.Y + 14, 17, 17), ok ? Theme.Ok : Theme.Muted, 1.7f);
            string t = ok
                ? (w.Nickname.Length > 0
                    ? Lang.T("Configured", "Configurata") + " · " + Lang.T("paired with ", "associato a ") + w.Nickname
                      + (w.Mac.Length > 0 ? " (" + w.Mac + ")" : "")
                      + (w.PairedOn.Length > 0 ? Lang.T(" on ", " il ") + w.PairedOn : "")
                    : Lang.T("Configured · wake credential entered manually", "Configurata · codice di accensione inserito a mano"))
                : Lang.T("Not configured · pair the PS5 once to wake it from rest mode",
                    "Non configurata · associa il PS5 una volta per accenderlo dalla modalità riposo");
            Theme.Text1(g, t, Theme.S13, Theme.Text, new Rectangle(r.X + 42, r.Y, r.Width - 50, r.Height));
        }
    }
}
