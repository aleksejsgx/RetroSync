using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// RetroSync 2.2 main window: sidebar navigation, page host, global header (status chips + dry-run),
// PS5 status polling and the remote power-on flow. The sync engines are used exactly as in v1.
namespace RetroSync
{
    abstract class Page : Panel
    {
        protected readonly MainWindow W;
        public readonly string Key;
        public string Title;

        protected Page(MainWindow w, string key, string title)
        {
            W = w; Key = key; Title = title;
            BackColor = Theme.Content;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public virtual string Subtitle { get { return ""; } }
        public virtual void Entered() { }
        public virtual void BusyChanged(bool busy) { }
        public virtual void StatusChanged() { }
        public virtual void DryRunChanged() { }
        public virtual void SettingsChanged() { }
        protected abstract void DoLayout();
        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); if (Ready && Width > 0 && Height > 0) DoLayout(); }
        public bool Ready;   // set by MainWindow once the page is fully constructed
        protected AppSettings S { get { return W.Settings; } }
    }

    class NavItem
    {
        public string Key, Text, Tag;
        public Ico Icon;
        public bool Enabled = true;
        public int Count;
        public Rectangle Bounds;
    }

    class MainWindow : Form
    {
        public AppSettings Settings;
        public bool Busy { get; private set; }
        public bool DryRun;
        public Ps5State Status = new Ps5State { Power = Ps5Power.Unknown };
        public event Action<string> LogAdded;
        public readonly List<string> LogLines = new List<string>();
        public string MachineName = Environment.MachineName;

        const int SideW = 224;
        readonly List<NavItem> nav = new List<NavItem>();
        NavItem hoverNav;
        string current;
        readonly ContentHost host;
        readonly Dictionary<string, Page> pages = new Dictionary<string, Page>();
        readonly Chip chipPc, chipPs5;
        readonly Toggle dryToggle;
        readonly HelpBadge dryHelp;
        readonly DarkButton updateBtn;
        UpdateInfo pendingUpdate;
        readonly Banner wakeBanner;
        readonly DarkButton wakeCancel;
        bool wakeCancelRequested, wakeRunning, polling;
        Color wakeTint = Theme.Accent;
        readonly Timer pollTimer;

        public DashboardPage Dashboard { get { return (DashboardPage)pages["dashboard"]; } }
        public RetroArchPage RetroArch { get { return (RetroArchPage)pages["retroarch"]; } }
        public Ps2Page Ps2 { get { return (Ps2Page)pages["ps2"]; } }
        public BackupPage Backup { get { return (BackupPage)pages["backup"]; } }

        // ---- notification area (New in 2.2)
        NotifyIcon tray;
        bool exiting, trayHintShown, trayAvailable;
        public static bool StartHidden;   // set by --minimized (autostart)
        public static System.Threading.EventWaitHandle ShowSignal;  // second-instance restore (Program.cs)
        AwakeHelper awake;

        public MainWindow(string startPage)
        {
            string err;
            Settings = SettingsStore.Load(out err); Lang.Apply(Settings);
            if (Demo.On) Demo.PrepareSettings(Settings);
            Text = "RetroSync " + Program.Version + (Demo.On ? "  \u2014  DEMO (sample data)" : "");
            ClientSize = new Size(1280, 800);
            MinimumSize = new Size(1120, 720);
            StartPosition = Demo.On ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
            if (Demo.On) Location = new Point(0, 0);
            BackColor = Theme.WindowBg; ForeColor = Theme.Text; Font = Theme.F13;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            nav.Add(new NavItem { Key = "dashboard", Text = Lang.T("Dashboard"), Icon = Ico.Dashboard });
            foreach (var m in Modules.All) nav.Add(new NavItem { Key = m.Id, Text = m.NavTitle, Icon = m.Icon, Enabled = m.Available, Tag = m.Available ? null : Lang.T("soon") });
            nav.Add(new NavItem { Key = "backup", Text = Lang.T("Backup"), Icon = Ico.Database });
            nav.Add(new NavItem { Key = "settings", Text = Lang.T("Settings"), Icon = Ico.Gear });
            nav.Add(new NavItem { Key = "log", Text = Lang.T("Log"), Icon = Ico.Log });

            host = new ContentHost(this);
            Controls.Add(host);
            chipPc = new Chip("PC", ChipKind.Neutral);
            chipPs5 = new Chip("PS5 \u2026", ChipKind.Neutral);
            dryToggle = new Toggle(Lang.T("Dry-run"), false);
            dryToggle.CheckedChanged += (s, e) => SetDryRun(dryToggle.Checked);
            dryHelp = new HelpBadge("Dry-run", "Preview mode: analyzes and shows every planned change, without writing or deleting any file on the PC or PS5.") { BackColor = Theme.Content };
            updateBtn = new DarkButton("", BtnKind.Primary, Ico.Download, true) { Visible = false, BackColor = Theme.Content };
            updateBtn.Click += (s, e) => { if (pendingUpdate != null) ShowUpdateDialog(pendingUpdate); };
            host.Controls.Add(updateBtn); host.Controls.Add(chipPc); host.Controls.Add(chipPs5); host.Controls.Add(dryToggle); host.Controls.Add(dryHelp);
            wakeBanner = new Banner { Visible = false };
            wakeCancel = new DarkButton(Lang.T("Cancel"), BtnKind.Normal, null, true) { Visible = false };
            wakeCancel.Click += (s, e) =>
            {
                if (wakeRunning) { wakeCancelRequested = true; wakeCancel.Enabled = false; }
                else HideWake();
            };
            host.Controls.Add(wakeBanner); host.Controls.Add(wakeCancel);

            AddPage(new DashboardPage(this));
            foreach (var m in Modules.All) if (m.Available) AddPage(m.CreatePage(this));
            AddPage(new BackupPage(this));
            AddPage(new SettingsPage(this));
            AddPage(new LogPage(this));

            pollTimer = new Timer { Interval = Math.Max(10, Settings.Ui.StatusPollSeconds) * 1000 };
            pollTimer.Tick += (s, e) => RefreshStatus(false);
            Shown += (s, e) =>
            {
                if (Demo.On) { Demo.Apply(this); }
                if (Demo.UpdatePreview) ShowDemoUpdate();
                if (!Demo.On)
                {
                    RefreshStatus(true);
                    if (Settings.Ui.StatusPollSeconds > 0) pollTimer.Start();
                    var ut = new Timer { Interval = 4000 };
                    ut.Tick += (s2, e2) => { ut.Stop(); ut.Dispose(); CheckForUpdates(false); };
                    ut.Start();
                }
            };
            SetupTray();
            if (ShowSignal != null)
            {
                var th = new System.Threading.Thread(() =>
                {
                    try
                    {
                        while (ShowSignal != null)
                        {
                            if (ShowSignal.WaitOne(500)) Ui(() => { try { ShowFromTray(); } catch { } });
                        }
                    }
                    catch (ObjectDisposedException) { }
                    catch (System.Threading.AbandonedMutexException) { }
                }) { IsBackground = true, Name = "RetroSync-ShowSignal" };
                th.Start();
            }
            // "-" minimizes normally to the taskbar; "X" hides to the notification area when enabled.
            FormClosing += (s, e) =>
            {
                if (!exiting && e.CloseReason == CloseReason.UserClosing && Settings.Ui.MinimizeToTray && trayAvailable && !Demo.On)
                {
                    e.Cancel = true; HideToTray(); return;
                }
                if (Busy && !exiting && e.CloseReason == CloseReason.UserClosing &&
                    DarkDialog.Ask(this, "Operation in progress", "An operation is in progress. Closing now may leave it half-done.\n\nClose anyway?", "Close", "Continue", Ico.Warning, Theme.Warn) != DialogResult.OK)
                    e.Cancel = true;
            };
            UpdateChips();
            Navigate(startPage == "wake" || (startPage != null && startPage.StartsWith("settings:")) ? "settings" : startPage ?? "dashboard");
            if (startPage == "settings:debug") Shown += (s, e) => BeginInvoke(new Action(() => ((SettingsPage)pages["settings"]).ExpandDebug()));
            if (startPage != null && startPage.StartsWith("settings:") && Demo.On) { var card = startPage.Substring(9); Shown += (s, e) => BeginInvoke(new Action(() => ((SettingsPage)pages["settings"]).ScrollToCard(card))); }
            if (startPage == "wakebusy" && Demo.On) Shown += (s, e) => BeginInvoke(new Action(() => { Navigate("dashboard"); ShowWake(BannerKind.Busy, "Wake PS5", "signal sent to " + Settings.FtpHost + " \u00B7 waiting for the FTP server (14 s of " + Settings.Wake.WaitSeconds + " s)\u2026", 8); }));
            if (startPage == "wake") Shown += (s, e) => BeginInvoke(new Action(() => ((SettingsPage)pages["settings"]).ScrollToWake()));
            FileLog.EnsureOpen();
            if (err != null) Log(err);
            Log("RetroSync " + Program.Version + " — settings: " + SettingsStore.SettingsPath);
            Log("Session log: " + (FileLog.Dir));
        }

        void SetupTray()
        {
            if (Demo.On) return;
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
            menu.Items.Add(Lang.T("Open RetroSync", "Apri RetroSync"), null, (s, e) => ShowFromTray());
            menu.Items.Add(Lang.T("Sync saves\u2026", "Sincronizza salvataggi\u2026"), null, (s, e) => { ShowFromTray(); StartRetroArch(SyncScope.Saves); });
            menu.Items.Add(Lang.T("Dolphin saves\u2026", "Salvataggi Dolphin\u2026"), null, (s, e) => { ShowFromTray(); Navigate("dolphin"); var d = CurrentPage as DolphinPage; if (d != null) d.Analyze(); });
            menu.Items.Add(Lang.T("Switch saves\u2026"), null, (s, e) => { ShowFromTray(); Navigate("eden"); var d = CurrentPage as SlotPage; if (d != null) d.Analyze(); });
            menu.Items.Add(Lang.T("Xbox 360 saves\u2026"), null, (s, e) => { ShowFromTray(); Navigate("xbox360"); var d = CurrentPage as SlotPage; if (d != null) d.Analyze(); });
            menu.Items.Add(Lang.T("Recomp backups\u2026"), null, (s, e) => { ShowFromTray(); Navigate("recomp"); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Lang.T("Exit", "Esci"), null, (s, e) => ExitApp());
            foreach (ToolStripItem i in menu.Items) i.ForeColor = Theme.Text;
            try
            {
                tray = new NotifyIcon { Text = "RetroSync " + Program.Version, ContextMenuStrip = menu, Visible = Theme.IsWindows && (Settings.Ui.MinimizeToTray || StartHidden) };
                try { tray.Icon = Icon ?? SystemIcons.Application; } catch { tray.Icon = SystemIcons.Application; }
                tray.DoubleClick += (s, e) => ShowFromTray();
                tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
                trayAvailable = Theme.IsWindows;
            }
            catch { tray = null; trayAvailable = false; }
            FormClosed += (s, e) => { if (tray != null) { try { tray.Visible = false; tray.Dispose(); } catch { } tray = null; } };
            if (StartHidden)
            {
                // started by Windows: no window, only the tray icon
                WindowState = FormWindowState.Minimized; ShowInTaskbar = false;
                Shown += (s, e) => BeginInvoke(new Action(() => { Hide(); }));
            }
        }

        public void ApplyTraySetting() { if (tray != null) tray.Visible = Settings.Ui.MinimizeToTray || !Visible; }

        void HideToTray()
        {
            if (tray == null || !trayAvailable) return;
            tray.Visible = true;
            Hide(); ShowInTaskbar = false;
            if (!trayHintShown)
            {
                trayHintShown = true;
                try { tray.ShowBalloonTip(3000, "RetroSync", Lang.T("RetroSync is still running in the notification area.", "RetroSync resta attivo nell'area di notifica."), ToolTipIcon.Info); } catch { }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        public void ShowFromTray()
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            // bring to front even when another app has the focus (second launch / tray)
            try { bool top = TopMost; TopMost = true; TopMost = top; SetForegroundWindow(Handle); } catch { }
            Activate();
            if (tray != null) tray.Visible = Settings.Ui.MinimizeToTray;
        }

        // Restart (used after a language change): the single-instance lock is released before the new process starts.
        public void RestartApp()
        {
            if (Busy) { DarkDialog.Info(this, "Operation in progress", "Restart RetroSync when the current operation has finished."); return; }
            Program.RestartRequested = true;
            exiting = true;
            Close();
        }

        // ------------------------------------------------------------------ update check (New in 2.6)
        bool updateChecking;

        public void CheckForUpdates(bool manual, Action<string> report = null)
        {
            if (Demo.On || Demo.UpdatePreview || updateChecking) return;
            if (!manual)
            {
                if (!Settings.Ui.CheckForUpdates) return;
                string today = DateTime.Now.ToString("yyyy-MM-dd");
                if (Settings.Ui.LastUpdateCheck == today) return;
                Settings.Ui.LastUpdateCheck = today;
                try { SettingsStore.Save(Settings); } catch { }
            }
            updateChecking = true;
            if (report != null) report(Lang.T("Checking\u2026"));
            System.Threading.Tasks.Task.Factory.StartNew(() => UpdateCheck.Check()).ContinueWith(t =>
            {
                updateChecking = false;
                var r = t.IsFaulted ? new UpdateInfo { Error = Root(t.Exception) } : t.Result;
                if (r.Error != null)
                {
                    Log("Update check: " + r.Error);
                    if (report != null) report(Lang.T("Could not check:") + " " + Lang.T(r.Error));
                    return;
                }
                if (!r.Newer)
                {
                    Log("Update check: RetroSync " + Program.Version + " is up to date (latest release " + r.Tag + ").");
                    if (report != null) report(Lang.F("You have the latest version ({0}).", Program.Version));
                    return;
                }
                Log("Update check: new version " + r.Tag + " available (" + r.Url + ").");
                if (report != null) report(Lang.F("New version available: {0}", r.Tag));
                if (!manual && Settings.Ui.SkippedVersion == r.Tag) return;
                pendingUpdate = r;
                updateBtn.Text = Lang.F("Update {0}", r.Tag);
                updateBtn.Width = updateBtn.PreferredWidth;
                updateBtn.Visible = true;
                host.LayoutChildren();
                if (!Visible && !manual) { try { if (tray != null) tray.ShowBalloonTip(5000, "RetroSync", Lang.F("New version available: {0}", r.Tag), ToolTipIcon.Info); } catch { } return; }
                ShowUpdateDialog(r);
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }

        public bool SimulatedUpdateShown { get { return pendingUpdate != null && updateBtn.Visible && Demo.UpdatePreview; } }

        // Debug option "Simulate available update": on shows the badge for the simulated release, off clears it.
        public void SetSimulatedUpdate(bool on)
        {
            Demo.UpdatePreview = on;
            if (on) { ShowDemoUpdate(); return; }
            pendingUpdate = null;
            updateBtn.Visible = false;
            host.LayoutChildren();
            host.Invalidate();
            Log("Preview: simulated update cleared.");
        }

        // Debug option "Simulate PS5 online": the UI reports the PS5 as online and every PS5 action uses sample data
        // without contacting the PS5 or writing files. Off restores the real status detection immediately.
        public void SetSimulatedPs5(bool on)
        {
            if (Demo.SimulatePs5 == on) return;
            Demo.SimulatePs5 = on;
            if (on)
            {
                Status = new Ps5State
                {
                    Power = Ps5Power.FtpOnline, LatencyMs = 4,
                    Ddp = new DdpStatus { Code = 200, StatusText = "Ok", HostName = "PS5", SystemVersion = "" }
                };
                Log(Lang.T("Simulation") + ": PS5 shown as online (sample data, nothing is read from or written to the PS5 or your files).");
                ApplyStatus();
            }
            else
            {
                Status = new Ps5State { Power = Ps5Power.Unknown };
                Log("Simulation off: real PS5 status detection restored.");
                ApplyStatus();
                RefreshStatus(true);
            }
            foreach (var p in pages.Values) p.SettingsChanged();
            if (CurrentPage != null) CurrentPage.Entered();
        }

        // --demo-update: show the badge for a simulated release right at startup (the dialog opens when the badge is clicked).
        void ShowDemoUpdate()
        {
            var r = UpdateCheck.DemoRelease();
            pendingUpdate = r;
            updateBtn.Text = Lang.F("Update {0}", r.Tag);
            updateBtn.Width = updateBtn.PreferredWidth;
            updateBtn.Visible = true;
            host.LayoutChildren();
            host.Invalidate();
            Log("Preview (--demo-update): simulated release " + r.Tag + "; nothing is downloaded or installed.");
            if (Demo.OpenUpdateDialog) BeginInvoke(new Action(() => ShowUpdateDialog(r)));
        }

        public void ShowUpdateDialog(UpdateInfo r)
        {
            using (var d = new UpdateDialog(r))
            {
                d.ShowDialog(this);
                if (d.SkipRequested)
                {
                    if (!Demo.UpdatePreview && !Demo.On)
                    {
                        Settings.Ui.SkippedVersion = r.Tag;
                        try { SettingsStore.Save(Settings); } catch { }
                    }
                    updateBtn.Visible = false;
                    host.LayoutChildren();
                }
                else if (d.ExitForInstall)
                {
                    exiting = true;
                    Close();
                }
            }
        }

        public UpdateInfo PendingUpdate { get { return pendingUpdate; } }
        public bool CanAutoAnalyze { get { return !Busy && !Demo.On && Status.Power == Ps5Power.FtpOnline; } }

        public bool AnyPlatformConfigured()
        {
            if (Demo.On) return true;
            if (!string.IsNullOrEmpty(Settings.PcRetroArchRoot) && Directory.Exists(Settings.PcRetroArchRoot)) return true;
            if (Settings.Ps2 != null && !string.IsNullOrEmpty(Settings.Ps2.LocalDir) && Directory.Exists(Settings.Ps2.LocalDir)) return true;
            if (Settings.Dolphin != null && !string.IsNullOrEmpty(Settings.Dolphin.PcUserDir) && Directory.Exists(Settings.Dolphin.PcUserDir)) return true;
            if (Settings.Eden != null && !string.IsNullOrEmpty(Settings.Eden.PcSaveRoot) && Directory.Exists(Settings.Eden.PcSaveRoot)) return true;
            if (Settings.Xbox360 != null && !string.IsNullOrEmpty(Settings.Xbox360.PcContentRoot) && Directory.Exists(Settings.Xbox360.PcContentRoot)) return true;
            if (Settings.Recomp != null && Settings.Recomp.Entries != null && Settings.Recomp.Entries.Count > 0) return true;
            return false;
        }

        void ExitApp()
        {
            if (Busy && DarkDialog.Ask(this, "Operation in progress", "An operation is in progress. Exit anyway?", "Exit", "Continue", Ico.Warning, Theme.Warn) != DialogResult.OK) return;
            exiting = true;
            Close();
        }

        void AddPage(Page p) { pages[p.Key] = p; p.Visible = false; host.Controls.Add(p); p.Ready = true; p.PerformLayout(); }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitleBar(Handle); }

        // ------------------------------------------------------------------ backdrop + sidebar
        public void PaintBackdrop(Graphics g, int offX, int offY)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            using (var b = new SolidBrush(Theme.WindowBg)) g.FillRectangle(b, -offX, -offY, w, h);
            float cx = w * 0.15f - offX, cy = -h * 0.10f - offY, rx = 1200, ry = 700;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
                using (var pg = new PathGradientBrush(path))
                {
                    pg.CenterPoint = new PointF(cx, cy);
                    pg.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Theme.WindowBg, Theme.WindowBg, Theme.GlowB, Theme.GlowA },
                        Positions = new[] { 0f, 0.30f, 0.65f, 1f }
                    };
                    g.FillPath(pg, path);
                }
            }
        }

        void LayoutNav()
        {
            int y = 8;
            var bottomKeys = new[] { "settings", "log" };
            foreach (var n in nav.Where(n => !bottomKeys.Contains(n.Key))) { n.Bounds = new Rectangle(8, y, SideW - 16, 38); y += 40; }
            int by = ClientSize.Height - 12 - 76 - 12 - 2 * 40;
            foreach (var k in bottomKeys) { var n = nav.First(x => x.Key == k); n.Bounds = new Rectangle(8, by, SideW - 16, 38); by += 40; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            PaintBackdrop(g, 0, 0);
            LayoutNav();
            foreach (var n in nav)
            {
                var r = n.Bounds;
                bool on = n.Key == current;
                if (on) Theme.FillRound(g, Theme.Alpha(Color.White, 18), r, 6);
                else if (n == hoverNav && n.Enabled) Theme.FillRound(g, Theme.Alpha(Color.White, 10), r, 6);
                if (on) Theme.FillRound(g, Theme.Accent, new RectangleF(r.X, r.Y + 11, 3, r.Height - 22), 1.5f);
                Color fg = !n.Enabled ? Theme.Dim : on ? Color.White : Color.FromArgb(215, 219, 223);
                Icons.Draw(g, n.Icon, new RectangleF(r.X + 12, r.Y + (r.Height - 17) / 2f, 17, 17), fg);
                Theme.Text1(g, Lang.T(n.Text), Theme.F135, fg, new Rectangle(r.X + 41, r.Y, r.Width - 90, r.Height));
                if (n.Tag != null)
                {
                    var tw = Theme.Measure(n.Tag, Theme.F11).Width + 14;
                    var tr = new Rectangle(r.Right - tw - 10, r.Y + 10, tw, 18);
                    Theme.FillRound(g, Theme.Alpha(Color.White, 18), tr, 9);
                    TextRenderer.DrawText(g, n.Tag, Theme.F11, tr, Color.FromArgb(140, 149, 157), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                else if (n.Count > 0)
                {
                    string t = n.Count > 999 ? "999+" : n.Count.ToString();
                    var tw = Math.Max(22, Theme.Measure(t, Theme.S11).Width + 14);
                    var tr = new Rectangle(r.Right - tw - 10, r.Y + 10, tw, 18);
                    Theme.FillRound(g, Theme.Accent, tr, 9);
                    TextRenderer.DrawText(g, t, Theme.S11, tr, Theme.OnAccent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }
            // separator above the bottom group
            var first = nav.First(x => x.Key == "settings").Bounds;
            using (var p = new Pen(Theme.Line)) g.DrawLine(p, 14, first.Y - 8, SideW - 14, first.Y - 8);
            // footer: PS5 status
            var fr = new Rectangle(8, ClientSize.Height - 12 - 76, SideW - 16, 76);
            Theme.FillRound(g, Theme.Alpha(Color.White, 12), fr, 8);
            Color dc; string head, line3;
            StatusText(out head, out dc, out line3);
            Theme.Dot(g, dc, fr.X + 16, fr.Y + 18);
            Theme.Text1(g, head, Theme.F12, Theme.TextSoft, new Rectangle(fr.X + 26, fr.Y + 8, fr.Width - 30, 20));
            Theme.Text1(g, Settings.FtpHost + ":" + Settings.FtpPort, Theme.Mono11, Theme.Muted, new Rectangle(fr.X + 12, fr.Y + 30, fr.Width - 20, 18));
            Theme.Text1(g, line3, Theme.F115, Theme.Muted, new Rectangle(fr.X + 12, fr.Y + 50, fr.Width - 20, 18));
        }

        public void StatusText(out string head, out Color dot, out string detail)
        {
            switch (Status.Power)
            {
                case Ps5Power.FtpOnline:
                    head = "PS5 online"; dot = Theme.Ok;
                    detail = (Status.LatencyMs >= 0 ? "Latency " + Status.LatencyMs + " ms \u00B7 " : "") + "FTP up"; break;
                case Ps5Power.RestMode: head = "PS5 in rest mode"; dot = Theme.Blue; detail = Settings.Wake.IsConfigured() ? "Can wake from here" : "Wake not configured"; break;
                case Ps5Power.AwakeNoFtp: head = "PS5 awake, FTP down"; dot = Theme.Warn; detail = "Start the FTP payload"; break;
                case Ps5Power.Offline: head = "PS5 offline"; dot = Theme.Bad; detail = "No reply"; break;
                default: head = "PS5: controllo\u2026"; dot = Theme.Muted; detail = ""; break;
            }
        }

        NavItem NavAt(Point p) { LayoutNav(); return nav.FirstOrDefault(n => n.Bounds.Contains(p)); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var n = NavAt(e.Location);
            if (n != hoverNav) { hoverNav = n; Cursor = n != null && n.Enabled ? Cursors.Hand : Cursors.Default; Invalidate(new Rectangle(0, 0, SideW, ClientSize.Height)); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverNav = null; Invalidate(new Rectangle(0, 0, SideW, ClientSize.Height)); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            var n = NavAt(e.Location);
            if (n != null && n.Enabled) Navigate(n.Key);
            base.OnMouseClick(e);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (host == null) return;
            host.SetBounds(SideW, 6, ClientSize.Width - SideW, ClientSize.Height - 6);
            Invalidate();
        }

        public void SetNavCount(string key, int n)
        {
            var it = nav.FirstOrDefault(x => x.Key == key);
            if (it != null && it.Count != n) { it.Count = n; Invalidate(new Rectangle(0, 0, SideW, ClientSize.Height)); }
        }

        // ------------------------------------------------------------------ pages
        public Page CurrentPage { get { Page p; return current != null && pages.TryGetValue(current, out p) ? p : null; } }

        public void Navigate(string key)
        {
            if (!pages.ContainsKey(key)) key = "dashboard";
            current = key;
            foreach (var p in pages.Values) p.Visible = p.Key == key;
            host.LayoutChildren();
            host.Invalidate();
            Invalidate(new Rectangle(0, 0, SideW, ClientSize.Height));
            pages[key].Entered();
        }

        public void HeaderChanged() { host.Invalidate(new Rectangle(0, 0, host.Width, 86)); }

        class ContentHost : Panel
        {
            readonly MainWindow w;
            public ContentHost(MainWindow w)
            {
                this.w = w;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Content;
            }

            protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); LayoutChildren(); }

            public void LayoutChildren()
            {
                if (w.chipPc == null || w.chipPs5 == null || w.dryToggle == null || w.wakeBanner == null || w.wakeCancel == null) return;
                int right = Width - 28;
                w.dryHelp.Location = new Point(right - w.dryHelp.Width, 34);
                right = w.dryHelp.Left - 6;
                w.dryToggle.Location = new Point(right - w.dryToggle.Width, 31);
                right = w.dryToggle.Left - 14;
                w.chipPs5.Location = new Point(right - w.chipPs5.Width, 30);
                right = w.chipPs5.Left - 10;
                w.chipPc.Location = new Point(right - w.chipPc.Width, 30);
                if (w.updateBtn.Visible)
                {
                    right = w.chipPc.Left - 10;
                    w.updateBtn.Location = new Point(right - w.updateBtn.Width, 29);
                }
                int bottom = Height - 18;
                if (w.wakeBanner.Visible)
                {
                    w.wakeBanner.SetBounds(28, Height - 18 - 44, Width - 56, 44);
                    w.wakeCancel.Location = new Point(Width - 28 - 12 - w.wakeCancel.Width, w.wakeBanner.Top + 8);
                    w.wakeCancel.BackColor = Theme.Mix(Theme.Content, w.wakeTint, 24 / 255f);
                    bottom = w.wakeBanner.Top - 12;
                }
                var p = w.CurrentPage;
                if (p != null) p.SetBounds(28, 88, Width - 56, Math.Max(100, bottom - 88));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; Theme.Hq(g);
                w.PaintBackdrop(g, Left, Top);
                var r = new RectangleF(0, 0, Width + 20, Height + 20);
                Theme.FillRound(g, Theme.Content, r, 10);
                Theme.DrawRound(g, Theme.Line, r, 10);
                var p = w.CurrentPage;
                if (p == null) return;
                int textRight = (w.updateBtn.Visible ? w.updateBtn.Left : w.chipPc.Left) - 16;
                Theme.Text1(g, Lang.T(p.Title), Theme.S24, Theme.Text, new Rectangle(28, 16, textRight - 28, 36));
                string sub = Lang.T(p.Subtitle);
                if (!string.IsNullOrEmpty(sub))
                    Theme.Text1(g, sub, sub.Contains(":\\") || sub.StartsWith("/") ? Theme.Mono11 : Theme.F125, Theme.Muted, new Rectangle(29, 54, textRight - 29, 20), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        // ------------------------------------------------------------------ state
        public void SetBusy(bool b, bool allowKeepAwake = true)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => SetBusy(b, allowKeepAwake))); return; }
            Busy = b;
            dryToggle.Enabled = !b;
            foreach (var p in pages.Values) p.BusyChanged(b);
            // Rest mode must never start keep-awake (that was sending the helper right before REST).
            if (b) { if (allowKeepAwake) StartKeepAwake(); }
            else StopKeepAwake();
        }

        void StartKeepAwake()
        {
            if (Demo.Sample || awake != null) return;
            if (Settings.Wake == null || !Settings.Wake.KeepAwakeDuringJobs) return;
            // Only once the console answers FTP (during wake itself the loader is not up yet).
            int ms; if (!Ps5Probe.FtpAnswers(Settings.FtpHost, Settings.FtpPort, 800, out ms) && Status.Power != Ps5Power.FtpOnline) return;
            var s = Settings;
            Task.Factory.StartNew(() => AwakeHelper.TryStart(s, Log)).ContinueWith(t =>
            {
                if (!t.IsFaulted && t.Result != null)
                {
                    if (!Busy) { t.Result.Dispose(); return; }
                    awake = t.Result;
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void StopKeepAwake()
        {
            var a = awake; awake = null;
            if (a != null) Task.Factory.StartNew(() => { try { a.Dispose(); } catch { } });
        }

        public void SetDryRun(bool v)
        {
            if (DryRun == v) { dryToggle.SetSilently(v); return; }
            DryRun = v;
            dryToggle.SetSilently(v);
            foreach (var p in pages.Values) p.DryRunChanged();
        }

        public void SettingsSaved()
        {
            Lang.Apply(Settings);
            foreach (var p in pages.Values) p.SettingsChanged();
            pollTimer.Interval = Math.Max(10, Settings.Ui.StatusPollSeconds) * 1000;
            if (Settings.Ui.StatusPollSeconds > 0 && !Demo.On) pollTimer.Start(); else pollTimer.Stop();
            UpdateChips(); Invalidate(); HeaderChanged();
            ApplyTraySetting();
            RefreshStatus(true);
        }

        public void Ui(Action a) { if (IsDisposed) return; if (InvokeRequired) { try { BeginInvoke(a); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } } else a(); }

        public void Log(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + s;
            FileLog.Write(line);
            Ui(() =>
            {
                LogLines.Add(line);
                if (LogLines.Count > 20000) LogLines.RemoveRange(0, 2000);
                if (LogAdded != null) LogAdded(line);
            });
        }

        public static string Root(Exception ex) { while (ex.InnerException != null) ex = ex.InnerException; return ex.Message; }

        public void UpdateChips()
        {
            bool pcOk = AnyPlatformConfigured();
            chipPc.Set(pcOk ? "PC ready" : "PC: configure paths", pcOk ? ChipKind.Ok : ChipKind.Warn);
            switch (Status.Power)
            {
                case Ps5Power.FtpOnline: chipPs5.Set("PS5 online", ChipKind.Ok); break;
                case Ps5Power.RestMode: chipPs5.Set("PS5 in rest mode", ChipKind.Info); break;
                case Ps5Power.AwakeNoFtp: chipPs5.Set("PS5 awake \u00B7 FTP down", ChipKind.Warn); break;
                case Ps5Power.Offline: chipPs5.Set("PS5 offline", ChipKind.Bad); break;
                default: chipPs5.Set("PS5 \u2026", ChipKind.Neutral); break;
            }
            host.LayoutChildren(); host.Invalidate(new Rectangle(0, 0, host.Width, 86));
        }

        // Background check of the PS5 (FTP port, then Remote Play discovery). Skipped while a sync runs.
        public void RefreshStatus(bool force)
        {
            if (Demo.On || polling || (Busy && !force)) return;
            polling = true;
            var s = Settings;
            Task.Factory.StartNew(() => Ps5Probe.Check(s, s.Wake.UseDiscovery)).ContinueWith(t =>
            {
                polling = false;
                if (t.IsFaulted || Demo.SimulatePs5) return;   // a simulated "PS5 online" is showing: ignore the real result
                var old = Status.Power;
                Status = t.Result;
                if (old != Status.Power && old != Ps5Power.Unknown) Log("Stato PS5: " + PowerText(Status.Power));
                ApplyStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        public void ApplyStatus()
        {
            UpdateChips();
            Invalidate(new Rectangle(0, 0, SideW, ClientSize.Height));
            foreach (var p in pages.Values) p.StatusChanged();
        }

        public static string PowerText(Ps5Power p)
        {
            switch (p)
            {
                case Ps5Power.FtpOnline: return "online (FTP up)";
                case Ps5Power.RestMode: return "in rest mode";
                case Ps5Power.AwakeNoFtp: return "awake but the FTP server is not answering";
                case Ps5Power.Offline: return "unreachable";
                default: return "unknown";
            }
        }

        // ------------------------------------------------------------------ orchestration
        public void StartRetroArch(SyncScope scope)
        {
            if (Busy) return;
            Navigate("retroarch");
            RetroArch.Analyze(scope);
        }

        public void OpenPs2(bool fresh)
        {
            Navigate("ps2");
            Ps2.Open(fresh);
        }

        public static string ScopeKind(SyncScope s) { return s == SyncScope.All ? "All" : s == SyncScope.Saves ? "Saves" : "RetroArch"; }

        public const string WakeChecklist =
            "On the PS5 you need:\n" +
            "\u2022 Settings \u203A System \u203A Remote Play \u203A Enable Remote Play\n" +
            "\u2022 Settings \u203A System \u203A Power Saving \u203A Features Available in Rest Mode \u203A Stay Connected to the Internet\n" +
            "\u2022 Settings \u203A System \u203A Power Saving \u203A Features Available in Rest Mode \u203A Enable Turning On PS5 from Network\n" +
            "\u2022 the PS5 must be in rest mode (fully off cannot be woken) and the FTP payload must start again on its own.";

        public void Wake(bool thenSync)
        {
            if (Busy) return;
            if (!Settings.Wake.IsConfigured())
            {
                if (DarkDialog.Ask(this, "Remote power-on not configured",
                    "To wake the PS5 from here you need a one-time Remote Play pairing (the \u201CPair PS5\u201D button) or a wake credential.\n\nOpen Settings \u203A Remote power-on?",
                    "Open Settings", "Cancel", Ico.Power) == DialogResult.OK)
                { Navigate("settings"); ((SettingsPage)pages["settings"]).ScrollToWake(); }
                return;
            }
            if (Demo.Sample) { DarkDialog.Info(this, Demo.NoticeTitle, Demo.NoticeText("Demo mode does not send anything.")); return; }
            string after = thenSync ? (Settings.Wake.AfterWake ?? "all") : "none";
            wakeCancelRequested = false;
            wakeRunning = true;
            SetBusy(true);
            ShowWake(BannerKind.Busy, "Wake PS5", "sending the signal to " + Settings.FtpHost + "\u2026", 0);
            Log("Remote wake of the PS5 (" + Settings.FtpHost + ")" + (after != "none" ? ", then sync" : "") + "\u2026");
            var s = Settings;
            var start = DateTime.Now;
            string lastPhase = null;
            Task.Factory.StartNew(() =>
            {
                bool up = Ps5Probe.WakeAndWait(s, st =>
                {
                    int el = (int)(DateTime.Now - start).TotalSeconds;
                    string phase = st.Split('\u2026')[0];
                    if (phase != lastPhase) { lastPhase = phase; Log("  " + st); }
                    Ui(() => ShowWake(BannerKind.Busy, "Wake PS5", st, Math.Min(99, el * 100 / Math.Max(1, s.Wake.WaitSeconds))));
                }, () => wakeCancelRequested);
                if (!up) return new object[] { false, null };
                RpSessionResult sign = null;
                if (s.Wake.SignInAfterWake && RpSession.CanSignIn(s.Wake) && !wakeCancelRequested)
                {
                    Ui(() => ShowWake(BannerKind.Busy, "Wake & sign in", "opening a Remote Play session so the PS5 signs you in\u2026", 90));
                    Log("Wake & sign in (experimental)\u2026");
                    sign = RpSession.SignIn(s.FtpHost, s.Wake, x => Log("  " + x), () => wakeCancelRequested);
                }
                else if (s.Wake.SignInAfterWake && !RpSession.CanSignIn(s.Wake))
                {
                    Log("Wake & sign in skipped: pair the PS5 once so RetroSync stores the RP-Key.");
                    Log(RpSession.FallbackNotice);
                }
                return new object[] { true, sign };
            }).ContinueWith(t =>
            {
                wakeRunning = false;
                SetBusy(false);
                if (t.IsFaulted)
                {
                    Log("ERROR wake: " + Root(t.Exception));
                    ShowWake(BannerKind.Bad, "Wake failed", Root(t.Exception), -1);
                    return;
                }
                var pair = (object[])t.Result;
                bool up = (bool)pair[0];
                var sign = pair[1] as RpSessionResult;
                if (!up)
                {
                    if (wakeCancelRequested) { HideWake(); Log("Wake cancelled."); return; }
                    Log("The PS5 did not reply within " + s.Wake.WaitSeconds + " s.");
                    ShowWake(BannerKind.Warn, "PS5 is not responding", "no FTP reply within " + s.Wake.WaitSeconds + " s \u2014 see Log", -1);
                    Log(WakeChecklist.Replace("\n", " "));
                    ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Wake PS5", Detail = "no reply within " + s.Wake.WaitSeconds + " s", Status = "error" });
                    RefreshStatus(true);
                    return;
                }
                Log("PS5 ready: FTP is up.");
                if (sign != null && sign.Ok)
                {
                    Log("Signed in on the PS5.");
                    ShowWake(BannerKind.Ok, "PS5 awake and signed in", "FTP up on " + s.FtpHost + ":" + s.FtpPort, -1);
                    ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Wake & sign in", Detail = "PS5 awake and signed in after " + (int)(DateTime.Now - start).TotalSeconds + " s", Status = "ok" });
                }
                else if (sign != null)
                {
                    Log("Wake & sign in did not complete: " + sign.Detail);
                    Log(RpSession.FallbackNotice);
                    ShowWake(BannerKind.Warn, "PS5 awake \u00B7 sign-in skipped", sign.Detail + " \u2014 " + RpSession.FallbackNotice, -1);
                    ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Wake PS5", Detail = "awake; sign-in skipped: " + sign.Detail, Status = "warn" });
                }
                else
                {
                    ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Wake PS5", Detail = "PS5 awake, FTP up after " + (int)(DateTime.Now - start).TotalSeconds + " s", Status = "ok" });
                    ShowWake(BannerKind.Ok, "PS5 awake", "FTP up on " + s.FtpHost + ":" + s.FtpPort, -1);
                }
                AgentClient.LastWakeUtc = DateTime.UtcNow;
                Status = new Ps5State { Power = Ps5Power.FtpOnline }; ApplyStatus();
                var hide = new Timer { Interval = 8000 }; hide.Tick += (o, e) => { hide.Stop(); hide.Dispose(); if (!Busy) HideWake(); }; hide.Start();
                RefreshStatus(true);
                if (after == "saves") StartRetroArch(SyncScope.Saves);
                else if (after == "config") StartRetroArch(SyncScope.Config);
                else if (after == "all") StartRetroArch(SyncScope.All);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        public void Rest()
        {
            if (Busy) return;
            if (Demo.Sample) { DarkDialog.Info(this, Demo.NoticeTitle, Demo.NoticeText("Demo mode does not send anything.")); return; }
            string restEn =
                "RetroSync sends the PS5 (" + Settings.FtpHost + ", console agent on port " + AgentClient.PortOf(Settings) + ", or the ELF loader on port " + PairHelper.LoaderPort + ") a command that puts it into rest mode.\n\n" +
                "Save open games first: the current game is suspended or closed as with PS button \u203A Power \u203A Rest Mode.\n\n" +
                "Warning: rest mode can be unstable on jailbroken consoles \u2014 the jailbreak (and FTP) may not come back after wake, and some firmwares have crashed on the rest transition. Prefer leaving the PS5 awake unless you need rest mode. This is never done automatically after a sync.";
            string restIt =
                "RetroSync invia al PS5 (" + Settings.FtpHost + ", agent sulla porta " + AgentClient.PortOf(Settings) + ", o l'ELF loader sulla porta " + PairHelper.LoaderPort + ") un comando che lo mette a riposo.\n\n" +
                "Salva le partite aperte: il gioco corrente viene sospeso o chiuso come da PS \u203A Spegnimento \u203A Modalit\u00E0 riposo.\n\n" +
                "Attenzione: la modalit\u00E0 riposo pu\u00F2 essere instabile sui PS5 jailbroken \u2014 il jailbreak (e l'FTP) potrebbero non ripartire al risveglio, e su alcuni firmware la transizione ha causato crash. Meglio lasciare il PS5 acceso se non ti serve il riposo. Non viene mai fatto automaticamente dopo una sync.";
            if (Settings.Wake.ShowRestNotice)
            {
                bool dontShow;
                if (DarkDialog.AskWithCheck(this, Lang.T("Put the PS5 into rest mode?", "Mettere il PS5 a riposo?"),
                    Lang.T(restEn, restIt),
                    Lang.T("Rest mode", "Metti a riposo"), Lang.T("Cancel", "Annulla"), Ico.Power, Theme.Warn,
                    Lang.T("Don't show again", "Non mostrare pi\u00F9"), out dontShow) != DialogResult.OK) return;
                if (dontShow)
                {
                    Settings.Wake.ShowRestNotice = false;
                    if (!Demo.On) { try { SettingsStore.Save(Settings); } catch (Exception ex) { Log("ERROR saving settings: " + ex.Message); } }
                    Log("Rest mode notice hidden (turn it back on in Settings \u203A Remote power-on).");
                    var sp = pages.ContainsKey("settings") ? pages["settings"] as SettingsPage : null;
                    if (sp != null) sp.SyncRestNotice();
                }
            }
            SetBusy(true, false);
            ShowWake(BannerKind.Busy, "Rest mode", "sending the command to " + Settings.FtpHost + "\u2026", 0);
            Log("Rest mode for the PS5 (" + Settings.FtpHost + ")\u2026");
            var s = Settings;
            Task.Factory.StartNew(() => RestMode.Enter(s, x => { Log("  " + x); Ui(() => ShowWake(BannerKind.Busy, "Rest mode", x, 50)); })).ContinueWith(t =>
            {
                SetBusy(false);
                if (t.IsFaulted)
                {
                    Log("ERROR rest: " + Root(t.Exception));
                    ShowWake(BannerKind.Bad, "Rest mode failed", Root(t.Exception), -1);
                    ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Rest mode", Detail = Root(t.Exception), Status = "error" });
                    return;
                }
                if (t.Result)
                {
                    ShowWake(BannerKind.Ok, "PS5 in rest mode", "command completed on " + s.FtpHost, -1);
                    ActivityLog.Add(new ActivityEntry { Kind = "Wake", Title = "Rest mode", Detail = "PS5 put into rest mode", Status = "ok" });
                    var hide = new Timer { Interval = 6000 }; hide.Tick += (o, e) => { hide.Stop(); hide.Dispose(); if (!Busy) HideWake(); }; hide.Start();
                }
                else
                {
                    Log("Rest mode not confirmed within " + RestMode.ConfirmSeconds + " s.");
                    ShowWake(BannerKind.Warn, "Rest mode not confirmed", "the command was sent but the PS5 still answers \u2014 check the notifications on the PS5", -1);
                }
                RefreshStatus(true);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ShowWake(BannerKind k, string title, string body, int progress)
        {
            wakeBanner.Set(k, title, body, progress);
            wakeBanner.RightReserve = 104;
            wakeTint = k == BannerKind.Warn ? Theme.Warn : k == BannerKind.Ok ? Theme.Ok : k == BannerKind.Bad ? Theme.Bad : Theme.Accent;
            wakeBanner.Visible = true;
            wakeCancel.Text = k == BannerKind.Busy ? "Cancel" : "Close";
            wakeCancel.Width = 84;
            wakeCancel.Visible = true; wakeCancel.Enabled = true;
            wakeCancel.BringToFront();
            host.LayoutChildren();
        }

        void HideWake() { wakeBanner.Visible = false; wakeCancel.Visible = false; host.LayoutChildren(); host.Invalidate(); }
    }
}
