using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

// "Recomp" mode, new in 2.6 (beta): user-defined entries for PS5 recompiled ports and other homebrew
// that keep their saves in a folder. Each entry lists its save slots (labels are stored by RetroSync,
// game folders are never renamed), makes dated zip backups per slot or per game, and can optionally
// sync the slots with a PC folder (off by default: backup only).
namespace RetroSync
{
    static class RecompBackup
    {
        public static string Root(AppSettings s, RecompEntry r) { return Path.Combine(s.BackupRoot, "Recomp", SafeName(r.Name.Length > 0 ? r.Name : r.Id)); }

        public static string SafeName(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            n = n.Trim().TrimEnd('.');
            return n.Length > 60 ? n.Substring(0, 60) : n;
        }

        static string ParentOf(string psPath) { int i = psPath.TrimEnd('/').LastIndexOf('/'); return i <= 0 ? "/" : psPath.Substring(0, i); }

        public static string ResolvePs5Extra(RecompEntry r, string p)
        {
            p = p.Trim().Replace('\\', '/');
            if (p.StartsWith("/")) return p.TrimEnd('/');
            string root = "/" + (r.Ps5Path ?? "").Replace('\\', '/').Trim('/');
            return ParentOf(root).TrimEnd('/') + "/" + p.Trim('/');
        }

        public static string ResolvePcExtra(RecompEntry r, string p)
        {
            if (string.IsNullOrEmpty(r.PcPath)) return null;
            p = p.Trim();
            if (Path.IsPathRooted(p) && !p.StartsWith("/")) return p;
            var parent = Path.GetDirectoryName(r.PcPath.TrimEnd('\\', '/'));
            return parent == null ? null : Path.Combine(parent, p.Trim('/', '\\').Replace('/', Path.DirectorySeparatorChar));
        }

        // Writes one zip. units = the slots to include (null = every slot of the plan); extras = also the extra paths.
        public static string Run(AppSettings s, RecompEntry r, FtpClient ftp, IList<SlotUnit> units, bool wholeGame, Func<SlotUnit, string> label, Action<string> log)
        {
            string dir = Root(s, r);
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string tag = wholeGame ? "game" : units.Count == 1 ? "slot " + SafeName(label(units[0])) : "slots " + units.Count;
            string zipPath = Path.Combine(dir, stamp + " " + tag + ".zip");
            string psRoot = "/" + (r.Ps5Path ?? "").Replace('\\', '/').Trim('/');
            int files = 0; long bytes = 0;
            var manifest = new StringBuilder();
            manifest.AppendLine("RetroSync " + Program.Version + " recomp backup");
            manifest.AppendLine("Entry: " + r.Name);
            manifest.AppendLine("PS5 save folder: " + psRoot);
            if (!string.IsNullOrEmpty(r.PcPath)) manifest.AppendLine("PC save folder: " + r.PcPath);
            manifest.AppendLine("Created: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            manifest.AppendLine();
            using (var fs = new FileStream(zipPath + ".part", FileMode.Create))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Action<string, byte[], DateTime?> put = (name, data, t) =>
                {
                    var en = zip.CreateEntry(name.Replace('\\', '/'), CompressionLevel.Optimal);
                    if (t.HasValue) { try { en.LastWriteTime = new DateTimeOffset(t.Value.ToLocalTime()); } catch { } }
                    using (var st = en.Open()) st.Write(data, 0, data.Length);
                    files++; bytes += data.Length;
                };
                foreach (var u in units)
                {
                    manifest.AppendLine("Slot: " + label(u) + "  [" + u.Slot + "]");
                    foreach (var f in u.Files)
                    {
                        if (f.Ps5Exists && f.Part.Ps5Dir != null)
                        {
                            string rel = f.Ps5Path.StartsWith(psRoot + "/") ? f.Ps5Path.Substring(psRoot.Length + 1) : f.Rel;
                            try { put("PS5/" + rel, f.Ps5Data ?? ftp.Download(f.Ps5Path), f.Ps5Mtime); }
                            catch (Exception e) { log("  ! PS5 " + rel + ": " + e.Message); }
                        }
                        if (f.PcExists && f.Part.PcDir != null && !string.IsNullOrEmpty(r.PcPath))
                        {
                            string rel = f.PcPath.Substring(r.PcPath.TrimEnd('\\', '/').Length).TrimStart('\\', '/').Replace('\\', '/');
                            try { put("PC/" + rel, File.ReadAllBytes(f.PcPath), File.GetLastWriteTimeUtc(f.PcPath)); }
                            catch (Exception e) { log("  ! PC " + rel + ": " + e.Message); }
                        }
                    }
                }
                if (wholeGame)
                {
                    foreach (var p in r.ExtraBackupPaths ?? new List<string>())
                    {
                        if (string.IsNullOrWhiteSpace(p)) continue;
                        string abs = ResolvePs5Extra(r, p);
                        string name = p.Trim().Replace('\\', '/').Trim('/');
                        manifest.AppendLine("Extra: " + abs);
                        var w = ftp.Walk(abs);
                        if (w != null)
                        {
                            foreach (var kv in w)
                                try { put("PS5-extra/" + name + "/" + kv.Key, ftp.Download(abs + "/" + kv.Key), kv.Value.ModifiedUtc); }
                                catch (Exception e) { log("  ! PS5 " + abs + "/" + kv.Key + ": " + e.Message); }
                        }
                        else
                        {
                            try
                            {
                                int sl = abs.LastIndexOf('/');
                                var l = ftp.ListDir(abs.Substring(0, Math.Max(1, sl)));
                                var e = l == null ? null : l.FirstOrDefault(x => !x.IsDir && x.Name == abs.Substring(sl + 1));
                                if (e != null) put("PS5-extra/" + name, ftp.Download(abs), e.ModifiedUtc);
                                else log("  " + Lang.T("not found on the PS5") + ": " + abs);
                            }
                            catch (Exception e) { log("  ! PS5 " + abs + ": " + e.Message); }
                        }
                        string pc = ResolvePcExtra(r, p);
                        if (pc != null)
                        {
                            if (File.Exists(pc)) put("PC-extra/" + name, File.ReadAllBytes(pc), File.GetLastWriteTimeUtc(pc));
                            else if (Directory.Exists(pc))
                                foreach (var f in Directory.GetFiles(pc, "*", SearchOption.AllDirectories))
                                    put("PC-extra/" + name + "/" + f.Substring(pc.TrimEnd('\\').Length + 1).Replace('\\', '/'), File.ReadAllBytes(f), File.GetLastWriteTimeUtc(f));
                        }
                    }
                }
                var mb = Encoding.UTF8.GetBytes(manifest.ToString());
                var me = zip.CreateEntry("retrosync-backup.txt");
                using (var st = me.Open()) st.Write(mb, 0, mb.Length);
            }
            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(zipPath + ".part", zipPath);
            log(Lang.F("Backup written: {0} ({1} file(s), {2})", zipPath, files, Util.Size(bytes)));
            Prune(s, r, wholeGame ? "game" : null, log);
            return zipPath;
        }

