using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RetroSync
{
    // Small painting helpers shared by the overview cards.
    static class CardPaint
    {
        public static void Header(Graphics g, Control card, Ico ico, Color tint, string title, string sub, string pill, Theme.BadgeKind pillKind)
        {
            Icons.Tile(g, ico, new Rectangle(16, 14, 34, 34), tint);
            int right = card.Width - 16;
            if (!string.IsNullOrEmpty(pill))
            {
                int pw = Theme.Badge(g, pill, pillKind, 0, 0, true);
                Theme.Badge(g, pill, pillKind, right - pw, 26);
                right -= pw + 8;
            }
            Theme.Text1(g, title, Theme.S135, Theme.Text, new Rectangle(60, 13, right - 60, 20));
            if (!string.IsNullOrEmpty(sub)) Theme.Text1(g, sub, Theme.F115, Theme.Muted, new Rectangle(60, 32, right - 60, 17));
        }

        // "C:\Games\RetroArch" -> "C:\Games\…\RetroArch" when it does not fit
        public static string FitPath(string p, Font f, int w)
        {
            if (string.IsNullOrEmpty(p) || Theme.Measure(p, f).Width <= w) return p;
            char sep = p.Contains("\\") ? '\\' : '/';
            var parts = p.Split(sep).ToList();
            for (int keep = parts.Count - 2; keep >= 1; keep--)
            {
                for (int head = Math.Min(2, keep); head >= 1; head--)
                {
                    int tail = Math.Min(parts.Count - head, keep - head + 1);
                    string t = string.Join(sep.ToString(), parts.Take(head)) + sep + "\u2026" + sep + string.Join(sep.ToString(), parts.Skip(parts.Count - tail));
                    if (Theme.Measure(t, f).Width <= w) return t;
                }
            }
            return "\u2026" + sep + parts.Last();
        }

        public static void Kv(Graphics g, int x, int y, int keyW, int w, string k, string v, bool mono = false, Color? vc = null)
        {
            Theme.Text1(g, k, Theme.F125, Theme.Muted, new Rectangle(x, y, keyW, 20));
            if (mono) v = FitPath(v, Theme.Mono11, w - keyW - 4);
            Theme.Text1(g, v ?? "\u2014", mono ? Theme.Mono11 : Theme.F125, vc ?? Theme.TextSoft, new Rectangle(x + keyW, y, w - keyW, 20),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        public static Theme.BadgeKind StatusKind(string st)
        {
            switch (st) { case "ok": return Theme.BadgeKind.Ok; case "dry": return Theme.BadgeKind.Conflict; case "error": return Theme.BadgeKind.Bad; default: return Theme.BadgeKind.Neutral; }
        }

        public static string StatusText(string st)
        {
            switch (st) { case "ok": return Lang.T("Done"); case "dry": return Lang.T("Dry-run"); case "error": return Lang.T("Error"); case "cancel": return Lang.T("Cancelled", "Annullato"); default: return Lang.T("Info"); }
        }

        public static string Free(string path)
        {
            try
            {
                var root = string.IsNullOrEmpty(path) ? null : Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root)) return null;
                var d = new DriveInfo(root);
                if (!d.IsReady) return null;
                return Lang.F("{0} of {1}", Util.Size(d.AvailableFreeSpace), Util.Size(d.TotalSize));
            }
            catch { return null; }
        }
    }

    class DashboardPage : Page
    {
        readonly CardPanel pcCard, psCard, lastCard, platformsCard, recent, issues;
        readonly DarkButton pRa, pPs2, pDol, pEden, pX360, pRecomp;
        readonly DarkButton allBtn, backupBtn, wake, wakeSync, rest, openLog;
        string pcFree;

        public DashboardPage(MainWindow w) : base(w, "dashboard", "Dashboard")
        {
            pcCard = new CardPanel { PaintExtra = PaintPc };
            psCard = new CardPanel { PaintExtra = PaintPs5 };
            lastCard = new CardPanel { PaintExtra = PaintLast };
            platformsCard = new CardPanel(Lang.T("Platforms")) { Hint = Lang.T("Pick a platform to check saves or configure its paths") };
            recent = new CardPanel(Lang.T("Recent activity")) { PaintExtra = PaintRecent };
            issues = new CardPanel { PaintExtra = PaintIssues };
            foreach (var c in new[] { pcCard, psCard, lastCard, platformsCard, recent, issues }) Controls.Add(c);

            pRa = PlatformTile("RetroArch", Ico.Gamepad, Theme.Accent, "retroarch");
            pPs2 = PlatformTile("PS2", Ico.Card, Theme.Violet, "ps2");
            pDol = PlatformTile("Dolphin", Ico.Dolphin, Theme.Blue, "dolphin");
            pEden = PlatformTile("Switch \u00B7 Eden", Ico.Console, Theme.Ok, "eden");
            pX360 = PlatformTile("Xbox 360", Ico.Gamepad, Theme.Warn, "xbox360");
            pRecomp = PlatformTile("Recomp", Ico.Archive, Theme.AccentHi, "recomp");

            allBtn = new DarkButton(Lang.T("Sync all\u2026", "Sincronizza tutto\u2026"), BtnKind.Primary, Ico.Sync) { BackColor = Theme.Card };
            allBtn.Click += (s, e) => W.StartRetroArch(SyncScope.All);
            backupBtn = new DarkButton(Lang.T("Backup"), BtnKind.Normal, Ico.Database) { BackColor = Theme.Card };
            backupBtn.Click += (s, e) => W.Navigate("backup");
            rest = new DarkButton(Lang.T("Rest mode"), BtnKind.Normal, Ico.Power) { BackColor = Theme.Card };
            rest.Click += (s, e) => W.Rest();
            wake = new DarkButton(Lang.T("Wake PS5"), BtnKind.Normal, Ico.Power) { BackColor = Theme.Card };
            wake.Click += (s, e) => W.Wake(false);
            wakeSync = new DarkButton(Lang.T("Wake and sync"), BtnKind.Normal, Ico.Power) { BackColor = Theme.Card };
            wakeSync.Click += (s, e) => W.Wake(true);
            foreach (var b in new[] { allBtn, backupBtn, rest, wake, wakeSync }) platformsCard.Controls.Add(b);

            openLog = new DarkButton(Lang.T("Open Log"), BtnKind.Normal, null, true) { BackColor = Theme.Card };
            openLog.Click += (s, e) => W.Navigate("log");
            recent.Controls.Add(openLog);

            ActivityLog.Changed += () => W.Ui(() => { lastCard.Invalidate(); recent.Invalidate(); UpdateTiles(); });
        }

        DarkButton PlatformTile(string title, Ico ico, Color tint, string navKey)
        {
            var b = new DarkButton(title, BtnKind.Normal, ico) { SubText = "", TileTint = tint, Height = 48, BackColor = Theme.Card };
            b.Click += (s, e) => W.Navigate(navKey);
            platformsCard.Controls.Add(b);
            return b;
        }

        public override string Subtitle { get { return Lang.T("Overview of PC, PS5 and platforms"); } }

        string FirstFreeDrivePath()
        {
            var candidates = new[] {
                S.BackupRoot,
                S.PcRetroArchRoot,
                S.Ps2 != null ? S.Ps2.LocalDir : null,
                S.Dolphin != null ? S.Dolphin.PcUserDir : null,
                S.Eden != null ? S.Eden.PcSaveRoot : null,
                S.Xbox360 != null ? S.Xbox360.PcContentRoot : null,
                SettingsStore.ExeDir
            };
            foreach (var c in candidates)
            {
                if (!string.IsNullOrEmpty(c))
                {
                    var free = CardPaint.Free(c);
                    if (free != null) return free;
                }
            }
            return null;
        }

        public override void Entered()
        {
            pcFree = Demo.On ? Lang.F("{0} of {1}", "412.00 GB", "2.00 TB") : FirstFreeDrivePath();
            UpdateTiles();
            Invalidate(true);
        }

        public override void StatusChanged() { UpdateTiles(); psCard.Invalidate(); issues.Invalidate(); }
        public override void BusyChanged(bool busy) { foreach (var b in new[] { allBtn, backupBtn, rest, wake, wakeSync }) b.Enabled = !busy; }
        public override void SettingsChanged() { Entered(); }

        int ConfiguredCount()
        {
            if (Demo.On) return 6;
            int n = 0;
            if (!string.IsNullOrEmpty(S.PcRetroArchRoot) && Directory.Exists(S.PcRetroArchRoot)) n++;
            if (S.Ps2 != null && !string.IsNullOrEmpty(S.Ps2.LocalDir) && Directory.Exists(S.Ps2.LocalDir)) n++;
            if (S.Dolphin != null && !string.IsNullOrEmpty(S.Dolphin.PcUserDir) && Directory.Exists(S.Dolphin.PcUserDir)) n++;
            if (S.Eden != null && !string.IsNullOrEmpty(S.Eden.PcSaveRoot) && Directory.Exists(S.Eden.PcSaveRoot)) n++;
            if (S.Xbox360 != null && !string.IsNullOrEmpty(S.Xbox360.PcContentRoot) && Directory.Exists(S.Xbox360.PcContentRoot)) n++;
            if (S.Recomp != null && S.Recomp.Entries != null && S.Recomp.Entries.Count > 0) n++;
            return n;
        }

        void UpdateTiles()
        {
            var ra = W.RetroArch;
            bool raOk = Demo.On || (!string.IsNullOrEmpty(S.PcRetroArchRoot) && Directory.Exists(S.PcRetroArchRoot));
            pRa.SubText = ra.HasPlan && ra.Selected > 0
                ? Lang.F("{0} change(s) pending", ra.Selected)
                : (raOk ? Lang.T("Configured") : Lang.T("Not configured"));

            bool ps2Ok = Demo.On || (S.Ps2 != null && !string.IsNullOrEmpty(S.Ps2.LocalDir) && Directory.Exists(S.Ps2.LocalDir));
            pPs2.SubText = ps2Ok ? "\u201C" + S.Ps2.CardName + "\u201D" : Lang.T("Not configured");

            bool dolOk = Demo.On || (S.Dolphin != null && !string.IsNullOrEmpty(S.Dolphin.PcUserDir) && Directory.Exists(S.Dolphin.PcUserDir));
            pDol.SubText = dolOk ? Lang.T("Configured") : Lang.T("Not configured");

            bool edenOk = Demo.On || (S.Eden != null && !string.IsNullOrEmpty(S.Eden.PcSaveRoot) && Directory.Exists(S.Eden.PcSaveRoot));
            pEden.SubText = edenOk ? Lang.T("Configured") : Lang.T("Not configured");

            bool xOk = Demo.On || (S.Xbox360 != null && !string.IsNullOrEmpty(S.Xbox360.PcContentRoot) && Directory.Exists(S.Xbox360.PcContentRoot));
            pX360.SubText = xOk ? Lang.T("Configured") : Lang.T("Not configured");

            int rCount = Demo.On ? 2 : (S.Recomp != null && S.Recomp.Entries != null ? S.Recomp.Entries.Count : 0);
            pRecomp.SubText = rCount > 0 ? Lang.F("{0} game(s)", rCount) : Lang.T("No games yet");

            foreach (var b in new[] { pRa, pPs2, pDol, pEden, pX360, pRecomp }) b.Invalidate();
            if (Ready && Width > 0) DoLayout();
        }

        protected override void DoLayout()
        {
            int w = Width, gap = 14;
            int cw = (w - 2 * gap) / 3;
            pcCard.SetBounds(0, 0, cw, 122);
            psCard.SetBounds(cw + gap, 0, cw, 122);
            lastCard.SetBounds(2 * (cw + gap), 0, w - 2 * (cw + gap), 122);

            int py = 136;
            int tw = (w - 32 - 2 * 10) / 3;
            var tiles = new[] { pRa, pPs2, pDol, pEden, pX360, pRecomp };
            for (int i = 0; i < 6; i++)
            {
                int col = i % 3, row = i / 3;
                tiles[i].SetBounds(16 + col * (tw + 10), 42 + row * 56, tw, 48);
            }
            int actionsY = 42 + 2 * 56 + 6;
            int actionsBottom = Ui.LayoutToolbar(16, actionsY, w - 32, 8, 8, new Control[] { allBtn, backupBtn }, new Control[] { rest, wake, wakeSync });
            int pHeight = actionsBottom + 14;
            platformsCard.SetBounds(0, py, w, pHeight);

            int top = py + pHeight + gap;
            int h = Math.Max(140, Height - top);
            int rw = (int)(w * 0.58);
            recent.SetBounds(0, top, rw, h);
            issues.SetBounds(rw + gap, top, w - rw - gap, h);
            openLog.Width = openLog.PreferredWidth;
            openLog.Location = new Point(recent.Width - 16 - openLog.Width, 10);
        }

        // ------------------------------------------------------------------ cards
        void PaintPc(Graphics g)
        {
            bool ok = W.AnyPlatformConfigured();
            CardPaint.Header(g, pcCard, Ico.Monitor, Theme.Accent, "PC", W.MachineName, ok ? Lang.T("Ready") : Lang.T("Configure"), ok ? Theme.BadgeKind.Ok : Theme.BadgeKind.Conflict);
            int y = 58, cw = pcCard.Width - 32;
            CardPaint.Kv(g, 16, y, 92, cw, Lang.T("Platforms"), Lang.F("{0} / 6 configured", ConfiguredCount())); y += 19;
            CardPaint.Kv(g, 16, y, 92, cw, Lang.T("Backup"), string.IsNullOrEmpty(S.BackupRoot) ? "\u2014" : S.BackupRoot, true); y += 19;
            CardPaint.Kv(g, 16, y, 92, cw, Lang.T("Free space"), pcFree ?? "\u2014");
        }

        void PaintPs5(Graphics g)
        {
            var st = W.Status;
            string pill; Theme.BadgeKind k;
            switch (st.Power)
            {
                case Ps5Power.FtpOnline: pill = Lang.T("Online"); k = Theme.BadgeKind.Ok; break;
                case Ps5Power.RestMode: pill = Lang.T("In rest"); k = Theme.BadgeKind.Down; break;
                case Ps5Power.AwakeNoFtp: pill = Lang.T("FTP down"); k = Theme.BadgeKind.Conflict; break;
                case Ps5Power.Offline: pill = Lang.T("Offline"); k = Theme.BadgeKind.Bad; break;
                default: pill = "\u2026"; k = Theme.BadgeKind.Neutral; break;
            }
            CardPaint.Header(g, psCard, Ico.Console, Theme.Blue, "PS5 (jailbreak)", "FTP " + S.FtpHost + ":" + S.FtpPort, pill, k);
            int y = 58, cw = psCard.Width - 32;
            string ftpDetail = st.Power == Ps5Power.FtpOnline ? Lang.F("Online ({0} ms)", st.LatencyMs) : Lang.T(MainWindow.PowerText(st.Power));
            CardPaint.Kv(g, 16, y, 92, cw, "FTP", ftpDetail); y += 19;
            string fw = st.Ddp != null && st.Ddp.Firmware.Length > 0 ? st.Ddp.Firmware + (st.Ddp.HostName.Length > 0 ? " \u00B7 " + st.Ddp.HostName : "") : "\u2014";
            CardPaint.Kv(g, 16, y, 92, cw, "Firmware", fw); y += 19;
            bool wk = S.Wake.IsConfigured();
            CardPaint.Kv(g, 16, y, 92, cw, Lang.T("Wake"), wk ? Lang.T("configured") + (S.Wake.Nickname.Length > 0 ? " \u00B7 " + S.Wake.Nickname : "") : Lang.T("not configured"), false, wk ? (Color?)null : Theme.Muted);
        }

        static bool IsSync(ActivityEntry a)
        {
            return (a.Kind == "Saves" || a.Kind == "RetroArch" || a.Kind == "All" || a.Kind == "PS2" ||
                    a.Kind == "Dolphin" || a.Kind == "Switch \u00B7 Eden" || a.Kind == "Xbox 360" || a.Kind == "Recomp")
                && (a.Status == "ok" || a.Status == "error") && a.Title != "Preview" && a.Title != "Analysis";
        }

        void PaintLast(Graphics g)
        {
            var a = ActivityLog.Last(IsSync);
            if (a == null)
            {
                CardPaint.Header(g, lastCard, Ico.Clock, Theme.Muted, Lang.T("Last sync"), Lang.T("never"), null, Theme.BadgeKind.Neutral);
                Theme.Text1(g, Lang.T("No sync recorded yet."), Theme.F125, Theme.Muted, new Rectangle(16, 58, lastCard.Width - 32, 20));
                return;
            }
            CardPaint.Header(g, lastCard, Ico.Clock, Theme.Ok, Lang.T("Last sync"), ActivityLog.Ago(a.Time), a.Status == "ok" ? "OK" : Lang.T("Errors"), a.Status == "ok" ? Theme.BadgeKind.Ok : Theme.BadgeKind.Bad);
            int y = 58, cw = lastCard.Width - 32;
            string typeText = a.Kind == "PS2" ? Lang.T("PS2 memory card")
                : a.Kind == "Dolphin" ? "Dolphin \u21C4 Porpoise"
                : (a.Kind == "Saves" || a.Kind == "RetroArch" || a.Kind == "All") ? "RetroArch \u00B7 " + a.Kind
                : a.Kind;
            CardPaint.Kv(g, 16, y, 92, cw, Lang.T("Type"), typeText); y += 19;
            CardPaint.Kv(g, 16, y, 92, cw, Lang.T("Transferred"), a.Files > 0 ? a.Files + (a.Files == 1 ? " file" : " files") + (a.Bytes > 0 ? " \u00B7 " + Util.Size(a.Bytes) : "") : a.Detail); y += 19;
            Theme.Text1(g, Lang.T("Direction"), Theme.F125, Theme.Muted, new Rectangle(16, y, 92, 20));
            int x = 108;
            x += Theme.Badge(g, "PC \u2192 PS5 " + a.ToPs5, Theme.BadgeKind.Up, x, y + 10) + 6;
            Theme.Badge(g, "PS5 \u2192 PC " + a.ToPc, Theme.BadgeKind.Down, x, y + 10);
        }

        void PaintRecent(Graphics g)
        {
            var items = ActivityLog.Recent(Math.Max(1, (recent.Height - 56) / 30));
            int y = 50, w = recent.Width;
            if (items.Count == 0) { Theme.Text1(g, Lang.T("No activity yet."), Theme.F125, Theme.Muted, new Rectangle(16, y + 4, w - 32, 22)); return; }
            using (var p = new Pen(Theme.Line))
                foreach (var a in items)
                {
                    g.DrawLine(p, 16, y, w - 16, y);
                    var r = new Rectangle(16, y, w - 32, 30);
                    Theme.Text1(g, ActivityLog.When(a.Time), Theme.F125, Theme.Muted, new Rectangle(r.X, r.Y, 50, 30));
                    Theme.Text1(g, a.Kind, Theme.F125, Theme.TextSoft, new Rectangle(r.X + 52, r.Y, 92, 30));
                    int bw = Theme.Badge(g, CardPaint.StatusText(a.Status), CardPaint.StatusKind(a.Status), 0, 0, true);
                    Theme.Badge(g, CardPaint.StatusText(a.Status), CardPaint.StatusKind(a.Status), r.Right - bw, r.Y + 15);
                    string text = a.Title.Length > 0 && a.Detail.Length > 0 ? a.Title + " \u00B7 " + a.Detail : a.Title + a.Detail;
                    Theme.Text1(g, text, Theme.F125, Theme.Text, new Rectangle(r.X + 148, r.Y, r.Width - 148 - bw - 10, 30));
                    y += 30;
                }
        }

        // Shorten text with a trailing ellipsis when it does not fit (Mono does not always draw EndEllipsis).
        public static string Elide(string text, Font f, int w)
        {
            if (string.IsNullOrEmpty(text) || w <= 0 || Theme.Measure(text, f).Width <= w) return text;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Theme.Measure(text.Substring(0, mid).TrimEnd() + "\u2026", f).Width <= w) lo = mid; else hi = mid - 1;
            }
            return text.Substring(0, lo).TrimEnd() + "\u2026";
        }

        void PaintIssues(Graphics g)
        {
            Icons.Draw(g, Ico.Warning, new RectangleF(16, 15, 17, 17), Theme.Warn, 1.7f);
            Theme.Text1(g, Lang.T("Needs attention"), Theme.S135, Theme.Text, new Rectangle(42, 13, issues.Width - 60, 22));
            var rows = new List<KeyValuePair<Theme.BadgeKind, string>>();
            var st = W.Status;
            if (W.PendingUpdate != null)
                rows.Add(new KeyValuePair<Theme.BadgeKind, string>(Theme.BadgeKind.Up, Lang.F("Update available: {0}", W.PendingUpdate.Tag)));
            if (st.Power == Ps5Power.Offline) rows.Add(new KeyValuePair<Theme.BadgeKind, string>(Theme.BadgeKind.Bad, Lang.F("PS5 unreachable at {0}:{1}", S.FtpHost, S.FtpPort)));
            else if (st.Power == Ps5Power.AwakeNoFtp) rows.Add(new KeyValuePair<Theme.BadgeKind, string>(Theme.BadgeKind.Conflict, Lang.T("PS5 awake but FTP is not answering: start the FTP payload")));
            else if (st.Power == Ps5Power.RestMode) rows.Add(new KeyValuePair<Theme.BadgeKind, string>(Theme.BadgeKind.Down, S.Wake.IsConfigured() ? Lang.T("PS5 in rest mode: use Wake PS5") : Lang.T("PS5 in rest mode: set up remote power-on")));
            foreach (var it in W.RetroArch.LastIssues)
            {
                var k = RetroArchPage.KindOf(it);
                rows.Add(new KeyValuePair<Theme.BadgeKind, string>(k, (it.Display ?? "").Split('/').Last() + " \u00B7 " + Lang.T(it.Reason)));
            }
            if (!S.Wake.IsConfigured() && st.Power != Ps5Power.RestMode)
                rows.Add(new KeyValuePair<Theme.BadgeKind, string>(Theme.BadgeKind.Info, Lang.T("Remote power-on not configured (Settings)")));
            if (!Demo.On && ConfiguredCount() == 0)
                rows.Add(new KeyValuePair<Theme.BadgeKind, string>(Theme.BadgeKind.Conflict, Lang.T("No platform configured yet: open a platform and expand Paths")));
            int y = 46, max = Math.Max(1, (issues.Height - 52) / 28);
            if (rows.Count == 0)
            {
                Theme.Text1(g, Lang.T("Everything looks good."), Theme.F125, Theme.Muted, new Rectangle(16, y, issues.Width - 32, 22));
                return;
            }
            foreach (var r in rows.Take(max))
            {
                string tag = r.Key == Theme.BadgeKind.Conflict ? Lang.T("Warning") : r.Key == Theme.BadgeKind.Down ? "PS5" : r.Key == Theme.BadgeKind.Up ? Lang.T("Update") : r.Key == Theme.BadgeKind.Merge ? "Merge" : r.Key == Theme.BadgeKind.Bad ? "Offline" : "Info";
                int bw = Theme.Badge(g, tag, r.Key, 16, y + 11);
                int tx = 16 + bw + 8, tw = issues.Width - tx - 16;
                Theme.Text1(g, Elide(r.Value, Theme.F125, tw), Theme.F125, Theme.TextSoft, new Rectangle(tx, y, tw, 22));
                y += 28;
            }
        }
    }
}
