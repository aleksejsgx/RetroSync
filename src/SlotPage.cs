using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Generic page for slot-based sync (Switch / Eden and Xbox 360). New in 2.6. Logic in SlotSync.cs.
namespace RetroSync
{
    class SlotPage : Page
    {
        readonly PathsPanel paths;
        readonly DarkTextField fPc, fPs5, fPcProf, fPsProf;
        readonly Toggle tRewrite;
        readonly Banner banner;
        readonly DarkButton analyze, apply, openPc;
        readonly ListView lv;
        readonly Func<AppSettings, ISlotProvider> make;
        readonly Func<AppSettings, string> pcFolder;
        readonly string pageKey, logTag, subtitle, intro, closeHint;
        SlotEngine eng;
        SlotPlan plan;
        bool planDry;

        public SlotPage(MainWindow w, string key, string title, string subtitle, string intro, string closeHint,
            Func<AppSettings, ISlotProvider> make, Func<AppSettings, string> pcFolder) : base(w, key, title)
        {
            pageKey = key; logTag = "[" + title + "] "; this.subtitle = subtitle; this.intro = intro; this.closeHint = closeHint;
            this.make = make; this.pcFolder = pcFolder;
            paths = new PathsPanel();
            if (key == "eden")
            {
                fPc = paths.AddFolderRow("Eden save folder on PC", @"e.g. <Eden>\user\nand\user\save\0000000000000000");
                fPs5 = paths.AddTextRow("ProsperoEden save folder on PS5", "/data/prosperoeden/user/nand/user/save/0000000000000000");
                fPcProf = paths.AddTextRow("PC profile (user id)", "empty = the only profile found", 360, "PC profile (user id)", "32-character profile folder ID inside the save root. Leave empty if you only have one profile.");
                fPsProf = paths.AddTextRow("PS5 profile (user id)", "empty = the only profile found", 360, "PS5 profile (user id)", "32-character profile folder ID on the PS5. Leave empty if you only have one profile.");
                paths.AddNote("The save folder must end with nand\\user\\save\\0000000000000000. Device saves are not synced.");
            }
            else
            {
                fPc = paths.AddFolderRow("Xenia content folder on PC", @"e.g. <Xenia>\content (see 'Content root' in xenia.log)");
                fPs5 = paths.AddTextRow("PS5X360 saves folder on PS5", "/data/homebrew/PPSA50011/saves");
                fPcProf = paths.AddTextRow("PC profile (XUID)", "empty = the only profile found", 360, "PC profile (XUID)", "16-character Xbox 360 profile XUID folder on the PC. Leave empty if only one profile exists.");
                fPsProf = paths.AddTextRow("PS5 profile (XUID)", "empty = the only profile found", 360, "PS5 profile (XUID)", "16-character Xbox 360 profile XUID folder on the PS5. Leave empty if only one profile exists.");
                tRewrite = paths.AddToggleRow("Write the destination profile into copied headers", true, "Rewrite header profile", "Updates the profile XUID inside copied Xbox 360 .header files so the destination emulator accepts the save.");
                paths.AddNote("Each save slot is copied together with its header. Profile data (.gpd, achievements) is only backed up.");
            }
            paths.ExpandedChanged += () => { DoLayout(); Invalidate(); };
            paths.SaveClicked += SavePaths;
            Controls.Add(paths);

            analyze = new DarkButton("Analyze", BtnKind.Normal, Ico.Search) { Height = 34 };
            analyze.Click += (s, e) => Analyze();
            apply = new DarkButton("Apply", BtnKind.Primary, Ico.Check) { Height = 34 };
            apply.Click += (s, e) => Apply();
            openPc = new DarkButton("Open PC folder", BtnKind.Normal, Ico.Folder, true);
            openPc.Click += (s, e) => { try { var p = pcFolder(S); if (Directory.Exists(p)) Process.Start("explorer.exe", "\"" + p + "\""); } catch { } };
            banner = new Banner();
            banner.Set(BannerKind.Neutral, title, intro);
            lv = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F125, HideSelection = false };
            lv.Columns.Add(Lang.T("Save"), 330); lv.Columns.Add(Lang.T("Action"), 100); lv.Columns.Add(Lang.T("Reason"), 280); lv.Columns.Add("PC", 150); lv.Columns.Add("PS5", 150);
            lv.ItemChecked += (s, e) => { var it = e.Item.Tag as SlotUnit; if (it != null) { it.Selected = e.Item.Checked && it.Direction != Dir.None && !it.Skip; } UpdateButtons(); };
            DarkList.Style(lv, true, Theme.F125);
            Controls.Add(analyze); Controls.Add(apply); Controls.Add(openPc); Controls.Add(banner); Controls.Add(lv);
            LoadPaths();
            UpdateButtons();
        }