        static readonly Regex Stamp = new Regex(@"^\d{8}-\d{6} ");

        static void Prune(AppSettings s, RecompEntry r, string kind, Action<string> log)
        {
            int keep = Math.Max(1, s.Ui.EmulatorBackupKeep);
            var dir = Root(s, r);
            if (!Directory.Exists(dir)) return;
            var groups = new DirectoryInfo(dir).GetFiles("*.zip").Where(f => Stamp.IsMatch(f.Name))
                .GroupBy(f => f.Name.Substring(16));   // same tag = same slot / game
            foreach (var g in groups)
                foreach (var old in g.OrderByDescending(f => f.Name).Skip(keep))
                    try { old.Delete(); log(Lang.T("Old backup removed") + ": " + old.Name); } catch { }
        }

        public static List<FileInfo> List(AppSettings s, RecompEntry r)
        {
            var dir = Root(s, r);
            if (!Directory.Exists(dir)) return new List<FileInfo>();
            return new DirectoryInfo(dir).GetFiles("*.zip").OrderByDescending(f => f.Name).ToList();
        }
    }

    static class RecompIcons
    {
        public static string Dir { get { return Path.Combine(SettingsStore.DataDir, "recomp-icons"); } }

        // Copies the picked image into the data folder as a 128 px PNG and returns the file name.
        public static string Import(string source, string id)
        {
            Directory.CreateDirectory(Dir);
            string name = id + ".png";
            using (var src = Image.FromFile(source))
            using (var bmp = new Bitmap(128, 128))
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);
                float sc = Math.Min(128f / src.Width, 128f / src.Height);
                int w = (int)(src.Width * sc), h = (int)(src.Height * sc);
                g.DrawImage(src, (128 - w) / 2, (128 - h) / 2, w, h);
                bmp.Save(Path.Combine(Dir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
            return name;
        }

        public static Image Load(RecompEntry r)
        {
            try
            {
                if (string.IsNullOrEmpty(r.IconFile)) return null;
                var p = Path.Combine(Dir, r.IconFile);
                if (!File.Exists(p)) return null;
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read)) using (var im = Image.FromStream(fs)) return new Bitmap(im);
            }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------------ small dark forms
    class DarkForm : Form
    {
        protected DarkForm(string title, int w, int h)
        {
            Text = Lang.T(title);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.F13;
            ClientSize = new Size(w, h);
            HandleCreated += (s, e) => Theme.DarkTitleBar(Handle);
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        }

