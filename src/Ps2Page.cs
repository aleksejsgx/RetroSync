using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// PS2 page: collapsible Paths panel + embedded Ps2CardForm with uniform auto-check (RetroSync 3.0).
namespace RetroSync
{
    class Ps2Page : Page
    {
        readonly PathsPanel paths;
        readonly DarkTextField fLocal, fCard, fRemote, fMymc, fSkew, fPcEmu, fPsEmu;
        readonly Toggle tInSave;
        readonly Panel formHost;

        Ps2CardForm form;
        bool formDry;
        DarkProgress prog;
        readonly Timer progTimer = new Timer { Interval = 120 };
        ProgressBar origBar;
        Panel cardA, cardB;
        bool lastBusy;

        public Ps2Page(MainWindow w) : base(w, "ps2", "PS2 \u00B7 Memory card")
        {
            paths = new PathsPanel();
            fLocal = paths.AddFolderRow("Memory card folder on PC");
            fCard = paths.AddTextRow("Card name", "my memory card.ps2", 280);
            fRemote = paths.AddTextRow("Memory card folder on PS5", "/data/PCSX2");
            fMymc = paths.AddFileRow("Path to mymc.exe", Lang.T("Programs") + "|*.exe", "", "Path to mymc.exe", "Used to merge individual saves inside .ps2 memory cards. If empty or missing, RetroSync falls back to copying the whole card.");
            fSkew = paths.AddTextRow("Time tolerance (min)", "2", 90, "Time tolerance (min)", "Timestamps within this many minutes are treated as identical to avoid false conflicts between PC and PS5 clocks.");
            tInSave = paths.AddToggleRow("Include the PS2 card in \u201CSync saves\u201D", true, "Include PS2 card", "When enabled, RetroArch 'Sync saves' also checks the PS2 memory card.");
            fPcEmu = paths.AddFolderRow("PCSX2 data folder on PC", @"e.g. Documents\PCSX2 (backup only)");
            fPsEmu = paths.AddTextRow("PS5SX2 data folder on PS5", "e.g. /data/PCSX2 (backup only)");
            paths.ExpandedChanged += () => { DoLayout(); Invalidate(); };
            paths.SaveClicked += SavePaths;
            Controls.Add(paths);

            formHost = new Panel { BackColor = Theme.Content };
            Controls.Add(formHost);

            LoadPaths();
            progTimer.Tick += (s, e) => Poll();
        }

        public override string Subtitle
        {
            get
            {
                var c = S.Ps2;
                string sub = "PCSX2 \u21C4 PS5SX2 \u00B7 \u201C" + c.CardName + "\u201D \u00B7 saves moved with mymc";
                return (formDry ? Lang.T("Preview") + " \u00B7 " : "") + sub;
            }
        }

        void LoadPaths()
        {
            var c = S.Ps2 ?? new Ps2Settings();
            fLocal.Text = c.LocalDir ?? "";
            fCard.Text = c.CardName ?? "";
            fRemote.Text = c.RemoteDir ?? "";
            fMymc.Text = c.MymcPath ?? "";
            fSkew.Text = c.SkewMin.ToString();
            tInSave.SetSilently(c.IncludeInSyncSave);
            fPcEmu.Text = c.PcEmuDir ?? "";
            fPsEmu.Text = c.Ps5EmuDir ?? "";
            bool ok = Demo.On || (!string.IsNullOrEmpty(c.LocalDir) && Directory.Exists(c.LocalDir));
            string pc = string.IsNullOrEmpty(c.LocalDir) ? Lang.T("(not set)") : c.LocalDir;
            string ps = string.IsNullOrEmpty(c.RemoteDir) ? Lang.T("(not set)") : c.RemoteDir;
            paths.SetSummary("PC: " + pc + "  \u21C4  PS5: " + ps, !ok);
        }