        void LoadPaths()
        {
            string pcVal, psVal;
            if (pageKey == "eden")
            {
                var ed = S.Eden ?? new EdenSettings();
                fPc.Text = ed.PcSaveRoot ?? ""; fPs5.Text = ed.Ps5SaveRoot ?? "";
                fPcProf.Text = ed.PcProfile ?? ""; fPsProf.Text = ed.Ps5Profile ?? "";
                pcVal = ed.PcSaveRoot; psVal = ed.Ps5SaveRoot;
            }
            else
            {
                var xb = S.Xbox360 ?? new X360Settings();
                fPc.Text = xb.PcContentRoot ?? ""; fPs5.Text = xb.Ps5SavesRoot ?? "";
                fPcProf.Text = xb.PcProfile ?? ""; fPsProf.Text = xb.Ps5Profile ?? "";
                if (tRewrite != null) tRewrite.SetSilently(xb.RewriteHeaderProfile);
                pcVal = xb.PcContentRoot; psVal = xb.Ps5SavesRoot;
            }
            bool ok = Demo.On || (!string.IsNullOrEmpty(pcVal) && Directory.Exists(pcVal));
            paths.SetSummary("PC: " + (string.IsNullOrEmpty(pcVal) ? Lang.T("(not set)") : pcVal) + "  ⇄  PS5: " + (string.IsNullOrEmpty(psVal) ? Lang.T("(not set)") : psVal), !ok);
        }

        void SavePaths()
        {
            if (pageKey == "eden")
            {
                if (S.Eden == null) S.Eden = new EdenSettings();
                S.Eden.PcSaveRoot = fPc.Text.Trim().TrimEnd('\\');
                S.Eden.Ps5SaveRoot = fPs5.Text.Trim().Length == 0 ? new EdenSettings().Ps5SaveRoot : "/" + fPs5.Text.Trim().Replace('\\', '/').Trim('/');
                S.Eden.PcProfile = fPcProf.Text.Trim().ToUpperInvariant();
                S.Eden.Ps5Profile = fPsProf.Text.Trim().ToUpperInvariant();
            }
            else
            {
                if (S.Xbox360 == null) S.Xbox360 = new X360Settings();
                S.Xbox360.PcContentRoot = fPc.Text.Trim().TrimEnd('\\');
                S.Xbox360.Ps5SavesRoot = fPs5.Text.Trim().Length == 0 ? new X360Settings().Ps5SavesRoot : "/" + fPs5.Text.Trim().Replace('\\', '/').Trim('/');
                S.Xbox360.PcProfile = fPcProf.Text.Trim().ToUpperInvariant();
                S.Xbox360.Ps5Profile = fPsProf.Text.Trim().ToUpperInvariant();
                if (tRewrite != null) S.Xbox360.RewriteHeaderProfile = tRewrite.Checked;
            }
            if (!Demo.On) { try { SettingsStore.Save(S); W.Log(logTag + "Paths saved."); } catch (Exception ex) { DarkDialog.Info(FindForm(), "Settings", ex.Message, Ico.Warning, Theme.Warn); return; } }
            LoadPaths();
            var p = pcFolder(S);
            bool ok = Demo.On || (!string.IsNullOrEmpty(p) && Directory.Exists(p));
            if (ok) paths.SetExpanded(false);
            W.SettingsSaved();
            if (Visible && ok && W.CanAutoAnalyze) Analyze();
        }