        protected DarkTextField Field(string label, string value, ref int y, string placeholder = null, int labelW = 240, string helpBody = null)
        {
            Ui.Label(this, label, Theme.F13, Theme.TextSoft, 20, y + 7, labelW - 10, 20);
            var f = new DarkTextField(value ?? "", placeholder) { BackColor = Theme.Card };
            int helpW = !string.IsNullOrEmpty(helpBody) ? 26 : 0;
            f.SetBounds(20 + labelW, y, ClientSize.Width - 40 - labelW - helpW, 32);
            Controls.Add(f);
            if (helpW > 0)
            {
                var hb = new HelpBadge(label, helpBody) { BackColor = Theme.Card };
                hb.Location = new Point(f.Right + 8, y + 7);
                Controls.Add(hb);
            }
            y += 40;
            return f;
        }

        protected void Buttons(Func<bool> onOk, string okText = "Save")
        {
            var bar = new Panel { Location = new Point(0, ClientSize.Height - 60), Size = new Size(ClientSize.Width, 60), BackColor = Theme.Content };
            Controls.Add(bar);
            var cancel = new DarkButton("Cancel") { BackColor = Theme.Content };
            cancel.Width = Math.Max(96, cancel.PreferredWidth);
            cancel.Location = new Point(ClientSize.Width - 20 - cancel.Width, 14);
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            var ok = new DarkButton(okText, BtnKind.Primary) { BackColor = Theme.Content };
            ok.Width = Math.Max(96, ok.PreferredWidth);
            ok.Location = new Point(cancel.Left - 10 - ok.Width, 14);
            ok.Click += (s, e) => { if (onOk()) { DialogResult = DialogResult.OK; Close(); } };
            bar.Controls.Add(cancel); bar.Controls.Add(ok);
        }
    }

    class InputDialog : DarkForm
    {
        readonly DarkTextField f;
        public string Value { get { return f.Text; } }
        InputDialog(string title, string label, string value) : base(title, 520, 160)
        {
            int y = 30;
            f = Field(label, value, ref y, null, 120);
            Buttons(() => true, "OK");
        }

        public static string Ask(IWin32Window owner, string title, string label, string value)
        {
            using (var d = new InputDialog(title, label, value)) return d.ShowDialog(owner) == DialogResult.OK ? d.Value : null;
        }
    }

    class RecompEditDialog : DarkForm
    {
        readonly RecompEntry R;
        readonly DarkTextField name, ps5, pc, inc, exc, extra, depth;
        readonly Segmented mode;
        readonly Toggle sync;
        readonly PictureBox pic;
        string pickedIcon;

        public RecompEditDialog(RecompEntry r, bool isNew) : base(isNew ? "Add recomp entry" : "Edit recomp entry", 840, 650)
        {
            R = r;
            int y = 24;
            name = Field("Name tag", r.Name, ref y, "e.g. My recomp game");
            Ui.Label(this, "Icon / image", Theme.F13, Theme.TextSoft, 20, y + 20, 230, 20);
            pic = new PictureBox { Location = new Point(260, y), Size = new Size(64, 64), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Field, Image = RecompIcons.Load(r) };
            Controls.Add(pic);
            var pick = new DarkButton("Choose image\u2026", BtnKind.Normal, Ico.Folder, true) { BackColor = Theme.Card };
            pick.Location = new Point(336, y + 18);
            pick.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = Lang.T("Images") + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico" })
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        try { using (var fs = new FileStream(d.FileName, FileMode.Open, FileAccess.Read)) using (var im = Image.FromStream(fs)) pic.Image = new Bitmap(im); pickedIcon = d.FileName; }
                        catch (Exception ex) { DarkDialog.Info(this, "Could not open", ex.Message, Ico.Warning, Theme.Warn); }
                    }
            };
            Controls.Add(pick);
            var clear = new DarkButton("Remove image", BtnKind.Ghost, null, true) { BackColor = Theme.Card };
            clear.Location = new Point(pick.Right + 8, y + 18);
            clear.Click += (s, e) => { pic.Image = null; pickedIcon = ""; };
            Controls.Add(clear);
            y += 76;
            ps5 = Field("PS5 save folder", r.Ps5Path, ref y, "/mnt/usb0/homebrew/PPSAxxxxx/saves");
            var usb = new DarkButton("Use /mnt/usb0 (external drive)", BtnKind.Normal, null, true) { BackColor = Theme.Card };
            usb.Location = new Point(260, y - 4);
            usb.Click += (s, e) => ps5.Text = SwapRoot(ps5.Text, true);
            var dat = new DarkButton("Use /data (internal)", BtnKind.Normal, null, true) { BackColor = Theme.Card };
            dat.Location = new Point(usb.Right + 8, y - 4);
            dat.Click += (s, e) => ps5.Text = SwapRoot(ps5.Text, false);
            Controls.Add(usb); Controls.Add(dat);
            y += 34;
            pc = Field("PC save folder (optional)", r.PcPath, ref y, Lang.T("only needed for sync or to back up a PC copy"));
            pc.AddBrowse(() => { using (var d = new FolderBrowserDialog { SelectedPath = pc.Text }) if (d.ShowDialog(this) == DialogResult.OK) pc.Text = d.SelectedPath; });
            inc = Field("Include (globs)", string.Join("; ", r.Includes ?? new List<string>()), ref y, Lang.T("empty = everything, e.g. *.dat; *.sav"), 240, "Optional semicolon-separated glob patterns of files to include (leave empty to include all save files).");
            exc = Field("Exclude (globs)", string.Join("; ", r.Excludes ?? new List<string>()), ref y, "*.tmp; cache/**", 240, "Semicolon-separated glob patterns to skip during backup and sync (e.g. cache/**; *.tmp).");
            extra = Field("Extra backup paths", string.Join("; ", r.ExtraBackupPaths ?? new List<string>()), ref y, Lang.T("next to the save folder, e.g. UserData; menu.ini"), 240, "Extra files or folders relative to the game root (e.g. UserData, menu.ini) to include in whole-game zip backups.");
            Ui.Label(this, "Slots", Theme.F13, Theme.TextSoft, 20, y + 7, 230, 20);
            mode = new Segmented { BackColor = Theme.Card };
            mode.Add("Automatic", Ico.Search); mode.Add("Xbox 360 layout", Ico.Gamepad); mode.Add("Folders / files", Ico.Folder);
            mode.SelectedIndex = r.SlotMode == "xbox360" ? 1 : r.SlotMode == "folders" ? 2 : 0;
            mode.ItemClicked += i => mode.SelectedIndex = i;
            mode.Location = new Point(260, y);
            Controls.Add(mode);
            var modeHelp = new HelpBadge("Slots", "Automatic detects Xbox 360 layout (headers + save files) or falls back to Folders / files.") { BackColor = Theme.Card };
            modeHelp.Location = new Point(mode.Right + 8, y + 9);
            Controls.Add(modeHelp);
            y += 44;
            depth = Field("Slot depth (folders mode)", r.SlotDepth.ToString(), ref y, "1", 240, "Folder nesting depth used to group slots when in Folders / files mode (1 = immediate subfolders/files).");
            sync = new Toggle("Sync with the PC folder (beta) \u2014 off = backup only", r.SyncEnabled) { BackColor = Theme.Card };
            sync.Location = new Point(260, y + 4);
            Controls.Add(sync);
            var syncHelp = new HelpBadge("Sync (beta)", "When off, Recomp only creates dated zip backups on the PC. Turn on to enable two-way sync with the PC save folder.") { BackColor = Theme.Card };
            syncHelp.Location = new Point(sync.Right + 6, y + 7);
            Controls.Add(syncHelp);
            y += 36;
            Ui.Label(this, "Game folders are never renamed: slot labels are stored by RetroSync.", Theme.F12, Theme.Muted, 260, y, 540, 20);
            Buttons(Commit);
        }