        void SavePaths()
        {
            int skew;
            if (!int.TryParse(fSkew.Text.Trim(), out skew) || skew < 0 || skew > 1440)
            {
                DarkDialog.Info(FindForm(), "Settings", Lang.T("Time tolerance must be a number of minutes (0-1440)."), Ico.Warning, Theme.Warn);
                return;
            }
            var c = S.Ps2;
            c.LocalDir = fLocal.Text.Trim().TrimEnd('\\');
            c.CardName = fCard.Text.Trim();
            c.RemoteDir = "/" + fRemote.Text.Trim().Replace('\\', '/').Trim('/');
            c.MymcPath = fMymc.Text.Trim();
            c.SkewMin = skew;
            c.IncludeInSyncSave = tInSave.Checked;
            c.PcEmuDir = fPcEmu.Text.Trim().TrimEnd('\\');
            c.Ps5EmuDir = fPsEmu.Text.Trim().Length == 0 ? "" : "/" + fPsEmu.Text.Trim().Replace('\\', '/').Trim('/');
            if (!Demo.On) { try { SettingsStore.Save(S); W.Log("[PS2] Paths saved."); } catch (Exception ex) { DarkDialog.Info(FindForm(), "Settings", ex.Message, Ico.Warning, Theme.Warn); return; } }
            LoadPaths();
            bool ok = Demo.On || (!string.IsNullOrEmpty(c.LocalDir) && Directory.Exists(c.LocalDir));
            if (ok) paths.SetExpanded(false);
            W.SettingsSaved();
            if (Visible) Open(true);
        }

        public override void Entered()
        {
            LoadPaths();
            bool pcOk = Demo.On || (!string.IsNullOrEmpty(S.Ps2.LocalDir) && Directory.Exists(S.Ps2.LocalDir));
            if (!pcOk) paths.SetExpanded(true);
            if (form == null) Open(false);
        }

        public void Open(bool fresh)
        {
            if (form != null && !fresh && formDry == W.DryRun) return;
            if (form != null && form.IsBusy && !Demo.Sample) return;
            bool pcOk = Demo.On || (!string.IsNullOrEmpty(S.Ps2.LocalDir) && Directory.Exists(S.Ps2.LocalDir));
            bool sim = Demo.SimulatePs5 && !Demo.On;
            bool shouldAuto = !Demo.On && pcOk && (fresh || W.CanAutoAnalyze) && !sim;
            Create(shouldAuto);
            if (sim)
            {
                if (!pcOk) form.ShowNotice(Lang.T("Paths required"), Lang.T("Set the PS2 memory card folder on the PC above and press Save."), Theme.Warn);
                else Demo.FillPs2(form);
            }
            else if (!Demo.On)
            {
                if (!pcOk) form.ShowNotice(Lang.T("Paths required"), Lang.T("Set the PS2 memory card folder on the PC above and press Save."), Theme.Warn);
                else if (!shouldAuto) form.ShowNotice(Lang.T("PS5 not online"), Lang.T("Start FTP on the PS5 or press Recheck when ready."), Theme.Muted);
                else form.StartAnalysis();
            }
        }

        void Create(bool autoAnalyze)
        {
            if (form != null) { formHost.Controls.Remove(form); form.Dispose(); form = null; }
            formDry = W.DryRun;
            origBar = null; cardA = cardB = null; lastBusy = false;
            form = new Ps2CardForm(S, formDry) { TopLevel = false, FormBorderStyle = FormBorderStyle.None, Dock = DockStyle.Fill, ShowInTaskbar = false, AutoAnalyzeOnShow = autoAnalyze };
            form.LogHook = OnLog;
            form.HideSettingsButton();
            foreach (Control c in form.Controls.Cast<Control>().ToList())
            {
                if (c is Label && c.Top < 70) { c.Visible = false; continue; }
                c.Top -= 66;
            }
            foreach (Control c in form.Controls)
            {
                var lv = c as ListView;
                if (lv != null) StyleList(lv);
                var tb = c as TextBox;
                if (tb != null) { tb.HandleCreated += (s, e) => Theme.DarkScrollbars(tb); }
                var pb = c as ProgressBar;
                if (pb != null) { origBar = pb; pb.Visible = false; }
            }
            var cards = form.Controls.OfType<Panel>().Where(p => p.Height == 105).OrderBy(p => p.Left).ToList();
            cardA = cards.Count == 2 ? cards[0] : null; cardB = cards.Count == 2 ? cards[1] : null;
            if (origBar != null)
            {
                prog = new DarkProgress();
                prog.Bounds = origBar.Bounds; prog.Anchor = origBar.Anchor; prog.BackColor = Theme.Content;
                form.Controls.Add(prog); prog.BringToFront();
            }
            form.Resize += (s, e) => FitCards();
            foreach (var l in AllLabels(form)) l.UseMnemonic = false;
            foreach (var b in form.Controls.OfType<Button>())
            {
                var btn = b; var orig = b.BackColor;
                EventHandler upd = (o, e) =>
                {
                    btn.BackColor = btn.Enabled ? orig : Theme.Mix(orig, Theme.Content, 0.65f);
                    btn.FlatAppearance.BorderColor = btn.Enabled ? (orig == Theme.Accent ? Theme.Accent : Theme.BtnBorder) : Theme.Mix(Theme.BtnBorder, Theme.Content, 0.5f);
                };
                btn.EnabledChanged += upd; upd(null, EventArgs.Empty);
            }
            formHost.Controls.Add(form);
            if (Demo.On) Demo.FillPs2(form);
            form.Show();
            FitCards();
            progTimer.Start();
            W.HeaderChanged();
        }

