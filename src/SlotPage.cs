using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Generic page for slot-based sync (Switch / Eden and Xbox 360). New in 2.6. Logic in SlotSync.cs.
namespace RetroSync
{
    class SlotPage : Page
    {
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
            analyze = new DarkButton("Analyze", BtnKind.Normal, Ico.Search) { Height = 34 };
            analyze.Click += (s, e) => Analyze();
            apply = new DarkButton("Apply", BtnKind.Primary, Ico.Check) { Height = 34 };
            apply.Click += (s, e) => Apply();
            openPc = new DarkButton("Open PC folder", BtnKind.Normal, Ico.Folder, true);
            openPc.Click += (s, e) => { try { var p = pcFolder(S); if (Directory.Exists(p)) Process.Start("explorer.exe", "\"" + p + "\""); } catch { } };
            banner = new Banner();
            banner.Set(BannerKind.Neutral, title, intro);
            lv = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F125, HideSelection = false };
            lv.Columns.Add(Lang.T("Save"), 380); lv.Columns.Add(Lang.T("Action"), 110); lv.Columns.Add(Lang.T("Reason"), 330); lv.Columns.Add("PC", 150); lv.Columns.Add("PS5", 150);
            lv.ItemChecked += (s, e) => { var it = e.Item.Tag as SlotUnit; if (it != null) { it.Selected = e.Item.Checked && it.Direction != Dir.None && !it.Skip; } UpdateButtons(); };
            lv.HandleCreated += (s, e) => Theme.DarkScrollbars(lv);
            Controls.Add(analyze); Controls.Add(apply); Controls.Add(openPc); Controls.Add(banner); Controls.Add(lv);
            UpdateButtons();
        }

        public override string Subtitle { get { return (W.DryRun ? Lang.T("PREVIEW (dry-run): analysis only") + " \u00B7 " : "") + Lang.T(subtitle); } }

        protected override void DoLayout()
        {
            analyze.Location = new Point(0, 0);
            apply.Location = new Point(analyze.Right + 8, 0);
            openPc.Location = new Point(Width - openPc.Width, 4);
            banner.SetBounds(0, 44, Width, 58);
            lv.SetBounds(0, 112, Width, Height - 112);
            int w = lv.ClientSize.Width;
            if (w > 700) lv.Columns[0].Width = w - 110 - 330 - 150 - 150 - 4;
        }

        void UpdateButtons()
        {
            analyze.Enabled = !W.Busy;
            apply.Enabled = !W.Busy && plan != null && !planDry && (plan.ToPs5 + plan.ToPc) > 0;
        }

        public override void BusyChanged(bool busy) { UpdateButtons(); }
        public override void DryRunChanged() { plan = null; lv.Items.Clear(); UpdateButtons(); W.HeaderChanged(); }
        public override void SettingsChanged() { plan = null; if (lv != null) lv.Items.Clear(); }

        public void Analyze()
        {
            if (W.Busy) return;
            if (Demo.On) { banner.Set(BannerKind.Info, "Demo", "Demo mode does not read anything."); return; }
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
            if (plan == null || planDry || W.Busy || eng == null) return;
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