        static string SwapRoot(string p, bool usb)
        {
            p = (p ?? "").Trim().Replace('\\', '/');
            var m = Regex.Match(p, @"^/(mnt/(usb\d|ext\d)|data)(/.*)?$");
            string rest = m.Success ? (m.Groups[3].Value ?? "") : (p.StartsWith("/") ? p : "/" + p);
            return (usb ? "/mnt/usb0" : "/data") + rest;
        }

        static List<string> Split(string s)
        {
            return (s ?? "").Split(new[] { ';', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        bool Commit()
        {
            if (name.Text.Trim().Length == 0) { DarkDialog.Info(this, "Missing name", "Give the entry a name tag.", Ico.Warning, Theme.Warn); return false; }
            var p = ps5.Text.Trim().Replace('\\', '/');
            if (!p.StartsWith("/")) { DarkDialog.Info(this, "PS5 folder", "The PS5 save folder must be an absolute path, e.g. /mnt/usb0/homebrew/PPSAxxxxx/saves or /data/homebrew/PPSAxxxxx/saves.", Ico.Warning, Theme.Warn); return false; }
            int d;
            if (!int.TryParse(depth.Text.Trim(), out d) || d < 1 || d > 6) { DarkDialog.Info(this, "Slot depth", "Slot depth must be between 1 and 6.", Ico.Warning, Theme.Warn); return false; }
            if (sync.Checked && pc.Text.Trim().Length == 0) { DarkDialog.Info(this, "PC folder", "Sync needs the PC save folder.", Ico.Warning, Theme.Warn); return false; }
            R.Name = name.Text.Trim();
            R.Ps5Path = "/" + p.Trim('/');
            R.PcPath = pc.Text.Trim().TrimEnd('\\');
            R.Includes = Split(inc.Text); R.Excludes = Split(exc.Text); R.ExtraBackupPaths = Split(extra.Text);
            R.SlotMode = mode.SelectedIndex == 1 ? "xbox360" : mode.SelectedIndex == 2 ? "folders" : "auto";
            R.SlotDepth = d;
            R.SyncEnabled = sync.Checked;
            if (pickedIcon != null)
            {
                if (pickedIcon.Length == 0) R.IconFile = "";
                else { try { R.IconFile = RecompIcons.Import(pickedIcon, R.Id); } catch (Exception ex) { DarkDialog.Info(this, "Image", ex.Message, Ico.Warning, Theme.Warn); } }
            }
            return true;
        }
    }

    // ------------------------------------------------------------------ page
    class RecompPage : Page
    {
        readonly ListView entries, slots;
        readonly ImageList icons;
        readonly DarkButton add, edit, remove, refresh, rename, bkSlot, bkGame, analyze, apply, openBk;
        readonly Banner banner;
        SlotEngine eng;
        SlotPlan plan;
        RecompProvider prov;
        bool planIsSync, planDry;

        public RecompPage(MainWindow w) : base(w, "recomp", "Recomp")
        {
            icons = new ImageList { ImageSize = new Size(32, 32), ColorDepth = ColorDepth.Depth32Bit };
            entries = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.None, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F13, HideSelection = false, MultiSelect = false, SmallImageList = icons };
            entries.Columns.Add("", 240);
            entries.SelectedIndexChanged += (s, e) => { plan = null; slots.Items.Clear(); UpdateButtons(); var r = Current; if (r != null) { if (Demo.Sample || W.CanAutoAnalyze) ListSlots(); else banner.Set(BannerKind.Neutral, r.Name, Lang.T("PS5 not online — start FTP or press Refresh slots when ready.")); } };
            entries.DoubleClick += (s, e) => Edit();
            entries.HandleCreated += (s, e) => Theme.DarkScrollbars(entries);
            // Dark owner-draw: on Linux/Mono the default selected row is painted white and hides the name.
            entries.OwnerDraw = true;
            entries.DrawColumnHeader += (s, e) => e.DrawDefault = true;
            entries.DrawItem += (s, e) => { };
            entries.DrawSubItem += (s, e) =>
            {
                using (var b = new SolidBrush(e.Item.Selected ? Theme.Selection : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
                int x = e.Bounds.X + 4;
                if (entries.SmallImageList != null && e.Item.ImageIndex >= 0 && e.Item.ImageIndex < entries.SmallImageList.Images.Count)
                {
                    int ih = entries.SmallImageList.ImageSize.Height;
                    entries.SmallImageList.Draw(e.Graphics, x, e.Bounds.Y + Math.Max(0, (e.Bounds.Height - ih) / 2), e.Item.ImageIndex);
                    x += entries.SmallImageList.ImageSize.Width + 6;
                }
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, entries.Font, new Rectangle(x, e.Bounds.Y, Math.Max(10, e.Bounds.Right - x - 2), e.Bounds.Height), e.Item.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            slots = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F125, HideSelection = false };
            slots.Columns.Add(Lang.T("Label"), 240); slots.Columns.Add(Lang.T("Slot"), 220); slots.Columns.Add("PS5", 140); slots.Columns.Add("PC", 140); slots.Columns.Add(Lang.T("Sync"), 260);
            slots.DoubleClick += (s, e) => Rename();
            slots.ItemChecked += (s, e) => { var u = e.Item.Tag as SlotUnit; if (u != null && planIsSync) u.Selected = e.Item.Checked && u.Direction != Dir.None && !u.Skip; UpdateButtons(); };
            DarkList.Style(slots, true, Theme.F125);
            add = new DarkButton("Add", BtnKind.Primary, Ico.Check, true); add.Click += (s, e) => Add();
            edit = new DarkButton("Edit", BtnKind.Normal, Ico.Gear, true); edit.Click += (s, e) => Edit();
            remove = new DarkButton("Remove", BtnKind.Ghost, Ico.Close, true); remove.Click += (s, e) => Remove();
            refresh = new DarkButton("Refresh slots", BtnKind.Normal, Ico.Search, true); refresh.Click += (s, e) => ListSlots();
            rename = new DarkButton("Rename slot", BtnKind.Normal, null, true); rename.Click += (s, e) => Rename();
            bkSlot = new DarkButton("Back up checked slots", BtnKind.Normal, Ico.Archive, true); bkSlot.Click += (s, e) => Backup(false);
            bkGame = new DarkButton("Back up whole game", BtnKind.Primary, Ico.Archive, true); bkGame.Click += (s, e) => Backup(true);
            analyze = new DarkButton("Analyze sync", BtnKind.Normal, Ico.Sync, true); analyze.Click += (s, e) => AnalyzeSync();
            apply = new DarkButton("Apply sync", BtnKind.Primary, Ico.Check, true); apply.Click += (s, e) => ApplySync();
            openBk = new DarkButton("Open backups", BtnKind.Normal, Ico.Folder, true);
            openBk.Click += (s, e) => { var r = Current; if (r == null) return; try { var d = RecompBackup.Root(S, r); Directory.CreateDirectory(d); Process.Start("explorer.exe", "\"" + d + "\""); } catch { } };
            banner = new Banner();
            banner.Set(BannerKind.Neutral, "Recomp", "Add an entry for each recomp or homebrew game: pick its PS5 save folder, then back up its slots.");
            foreach (Control c in new Control[] { entries, slots, add, edit, remove, refresh, rename, bkSlot, bkGame, analyze, apply, openBk, banner }) Controls.Add(c);
            FillEntries();
            UpdateButtons();
        }

        RecompSettings R { get { if (S.Recomp == null) S.Recomp = new RecompSettings(); if (S.Recomp.Entries == null) S.Recomp.Entries = new List<RecompEntry>(); return S.Recomp; } }
        RecompEntry Current { get { return entries.SelectedItems.Count == 0 ? null : entries.SelectedItems[0].Tag as RecompEntry; } }

        public override string Subtitle { get { return Lang.T("Recomp and homebrew saves \u00B7 renamable slots \u00B7 zip backups \u00B7 optional sync (beta)"); } }

        protected override void DoLayout()
        {
            int lw = 240;
            int leftBottom = Ui.LayoutWrap(0, 0, lw, 6, 6, add, edit, remove);
            int entriesTop = leftBottom + 10;
            entries.SetBounds(0, entriesTop, lw, Math.Max(80, Height - entriesTop));
            entries.Columns[0].Width = lw - 6;

            int x = lw + 16;
            int rw = Math.Max(200, Width - x);
            int row1Bottom = Ui.LayoutToolbar(x, 0, rw, 6, 6, new Control[] { refresh, rename, bkSlot, bkGame }, new Control[] { openBk });
            int row2Bottom = Ui.LayoutWrap(x, row1Bottom + 6, rw, 6, 6, analyze, apply);
            int bannerY = row2Bottom + 10;
            banner.SetBounds(x, bannerY, rw, 54);
            int slotsY = bannerY + 64;
            slots.SetBounds(x, slotsY, rw, Math.Max(80, Height - slotsY));
            int w = slots.ClientSize.Width;
            if (w > 500)
            {
                slots.Columns[1].Width = 80; slots.Columns[2].Width = 140; slots.Columns[3].Width = 110; slots.Columns[4].Width = 200;
                slots.Columns[0].Width = Math.Max(160, w - 80 - 140 - 110 - 200 - 2);
            }
        }

        void UpdateButtons()
        {
            var r = Current; bool b = W.Busy;
            edit.Enabled = remove.Enabled = r != null && !b;
            refresh.Enabled = bkGame.Enabled = r != null && !b && !Demo.On;
            rename.Enabled = r != null && !b && slots.SelectedItems.Count == 1;
            bkSlot.Enabled = r != null && !b && slots.CheckedItems.Count > 0 && !planIsSync;
            analyze.Enabled = r != null && !b && r.SyncEnabled && !string.IsNullOrEmpty(r.PcPath);
            apply.Enabled = r != null && !b && planIsSync && plan != null && !planDry && (plan.ToPs5 + plan.ToPc) > 0;
            add.Enabled = !b;
            openBk.Enabled = r != null;
        }

        public override void Entered()
        {
            if (entries.Items.Count > 0 && plan == null)
            {
                if (entries.SelectedItems.Count == 0) entries.Items[0].Selected = true;
                else if (Demo.Sample || W.CanAutoAnalyze) ListSlots();
                else banner.Set(BannerKind.Neutral, Current != null ? Current.Name : "Recomp", Lang.T("PS5 not online — start FTP or press Refresh slots when ready."));
            }
        }
        public override void BusyChanged(bool busy) { UpdateButtons(); }
        public override void DryRunChanged()
        {
            if (Visible && planIsSync && plan != null && !W.Busy && planDry != W.DryRun) { AnalyzeSync(); return; }
            if (planIsSync) { plan = null; slots.Items.Clear(); UpdateButtons(); }
        }
        public override void SettingsChanged() { FillEntries(); }

        void FillEntries()
        {
            if (entries == null) return;
            string sel = Current != null ? Current.Id : null;
            entries.BeginUpdate();
            entries.Items.Clear();
            icons.Images.Clear();
            foreach (var r in R.Entries)
            {
                var im = RecompIcons.Load(r);
                int idx = -1;
                if (im != null) { icons.Images.Add(r.Id, im); idx = icons.Images.Count - 1; }
                var li = new ListViewItem((r.Name.Length > 0 ? r.Name : r.Id) + (r.SyncEnabled ? "  \u21C4" : ""), idx) { Tag = r, BackColor = Theme.Card, ForeColor = Theme.Text };
                entries.Items.Add(li);
                if (r.Id == sel) li.Selected = true;
            }
            entries.EndUpdate();
            if (R.Entries.Count == 0) banner.Set(BannerKind.Neutral, "Recomp", "No entries yet: press Add and pick the PS5 save folder of a recomp game (e.g. /mnt/usb0/homebrew/PPSAxxxxx/saves).");
            UpdateButtons();
        }

        void SaveSettings() { try { SettingsStore.Save(S); } catch (Exception ex) { W.Log("[Recomp] " + ex.Message); } }

        void Add()
        {
            var r = new RecompEntry();
            using (var d = new RecompEditDialog(r, true)) if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
            R.Entries.Add(r); SaveSettings(); FillEntries();
            foreach (ListViewItem li in entries.Items) if (li.Tag == r) li.Selected = true;
        }

        void Edit()
        {
            var r = Current; if (r == null) return;
            using (var d = new RecompEditDialog(r, false)) if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
            SaveSettings(); FillEntries(); ListSlots();
        }

        void Remove()
        {
            var r = Current; if (r == null) return;
            if (DarkDialog.Ask(FindForm(), Lang.T("Remove entry?"), Lang.F("Remove \"{0}\" from RetroSync? Nothing is deleted on the PS5 or the PC, and existing backups stay in:", r.Name) + "\n" + RecompBackup.Root(S, r), "Remove", "Cancel", Ico.Warning, Theme.Warn) != DialogResult.OK) return;
            R.Entries.Remove(r); SaveSettings(); slots.Items.Clear(); plan = null; FillEntries();
        }

        string Label(SlotUnit u) { return prov != null ? prov.LabelFor(u) : u.Slot; }

        void Rename()
        {
            var r = Current; if (r == null || slots.SelectedItems.Count != 1) return;
            var u = slots.SelectedItems[0].Tag as SlotUnit; if (u == null) return;
            var v = InputDialog.Ask(FindForm(), Lang.T("Rename slot"), Lang.T("Label"), Label(u));
            if (v == null) return;
            if (r.SlotLabels == null) r.SlotLabels = new Dictionary<string, string>();
            if (v.Trim().Length == 0) r.SlotLabels.Remove(u.Key); else r.SlotLabels[u.Key] = v.Trim();
            SaveSettings();
            slots.SelectedItems[0].Text = Label(u);
        }

        // Lists the slots (read-only, no hashing unless sync is on and a PC folder is set).
        void ListSlots() { Run(false); }
        void AnalyzeSync() { Run(true); }

        void Run(bool sync)
        {
            var r = Current; if (r == null || W.Busy) return;
            if (Demo.Sample)
            {
                prov = new RecompProvider(r); plan = Demo.RecompPlan(r, sync); planIsSync = sync; planDry = W.DryRun; FillSlots();
                if (sync)
                {
                    int dact = plan.ToPs5 + plan.ToPc;
                    banner.Set(BannerKind.Info, Lang.F("{0} save(s) to sync", dact), Lang.F("{0} to the PS5, {1} to the PC, {2} identical", plan.ToPs5, plan.ToPc, plan.Units.Count(i => i.Identical)) + " \u00B7 " + Lang.T("dry-run: nothing will be written"));
                }
                else banner.Set(BannerKind.Ok, Lang.F("{0} slot(s)", plan.Units.Count(u => !u.Skip)), Lang.T("check slots and press Back up, or double-click a slot to rename it"));
                UpdateButtons();
                return;
            }
            if (eng != null) { eng.Dispose(); eng = null; }
            plan = null; slots.Items.Clear(); planIsSync = sync; planDry = W.DryRun;
            prov = new RecompProvider(r);
            var e = new SlotEngine(S, prov, sync ? W.DryRun : true, x => W.Log("[Recomp] " + x));
            eng = e;
            W.SetBusy(true);
            banner.Set(BannerKind.Busy, sync ? "Analysing\u2026" : "Reading slots\u2026", r.Ps5Path, 0);
            Task.Factory.StartNew(() => e.BuildPlan(x => W.Ui(() => banner.Progress = x))).ContinueWith(t =>
            {
                W.SetBusy(false);
                if (t.IsFaulted)
                {
                    string m = MainWindow.Root(t.Exception);
                    W.Log("[Recomp] ERROR: " + m);
                    banner.Set(BannerKind.Bad, sync ? "Analysis failed" : "Could not read the slots", m);
                    UpdateButtons(); return;
                }
                plan = t.Result;
                foreach (var n in plan.Notes) W.Log("[Recomp] " + n);
                FillSlots();
                if (sync)
                {
                    int act = plan.ToPs5 + plan.ToPc;
                    banner.Set(act > 0 ? BannerKind.Info : BannerKind.Ok, act > 0 ? Lang.F("{0} save(s) to sync", act) : Lang.T("Everything aligned"),
                        Lang.F("{0} to the PS5, {1} to the PC, {2} identical", plan.ToPs5, plan.ToPc, plan.Units.Count(i => i.Identical)) + (planDry ? " \u00B7 " + Lang.T("dry-run: nothing will be written") : ""));
                }
                else
                    banner.Set(BannerKind.Ok, Lang.F("{0} slot(s)", plan.Units.Count(u => !u.Skip)),
                        (prov.IsXboxStyle ? Lang.T("Xbox 360 layout") + " \u00B7 " : "") + Lang.T("check slots and press Back up, or double-click a slot to rename it"));
                UpdateButtons();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static string Side(bool ex, DateTime? t, long size) { return ex ? (t.HasValue ? t.Value.ToLocalTime().ToString("dd/MM/yy HH:mm") : "") + " \u00B7 " + Util.Size(size) : "\u2014"; }

        void FillSlots()
        {
            slots.BeginUpdate();
            slots.Items.Clear();
            foreach (var u in plan.Units.OrderBy(x => x.Skip).ThenByDescending(x => x.Ps5Mtime ?? x.PcMtime))
            {
                var li = new ListViewItem(Label(u)) { Tag = u, BackColor = Theme.Card };
                li.SubItems.Add(u.Slot);
                li.SubItems.Add(Side(u.Ps5Exists, u.Ps5Mtime, u.Ps5Size));
                li.SubItems.Add(Side(u.PcExists, u.PcMtime, u.PcSize));
                li.SubItems.Add(planIsSync ? (u.Direction == Dir.ToPs5 ? "PC \u2192 PS5 \u00B7 " : u.Direction == Dir.ToPc ? "PS5 \u2192 PC \u00B7 " : "") + Lang.T(u.Reason) : (u.Skip ? Lang.T(u.Reason) : ""));
                li.ForeColor = u.Skip ? Theme.Muted : u.Conflict ? Theme.Warn : Theme.Text;
                li.Checked = planIsSync ? (u.Selected && u.Direction != Dir.None && !u.Skip) : false;
                slots.Items.Add(li);
            }
            slots.EndUpdate();
        }

        void Backup(bool whole)
        {
            var r = Current; if (r == null || W.Busy) return;
            if (Demo.SimulatePs5) { DarkDialog.Info(FindForm(), Demo.NoticeTitle, Demo.NoticeText("Demo mode does not write anything.")); return; }
            if (plan == null || planIsSync) { ListSlots(); banner.Set(BannerKind.Info, "Slots refreshed", "Check the slots to back up, then press the button again."); return; }
            var chosen = whole ? plan.Units.Where(u => !u.Skip).ToList() : slots.CheckedItems.Cast<ListViewItem>().Select(li => li.Tag as SlotUnit).Where(u => u != null && !u.Skip).ToList();
            if (chosen.Count == 0 && !whole) return;
            var e = eng; var p = prov;
            W.SetBusy(true);
            banner.Set(BannerKind.Busy, "Backing up\u2026", whole ? Lang.T("whole game") : Lang.F("{0} slot(s)", chosen.Count), 0);
            Task.Factory.StartNew(() => RecompBackup.Run(S, r, e.Ftp, chosen, whole, u => p.LabelFor(u), x => W.Log("[Recomp] " + x))).ContinueWith(t =>
            {
                W.SetBusy(false);
                var entry = new ActivityEntry { Kind = "Backup", Title = "Recomp \u00B7 " + r.Name, Files = chosen.Count };
                if (t.IsFaulted)
                {
                    string m = MainWindow.Root(t.Exception);
                    W.Log("[Recomp] ERROR: " + m);
                    banner.Set(BannerKind.Bad, "Backup failed", m);
                    entry.Status = "error"; entry.Detail = m;
                }
                else
                {
                    banner.Set(BannerKind.Ok, "Backup done \u2714", t.Result);
                    entry.Status = "ok"; entry.Detail = Path.GetFileName(t.Result);
                }
                ActivityLog.Add(entry);
                UpdateButtons();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ApplySync()
        {
            var r = Current;
            if (r == null || plan == null || !planIsSync || planDry || W.Busy) return;
            if (Demo.SimulatePs5) { DarkDialog.Info(FindForm(), Demo.NoticeTitle, Demo.NoticeText("Demo mode does not write anything.")); return; }
            if (eng == null) return;
            int a = plan.ToPs5, b = plan.ToPc;
            if (DarkDialog.Ask(FindForm(), Lang.T("Confirm sync"),
                Lang.F("About to write {0} save(s) to the PS5 and {1} to the PC.", a, b) + "\n\n" + Lang.T("Every overwritten file is first copied to:") + "\n" + Path.Combine(S.BackupRoot, prov.Id) +
                "\n\n" + Lang.T("Close the game on the PS5 first.") + "\n\n" + Lang.T("Continue?"), "Continue", "Cancel", Ico.Sync) != DialogResult.OK) return;
            var p = plan; var e = eng;
            W.SetBusy(true);
            banner.Set(BannerKind.Busy, "Syncing\u2026", Lang.F("{0} to the PS5, {1} to the PC", a, b), 0);
            Task.Factory.StartNew(() => e.Apply(p, x => W.Ui(() => banner.Progress = x))).ContinueWith(t =>
            {
                W.SetBusy(false);
                e.Dispose(); eng = null; plan = null; planIsSync = false;
                slots.Items.Clear();
                var entry = new ActivityEntry { Kind = "Recomp", Title = "Recomp \u00B7 " + r.Name, ToPs5 = a, ToPc = b, Files = a + b };
                if (t.IsFaulted)
                {
                    string m = MainWindow.Root(t.Exception);
                    W.Log("[Recomp] ERROR: " + m);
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