        public override void Entered()
        {
            LoadPaths();
            if (Demo.Sample) { if (plan == null) Analyze(); return; }
            var p = pcFolder(S);
            bool pcOk = !string.IsNullOrEmpty(p) && Directory.Exists(p);
            if (!pcOk)
            {
                paths.SetExpanded(true);
                banner.Set(BannerKind.Warn, Lang.T("Paths required"), Lang.T("Set the PC save folder above and press Save."));
                return;
            }
            if (plan == null && !W.Busy)
            {
                if (W.CanAutoAnalyze || Demo.SimulatePs5) Analyze();
                else banner.Set(BannerKind.Neutral, Lang.T("PS5 not online"), Lang.T("Start FTP on the PS5 or press Analyze when ready."));
            }
        }

        public override string Subtitle { get { return (W.DryRun ? Lang.T("Preview") + " · " : "") + Lang.T(subtitle); } }

        protected override void DoLayout()
        {
            int ph = paths.PreferredHeight;
            paths.SetBounds(0, 0, Width, ph);
            int ty = ph + 10;
            int barBottom = Ui.LayoutToolbar(0, ty, Width, 8, 6, new Control[] { analyze, apply }, new Control[] { openPc });
            int by = barBottom + 10;
            banner.SetBounds(0, by, Width, 54);
            int ly = by + 64;
            lv.SetBounds(0, ly, Width, Math.Max(80, Height - ly));
            int w = lv.ClientSize.Width;
            if (w > 700)
            {
                lv.Columns[1].Width = 100; lv.Columns[2].Width = 280; lv.Columns[3].Width = 160; lv.Columns[4].Width = 160;
                lv.Columns[0].Width = Math.Max(200, w - 100 - 280 - 160 - 160 - 2);
            }
        }

        void UpdateButtons()
        {
            analyze.Enabled = !W.Busy;
            apply.Enabled = !W.Busy && plan != null && !planDry && (plan.ToPs5 + plan.ToPc) > 0;
        }

        public override void BusyChanged(bool busy) { UpdateButtons(); }
        public override void DryRunChanged()
        {
            W.HeaderChanged();
            if (Visible && plan != null && !W.Busy && planDry != W.DryRun) { Analyze(); return; }
            plan = null; lv.Items.Clear(); UpdateButtons();
        }
        public override void SettingsChanged() { plan = null; if (lv != null) lv.Items.Clear(); LoadPaths(); }