        void FitCards()
        {
            if (form == null || cardA == null || cardB == null) return;
            int w = form.ClientSize.Width - 40, gap = 20;
            int cw = (w - gap) / 2;
            cardA.Anchor = AnchorStyles.Top | AnchorStyles.Left; cardB.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            cardA.SetBounds(20, cardA.Top, cw, cardA.Height);
            cardB.SetBounds(20 + cw + gap, cardB.Top, cw, cardB.Height);
            foreach (Control c in cardA.Controls) if (c.Width > 100) c.Width = cw - 25;
            foreach (Control c in cardB.Controls) if (c.Width > 100) c.Width = cw - 25;
        }

        static System.Collections.Generic.IEnumerable<Label> AllLabels(Control c)
        {
            foreach (Control x in c.Controls)
            {
                if (x is Label) yield return (Label)x;
                foreach (var y in AllLabels(x)) yield return y;
            }
        }

        static void FitColumns(ListView lv, int[] baseW)
        {
            int total = baseW.Sum(), avail = lv.ClientSize.Width - 2;
            if (avail <= 0 || lv.Columns.Count != baseW.Length) return;
            int used = 0;
            for (int i = 0; i < baseW.Length; i++)
            {
                int w = i == baseW.Length - 1 ? avail - used : baseW[i] * avail / total;
                lv.Columns[i].Width = Math.Max(30, w); used += w;
            }
        }

        static void StyleList(ListView lv)
        {
            var baseW = lv.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
            lv.Resize += (s, e) => FitColumns(lv, baseW);
            lv.HandleCreated += (s, e) => FitColumns(lv, baseW);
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
                bool sel = e.Item.Selected;
                using (var b = new SolidBrush(sel ? Theme.Selection : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Theme.F125, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), e.Item.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            lv.HandleCreated += (s, e) => Theme.DarkScrollbars(lv);
            DarkList.FillHeader(lv);
        }

        void Poll()
        {
            if (form == null) return;
            if (origBar != null && prog != null) prog.Value = form.ProgressValue;
            bool b = form.IsBusy;
            if (b != lastBusy && !Demo.On)
            {
                lastBusy = b;
                W.SetBusy(b);
            }
        }

        void OnLog(string s)
        {
            W.Log("[PS2] " + s);
            string t = s ?? "";
            if (t.StartsWith("Sync completed"))
                ActivityLog.Add(new ActivityEntry { Kind = "PS2", Title = "PS2 memory card", Detail = "saves synced with mymc", Status = "ok" });
            else if (t.StartsWith("Done"))
                ActivityLog.Add(new ActivityEntry { Kind = "PS2", Title = "PS2 memory card", Detail = "whole card copied", Status = "ok" });
        }

        public override void DryRunChanged()
        {
            if (form != null && (!form.IsBusy || Demo.On) && formDry != W.DryRun)
            {
                if (Visible) Open(true);
                else { formHost.Controls.Remove(form); form.Dispose(); form = null; }
            }
            W.HeaderChanged();
        }

        public override void SettingsChanged()
        {
            LoadPaths();
            if (form != null && !form.IsBusy) { formHost.Controls.Remove(form); form.Dispose(); form = null; }
        }

        protected override void DoLayout()
        {
            int ph = paths.PreferredHeight;
            paths.SetBounds(0, 0, Width, ph);
            int y = ph + 8;
            formHost.SetBounds(0, y, Width, Math.Max(120, Height - y));
            FitCards();
        }
    }
}