        public void Analyze()
        {
            if (W.Busy) return;
            if (Demo.Sample)
            {
                plan = Demo.SlotPlan(pageKey); planDry = W.DryRun; Fill();
                int dact = plan.ToPs5 + plan.ToPc;
                banner.Set(BannerKind.Info, (planDry ? Lang.T("Preview:") + " " : "") + Lang.F("{0} save(s) to sync", dact),
                    Lang.F("{0} to the PS5, {1} to the PC, {2} identical", plan.ToPs5, plan.ToPc, plan.Units.Count(i => i.Identical)) + (planDry ? " \u00B7 " + Lang.T("dry-run: nothing will be written") : ""));
                W.SetNavCount(pageKey, dact); UpdateButtons();
                return;
            }
            if (eng != null) { eng.Dispose(); eng = null; }
            plan = null; lv.Items.Clear();
            bool dry = W.DryRun; planDry = dry;
            W.SetBusy(true);
            banner.Set(BannerKind.Busy, "Analysing\u2026", "reading the saves on the PC and on the PS5", 0);
            var e = new SlotEngine(S, make(S), dry, x => W.Log(logTag + x));
            eng = e;
            Task.Factory.StartNew(() => e.BuildPlan(x => W.Ui(() => banner.Progress = x))).ContinueWith(t =>
            {
                W.SetBusy(false);
                if (t.IsFaulted)
                {
                    string m = MainWindow.Root(t.Exception);
                    W.Log(logTag + "ERROR: " + m);
                    banner.Set(BannerKind.Bad, "Analysis failed", m);
                    UpdateButtons(); return;
                }
                plan = t.Result;
                foreach (var n in plan.Notes) W.Log(logTag + n);
                Fill();
                int act = plan.ToPs5 + plan.ToPc;
                banner.Set(act > 0 ? BannerKind.Info : BannerKind.Ok,
                    act > 0 ? (dry ? Lang.T("Preview:") + " " : "") + Lang.F("{0} save(s) to sync", act) : Lang.T("Everything aligned"),
                    Lang.F("{0} to the PS5, {1} to the PC, {2} identical", plan.ToPs5, plan.ToPc, plan.Units.Count(i => i.Identical)) + (dry ? " \u00B7 " + Lang.T("dry-run: nothing will be written") : ""));
                W.SetNavCount(pageKey, act);
                UpdateButtons();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static string Side(bool exists, DateTime? t, long size)
        {
            return exists ? (t.HasValue ? t.Value.ToLocalTime().ToString("dd/MM/yy HH:mm") : "") + " \u00B7 " + Util.Size(size) : "\u2014";
        }

        void Fill()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var it in plan.Units.OrderBy(i => i.Identical || i.Skip).ThenBy(i => i.Display))
            {
                if ((it.Identical || it.Skip) && S.Ui.HideIdentical) continue;
                var li = new ListViewItem(it.Display) { Tag = it };
                li.SubItems.Add(it.Direction == Dir.ToPs5 ? "PC \u2192 PS5" : it.Direction == Dir.ToPc ? "PS5 \u2192 PC" : it.Identical ? Lang.T("identical") : "\u2014");
                li.SubItems.Add(Lang.T(it.Reason));
                li.SubItems.Add(Side(it.PcExists, it.PcMtime, it.PcSize));
                li.SubItems.Add(Side(it.Ps5Exists, it.Ps5Mtime, it.Ps5Size));
                li.ForeColor = it.Conflict ? Theme.Warn : (it.Identical || it.Skip) ? Theme.Muted : Theme.Text;
                li.BackColor = Theme.Card;
                li.Checked = it.Selected && it.Direction != Dir.None && !it.Skip;
                lv.Items.Add(li);
            }
            lv.EndUpdate();
        }

        void Apply()
        {
            if (plan == null || planDry || W.Busy) return;
            if (Demo.SimulatePs5) { DarkDialog.Info(FindForm(), Demo.NoticeTitle, Demo.NoticeText("Demo mode does not write anything.")); return; }
            if (eng == null) return;
            int a = plan.ToPs5, b = plan.ToPc;
            string bkDir = Path.Combine(S.BackupRoot, make(S).Id);
            if (DarkDialog.Ask(FindForm(), Lang.T("Confirm sync"),
                Lang.F("About to write {0} save(s) to the PS5 and {1} to the PC.", a, b) + "\n\n" + Lang.T("Every overwritten file is first copied to:") + "\n" + bkDir +
                "\n\n" + Lang.T(closeHint) + "\n\n" + Lang.T("Continue?"), "Continue", "Cancel", Ico.Sync) != DialogResult.OK) return;
            var p = plan; var e = eng;
            W.SetBusy(true);
            banner.Set(BannerKind.Busy, "Syncing\u2026", Lang.F("{0} to the PS5, {1} to the PC", a, b), 0);
            Task.Factory.StartNew(() => e.Apply(p, x => W.Ui(() => banner.Progress = x))).ContinueWith(t =>
            {
                W.SetBusy(false);
                e.Dispose(); eng = null; plan = null;
                lv.Items.Clear();
                W.SetNavCount(pageKey, 0);
                var entry = new ActivityEntry { Kind = Title, Title = Title, ToPs5 = a, ToPc = b, Files = a + b };
                if (t.IsFaulted)
                {
                    string m = MainWindow.Root(t.Exception);
                    W.Log(logTag + "ERROR: " + m);
                    banner.Set(BannerKind.Bad, "Completed with errors", m);
                    entry.Status = "error"; entry.Detail = m;
                }
                else
                {
                    banner.Set(BannerKind.Ok, "Done \u2714", Lang.F("{0} save(s) synced. Run Analyze again to re-check.", t.Result));
                    entry.Status = "ok"; entry.Detail = t.Result + " slot";
                }
                ActivityLog.Add(entry);
                UpdateButtons();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}

namespace RetroSync
{
    // Owner-drawn dark header / rows for the native ListViews of the slot pages (the native header stays light otherwise).
    static class DarkList
    {
        const int LVM_GETHEADER = 0x101F, HDM_GETITEMCOUNT = 0x1200, HDM_GETITEMRECT = 0x1207, WM_PAINT = 0x000F;
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, ref RECT r);
        struct RECT { public int Left, Top, Right, Bottom; }

        // The native header keeps a light strip past the last column (and above the scrollbar). Paint it to match the theme.
        class HeaderFill : NativeWindow
        {
            public HeaderFill(IntPtr hwnd) { AssignHandle(hwnd); }
            public void Detach() { if (Handle != IntPtr.Zero) ReleaseHandle(); }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != WM_PAINT) return;
                try
                {
                    int n = SendMessage(Handle, HDM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
                    RECT cr;
                    if (!GetClientRect(Handle, out cr)) return;
                    int left = 0;
                    if (n > 0)
                    {
                        var last = new RECT();
                        SendMessage(Handle, HDM_GETITEMRECT, n - 1, ref last);
                        left = last.Right;
                    }
                    if (left >= cr.Right) return;
                    using (var g = Graphics.FromHwnd(Handle))
                    using (var b = new SolidBrush(Theme.Card2))
                    using (var p = new Pen(Theme.Line))
                    {
                        g.FillRectangle(b, left, cr.Top, cr.Right - left, cr.Bottom - cr.Top);
                        g.DrawLine(p, left, cr.Bottom - 1, cr.Right, cr.Bottom - 1);
                    }
                }
                catch { }
            }
        }

        public static void FillHeader(ListView lv)
        {
            HeaderFill fill = null;
            lv.HandleCreated += (s, e) =>
            {
                if (fill != null) fill.Detach();
                fill = null;
                var hdr = SendMessage(lv.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (hdr != IntPtr.Zero) fill = new HeaderFill(hdr);
            };
            lv.HandleDestroyed += (s, e) => { if (fill != null) { fill.Detach(); fill = null; } };
            if (lv.IsHandleCreated)
            {
                var hdr = SendMessage(lv.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (hdr != IntPtr.Zero) fill = new HeaderFill(hdr);
            }
        }

        public static void Style(ListView lv, bool checks, Font font)
        {
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += (s, e) =>
            {
                using (var b = new SolidBrush(Theme.Card2)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Theme.S12, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            lv.DrawItem += (s, e) => { };
            lv.DrawSubItem += (s, e) =>
            {
                using (var b = new SolidBrush(e.Item.Selected ? Theme.Selection : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
                int x = e.Bounds.X + 6;
                if (checks && e.ColumnIndex == 0)
                {
                    var st = e.Item.Checked ? System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal : System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal;
                    CheckBoxRenderer.DrawCheckBox(e.Graphics, new Point(e.Bounds.X + 4, e.Bounds.Y + (e.Bounds.Height - 13) / 2), st);
                    x = e.Bounds.X + 24;
                }
                if (e.ColumnIndex == 0 && lv.SmallImageList != null && e.Item.ImageIndex >= 0) x = e.Bounds.X + 6;
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, font, new Rectangle(x, e.Bounds.Y, Math.Max(10, e.Bounds.Right - x - 2), e.Bounds.Height), e.Item.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            lv.HandleCreated += (s, e) => Theme.DarkScrollbars(lv);
            FillHeader(lv);
        }
    }
}
