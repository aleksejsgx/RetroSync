using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// Slot-based save sync, new in 2.6. One "unit" (a save slot) is a group of files that always travel
// together, e.g. a Switch title save folder, or an Xbox 360 content folder plus its header file.
// The decision rules are the same as Dolphin / RetroArch: SHA of the unit, history of the last sync,
// newest-wins with a time tolerance on conflicts, and a backup of every file before it is overwritten.
// Providers (Eden, Xbox 360, Recomp) only describe where the units are; the engine does the rest.
namespace RetroSync
{
    // ------------------------------------------------------------------ settings
    public class EdenSettings
    {
        public bool IncludeInSyncSave = false;
        public string PcSaveRoot = "";      // <eden>\user\nand\user\save\0000000000000000
        public string Ps5SaveRoot = "/data/prosperoeden/user/nand/user/save/0000000000000000";
        public string PcProfile = "";       // 32-hex user id, empty = the only profile found
        public string Ps5Profile = "";
        public List<string> Excludes = new List<string> { "*.tmp", "*.retrosync.tmp", "desktop.ini", "Thumbs.db" };
    }

    public class X360Settings
    {
        public bool IncludeInSyncSave = false;
        public string PcContentRoot = "";   // Xenia "Content root" (see xenia.log), e.g. <xenia>\content
        public string Ps5SavesRoot = "/data/homebrew/PPSA50011/saves";
        public string PcProfile = "";       // XUID (16 hex), empty = the only profile found
        public string Ps5Profile = "";
        public bool RewriteHeaderProfile = true;   // write the destination XUID into copied .header files
        public List<string> Excludes = new List<string> { "*.tmp", "*.retrosync.tmp", "desktop.ini", "Thumbs.db" };
    }

    public class RecompEntry
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 12);
        public string Name = "";
        public string IconFile = "";        // file name inside <data dir>\recomp-icons
        public string Ps5Path = "";         // save folder on the PS5, e.g. /mnt/usb0/homebrew/PPSAxxxxx/saves
        public string PcPath = "";          // optional: same save folder on the PC (needed for sync and PC backup)
        public List<string> Includes = new List<string>();   // empty = everything
        public List<string> Excludes = new List<string> { "*.tmp", "*.retrosync.tmp" };
        public List<string> ExtraBackupPaths = new List<string>();  // relative to the parent of Ps5Path, or absolute (e.g. UserData, menu.ini)
        public string SlotMode = "auto";    // auto | xbox360 | folders
        public int SlotDepth = 1;           // folders mode: depth of the slot entries below the save folder
        public bool SyncEnabled = false;    // default: backup only
        public Dictionary<string, string> SlotLabels = new Dictionary<string, string>();
    }

    public class RecompSettings
    {
        public List<RecompEntry> Entries = new List<RecompEntry>();
    }

    // ------------------------------------------------------------------ model
    class SlotPart
    {
        public string Name;       // short name used in relative keys ("data", "header")
        public string PcDir;      // absolute PC folder (null = no PC side)
        public string Ps5Dir;     // absolute PS5 folder (null = no PS5 side)
        public string FileOnly;   // when set, only this file of the folder belongs to the part
    }

    class SlotFile
    {
        public string Rel;        // part/relative path
        public SlotPart Part;
        public string Sub;        // path inside the part ('/' separators)
        public bool PcExists, Ps5Exists;
        public long PcSize, Ps5Size;
        public DateTime? PcMtime, Ps5Mtime;
        public string PcSha, Ps5Sha;   // canonical hashes
        public byte[] Ps5Data;
        public string PcPath { get { return Part.PcDir == null ? null : Path.Combine(Part.PcDir, Sub.Replace('/', Path.DirectorySeparatorChar)); } }
        public string Ps5Path { get { return Part.Ps5Dir == null ? null : Part.Ps5Dir.TrimEnd('/') + "/" + Sub; } }
    }

    class SlotUnit
    {
        public string Key, Display, Group, Slot;
        public string HeaderName;         // display name read from an Xbox 360 style header
        public List<SlotPart> Parts = new List<SlotPart>();
        public List<SlotFile> Files = new List<SlotFile>();
        public bool PcExists, Ps5Exists;
        public long PcSize, Ps5Size;
        public DateTime? PcMtime, Ps5Mtime;
        public string PcSha, Ps5Sha;
        public Dir Direction = Dir.None;
        public bool Conflict, Identical, Selected = true, Skip;
        public string Reason = "";
        public ItemState Prev;
    }

    class SlotPlan
    {
        public List<SlotUnit> Units = new List<SlotUnit>();
        public List<string> Notes = new List<string>();
        public bool DryRun;
        public int ToPs5 { get { return Units.Count(i => i.Selected && i.Direction == Dir.ToPs5); } }
        public int ToPc { get { return Units.Count(i => i.Selected && i.Direction == Dir.ToPc); } }
    }

    interface ISlotProvider
    {
        string Id { get; }            // state / backup folder name
        string Title { get; }
        bool HasPc { get; }
        List<string> Excludes { get; }
        List<string> Includes { get; }
        // Describe the units. ftp is connected (read-only during analysis).
        List<SlotUnit> Discover(FtpClient ftp, SlotPlan plan);
        // Canonical bytes used for hashing (e.g. a header with the profile id blanked).
        byte[] Canonical(SlotFile f, byte[] data);
        // Transform the bytes for the destination side.
        byte[] ForDestination(SlotFile f, byte[] data, Dir dir);
    }

    // ------------------------------------------------------------------ Xbox 360 content headers
    static class X360Header
    {
        public const int ProfileOffset = 0x371;
        public const int TitleOffset = 0x360;
        public const int NameOffset = 0x411;

        public static bool IsCon(byte[] d)
        {
            if (d == null || d.Length < 0x412) return false;
            string m = Encoding.ASCII.GetString(d, 0, 4);
            return m == "CON " || m == "LIVE" || m == "PIRS";
        }

        // Compact header written by some PS5 recomps (328 bytes): u32 type, u32 ?, UTF-16BE name at 0x08,
        // ASCII folder name at 0x108, title id at 0x140.
        public static bool IsCompact(byte[] d) { return d != null && d.Length >= 0x144 && d.Length <= 0x1000 && d[0] == 0 && d[1] == 0 && d[2] == 0 && d[3] <= 0x20; }

        public static string DisplayName(byte[] d)
        {
            try
            {
                if (IsCon(d)) return Utf16(d, NameOffset, Math.Min(256, d.Length - NameOffset));
                if (IsCompact(d)) return Utf16(d, 0x08, 0x100);
            }
            catch { }
            return null;
        }

        static string Utf16(byte[] d, int off, int len)
        {
            len -= len % 2;
            var s = Encoding.BigEndianUnicode.GetString(d, off, len);
            int z = s.IndexOf('\0'); if (z >= 0) s = s.Substring(0, z);
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        public static string ProfileHex(byte[] d)
        {
            if (!IsCon(d) || d.Length < ProfileOffset + 8) return null;
            var sb = new StringBuilder();
            for (int i = 0; i < 8; i++) sb.Append(d[ProfileOffset + i].ToString("X2"));
            return sb.ToString();
        }

        public static byte[] Blank(byte[] d)
        {
            if (!IsCon(d) || d.Length < ProfileOffset + 8) return d;
            var c = (byte[])d.Clone();
            for (int i = 0; i < 8; i++) c[ProfileOffset + i] = 0;
            return c;
        }

        public static byte[] WithProfile(byte[] d, string fromHex, string toHex)
        {
            if (!IsCon(d) || string.IsNullOrEmpty(toHex) || toHex.Length != 16) return d;
            string cur = ProfileHex(d);
            // only rewrite when the header carries the source profile (or nothing)
            if (cur != null && cur != "0000000000000000" && !string.IsNullOrEmpty(fromHex) && !cur.Equals(fromHex, StringComparison.OrdinalIgnoreCase)) return d;
            var c = (byte[])d.Clone();
            for (int i = 0; i < 8; i++) c[ProfileOffset + i] = Convert.ToByte(toHex.Substring(i * 2, 2), 16);
            return c;
        }
    }

    static class Hex
    {
        public static readonly Regex Id16 = new Regex("^[0-9A-Fa-f]{16}$");
        public static readonly Regex Id8 = new Regex("^[0-9A-Fa-f]{8}$");
        public static readonly Regex Id32 = new Regex("^[0-9A-Fa-f]{32}$");
        public static bool AllZero(string s) { return s.Trim('0').Length == 0; }
    }

    // ------------------------------------------------------------------ engine
    class SlotEngine : IDisposable
    {
        readonly AppSettings S;
        readonly ISlotProvider P;
        readonly bool dry;
        readonly Action<string> log;
        FtpClient ftp;
        readonly StateStore state;

        public static string StatePathFor(string id) { return Path.Combine(SettingsStore.DataDir, "RetroSync." + id + "-state.json"); }

        public SlotEngine(AppSettings s, ISlotProvider p, bool dryRun, Action<string> log)
        {
            S = s; P = p; dry = dryRun; this.log = log ?? (x => { });
            state = new StateStore(StatePathFor(p.Id));
        }

        public void Dispose() { if (ftp != null) { try { ftp.Dispose(); } catch { } ftp = null; } }

        public FtpClient Ftp
        {
            get
            {
                if (ftp == null)
                {
                    ftp = new FtpClient(S.FtpHost, S.FtpPort, S.FtpUser, S.FtpPassword, S.FtpTimeoutSeconds)
                    { ReadOnly = dry, ListTimesUtc = S.Ps5ListTimesAreUtc, ClockOffsetMinutes = S.Ps5ClockOffsetMinutes };
                    ftp.Connect();
                }
                return ftp;
            }
        }

        bool Wanted(string rel)
        {
            if (Glob.AnyPath(P.Excludes ?? new List<string>(), rel) || Glob.AnyPath(P.Excludes ?? new List<string>(), Path.GetFileName(rel))) return false;
            var inc = P.Includes;
            return inc == null || inc.Count == 0 || Glob.AnyPath(inc, rel) || Glob.AnyPath(inc, Path.GetFileName(rel));
        }

        public SlotPlan BuildPlan(Action<int> progress)
        {
            var plan = new SlotPlan { DryRun = dry };
            log(Lang.F("Connecting to the PS5 ({0})\u2026", S.FtpHost + ":" + S.FtpPort));
            var units = P.Discover(Ftp, plan);
            int n = 0;
            foreach (var u in units)
            {
                n++;
                if (!u.Skip) Index(u);
                if (!u.Skip) Decide(u);
                plan.Units.Add(u);
                if (progress != null) progress(n * 100 / Math.Max(1, units.Count));
            }
            return plan;
        }

        // Lists every file of the unit on both sides and hashes it.
        public void Index(SlotUnit u)
        {
            var files = new Dictionary<string, SlotFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in u.Parts)
            {
                if (part.PcDir != null && P.HasPc)
                {
                    foreach (var kv in LocalFiles(part))
                    {
                        var f = Get(files, part, kv.Key);
                        var fi = kv.Value;
                        f.PcExists = true; f.PcSize = fi.Length; f.PcMtime = fi.LastWriteTimeUtc;
                        f.PcSha = Util.Sha(P.Canonical(f, File.ReadAllBytes(fi.FullName)));
                    }
                }
                if (part.Ps5Dir != null)
                {
                    foreach (var kv in RemoteFiles(part))
                    {
                        var f = Get(files, part, kv.Key);
                        var e = kv.Value;
                        f.Ps5Exists = true; f.Ps5Size = e.Size; f.Ps5Mtime = e.ModifiedUtc;
                        var prev = state.Get(u.Key + "|" + f.Rel);
                        if (!P.HasPc) continue;   // backup only: sizes and dates are enough, nothing to compare
                        if (prev != null && prev.RemoteSha != null && prev.RemoteSize == e.Size && e.ModifiedUtc.HasValue && prev.RemoteMtime == e.ModifiedUtc.Value.Ticks)
                            f.Ps5Sha = prev.RemoteSha;
                        else { f.Ps5Data = Ftp.Download(f.Ps5Path); f.Ps5Sha = Util.Sha(P.Canonical(f, f.Ps5Data)); }
                    }
                }
            }
            u.Files = files.Values.OrderBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).ToList();
            u.PcExists = u.Files.Any(f => f.PcExists);
            u.Ps5Exists = u.Files.Any(f => f.Ps5Exists);
            u.PcSize = u.Files.Where(f => f.PcExists).Sum(f => f.PcSize);
            u.Ps5Size = u.Files.Where(f => f.Ps5Exists).Sum(f => f.Ps5Size);
            u.PcMtime = u.Files.Where(f => f.PcExists && f.PcMtime.HasValue).Select(f => f.PcMtime).DefaultIfEmpty(null).Max();
            u.Ps5Mtime = u.Files.Where(f => f.Ps5Exists && f.Ps5Mtime.HasValue).Select(f => f.Ps5Mtime).DefaultIfEmpty(null).Max();
            u.PcSha = u.PcExists ? UnitSha(u.Files.Where(f => f.PcExists), true) : null;
            u.Ps5Sha = u.Ps5Exists ? UnitSha(u.Files.Where(f => f.Ps5Exists), false) : null;
        }

        static string UnitSha(IEnumerable<SlotFile> files, bool pc)
        {
            var sb = new StringBuilder();
            foreach (var f in files) sb.Append(f.Rel.ToLowerInvariant()).Append(':').Append(pc ? f.PcSha : f.Ps5Sha).Append('\n');
            return Util.Sha(sb.ToString());
        }

        static SlotFile Get(Dictionary<string, SlotFile> d, SlotPart part, string sub)
        {
            string rel = part.Name + "/" + sub;
            SlotFile f;
            if (!d.TryGetValue(rel, out f)) { f = new SlotFile { Rel = rel, Part = part, Sub = sub }; d[rel] = f; }
            return f;
        }

        IEnumerable<KeyValuePair<string, FileInfo>> LocalFiles(SlotPart part)
        {
            if (!Directory.Exists(part.PcDir)) yield break;
            if (part.FileOnly != null)
            {
                var p = Path.Combine(part.PcDir, part.FileOnly);
                if (File.Exists(p) && Wanted(part.FileOnly)) yield return new KeyValuePair<string, FileInfo>(part.FileOnly, new FileInfo(p));
                yield break;
            }
            string root = part.PcDir.TrimEnd('\\', '/');
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');
                if (!Wanted(rel)) continue;
                yield return new KeyValuePair<string, FileInfo>(rel, new FileInfo(f));
            }
        }

        IEnumerable<KeyValuePair<string, RemoteEntry>> RemoteFiles(SlotPart part)
        {
            if (part.FileOnly != null)
            {
                var l = Ftp.ListDir(part.Ps5Dir);
                if (l == null) yield break;
                var e = l.FirstOrDefault(x => !x.IsDir && string.Equals(x.Name, part.FileOnly, StringComparison.OrdinalIgnoreCase));
                if (e != null && Wanted(part.FileOnly)) yield return new KeyValuePair<string, RemoteEntry>(e.Name, e);
                yield break;
            }
            var w = Ftp.Walk(part.Ps5Dir);
            if (w == null) yield break;
            foreach (var kv in w) if (Wanted(kv.Key)) yield return kv;
        }

        void Decide(SlotUnit u)
        {
            u.Prev = state.Get(u.Key);
            if (!P.HasPc) { u.Direction = Dir.None; u.Reason = "backup only (no PC folder)"; u.Selected = false; return; }
            if (!u.PcExists && !u.Ps5Exists) { u.Skip = true; u.Reason = "empty"; return; }
            if (!u.PcExists || !u.Ps5Exists)
            {
                if (u.Prev != null) { u.Direction = Dir.None; u.Selected = false; u.Reason = u.PcExists ? Reasons.DeletedOnPs5 : Reasons.DeletedOnPc; }
                else { u.Direction = u.PcExists ? Dir.ToPs5 : Dir.ToPc; u.Reason = u.PcExists ? Reasons.OnlyPc : Reasons.OnlyPs5; }
                return;
            }
            if (u.PcSha == u.Ps5Sha) { u.Identical = true; u.Selected = false; u.Reason = Reasons.Identical; return; }
            bool pcCh = u.Prev == null || u.Prev.LocalSha != u.PcSha;
            bool psCh = u.Prev == null || u.Prev.RemoteSha != u.Ps5Sha;
            if (pcCh && !psCh) { u.Direction = Dir.ToPs5; u.Reason = Reasons.ChangedPc; }
            else if (!pcCh && psCh) { u.Direction = Dir.ToPc; u.Reason = Reasons.ChangedPs5; }
            else if (!pcCh && !psCh) { u.Identical = true; u.Selected = false; u.Reason = Reasons.NeitherChanged; }
            else
            {
                u.Conflict = true;
                Dir n = Newer(u);
                u.Direction = n;
                u.Reason = Reasons.Conflict(u.Prev == null, n);
                if (n == Dir.None) u.Selected = false;
            }
        }

        Dir Newer(SlotUnit u)
        {
            if (!u.PcMtime.HasValue || !u.Ps5Mtime.HasValue) return Dir.None;
            double d = (u.PcMtime.Value - u.Ps5Mtime.Value).TotalSeconds;
            if (Math.Abs(d) <= S.TimeToleranceSeconds) return Dir.None;
            return d > 0 ? Dir.ToPs5 : Dir.ToPc;
        }

        // ------------------------------------------------------------ apply
        public int Apply(SlotPlan plan, Action<int> progress)
        {
            if (dry) throw new InvalidOperationException("Preview mode: no changes applied.");
            var bk = new BackupManager(Path.Combine(S.BackupRoot, P.Id), S.BackupKeep, log);
            var todo = plan.Units.Where(i => i.Selected && !i.Skip && (i.Direction == Dir.ToPs5 || i.Direction == Dir.ToPc)).ToList();
            int done = 0, n = 0;
            foreach (var u in todo)
            {
                n++;
                string bkRel = Safe(u.Key);
                bool toPs5 = u.Direction == Dir.ToPs5;
                foreach (var f in u.Files)
                {
                    if (toPs5 ? !f.PcExists : !f.Ps5Exists)
                    {
                        if (toPs5 ? f.Ps5Exists : f.PcExists) log("  " + Lang.T("kept (not in the source copy)") + ": " + f.Rel);
                        continue;
                    }
                    if (toPs5)
                    {
                        if (f.Part.Ps5Dir == null) continue;
                        var data = P.ForDestination(f, File.ReadAllBytes(f.PcPath), Dir.ToPs5);
                        if (f.Ps5Exists) bk.SaveBytes("PS5", bkRel + "/" + f.Rel, f.Ps5Data ?? Ftp.Download(f.Ps5Path));
                        string p = f.Ps5Path;
                        Ftp.MakeDirs(p.Substring(0, p.LastIndexOf('/')));
                        Ftp.Upload(p, data);
                        log("\u2192 PS5  " + p);
                    }
                    else
                    {
                        if (f.Part.PcDir == null) continue;
                        var data = P.ForDestination(f, f.Ps5Data ?? Ftp.Download(f.Ps5Path), Dir.ToPc);
                        if (f.PcExists) bk.SaveLocal("PC", bkRel + "/" + f.Rel, f.PcPath);
                        LocalFs.Write(f.PcPath, data, f.Ps5Mtime);
                        log("\u2192 PC   " + f.PcPath);
                    }
                }
                done++;
                // re-index so the history holds the hashes and times the next analysis will see
                try { foreach (var f in u.Files) f.Ps5Data = null; Index(u); } catch (Exception e) { log("  ! " + e.Message); }
                Record(u);
                if (progress != null) progress(n * 100 / Math.Max(1, todo.Count));
            }
            foreach (var u in plan.Units.Where(i => i.Identical && i.PcExists && i.Ps5Exists && i.PcSha == i.Ps5Sha)) Record(u);
            state.Save();
            bk.Prune();
            if (bk.Count > 0) log(Lang.F("Backup of {0} overwritten file(s): {1}", bk.Count, bk.SessionDir));
            return done;
        }

        void Record(SlotUnit u)
        {
            state.Set(u.Key, new ItemState
            {
                LocalSha = u.PcSha, RemoteSha = u.Ps5Sha, LocalSize = u.PcSize, RemoteSize = u.Ps5Size,
                LocalMtime = u.PcMtime.HasValue ? u.PcMtime.Value.Ticks : 0, RemoteMtime = u.Ps5Mtime.HasValue ? u.Ps5Mtime.Value.Ticks : 0,
                Synced = DateTime.UtcNow.Ticks
            });
            foreach (var f in u.Files.Where(x => x.Ps5Exists && x.Ps5Sha != null))
                state.Set(u.Key + "|" + f.Rel, new ItemState { RemoteSha = f.Ps5Sha, RemoteSize = f.Ps5Size, RemoteMtime = f.Ps5Mtime.HasValue ? f.Ps5Mtime.Value.Ticks : 0, Synced = DateTime.UtcNow.Ticks });
        }

        public static string Safe(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) if (c != '/') n = n.Replace(c, '_');
            return n.Replace('|', '/');
        }

        public static string Format(SlotPlan p)
        {
            var sb = new StringBuilder();
            foreach (var n in p.Notes) sb.AppendLine("  * " + n);
            sb.AppendLine("  Slots: " + p.Units.Count + ", aligned " + p.Units.Count(i => i.Identical) + ", to PS5 " + p.ToPs5 + ", to PC " + p.ToPc + ", conflicts " + p.Units.Count(i => i.Conflict));
            foreach (var i in p.Units.Where(x => !x.Identical && !x.Skip))
                sb.AppendLine("    " + (i.Direction == Dir.ToPs5 ? "PC \u2192 PS5" : i.Direction == Dir.ToPc ? "PS5 \u2192 PC" : "   \u2014   ") + (i.Selected ? "  " : " [ ] ") + i.Display + "  (" + i.Reason + ")");
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ Eden <-> ProsperoEden
    class EdenProvider : ISlotProvider
    {
        readonly EdenSettings E;
        public EdenProvider(EdenSettings e) { E = e ?? new EdenSettings(); }
        public string Id { get { return "eden"; } }
        public string Title { get { return "Switch \u00B7 Eden"; } }
        public bool HasPc { get { return true; } }
        public List<string> Excludes { get { return E.Excludes; } }
        public List<string> Includes { get { return null; } }
        public string PcProfileUsed, Ps5ProfileUsed;

        public static string PsRoot(string p) { return "/" + (p ?? "").Replace('\\', '/').Trim('/'); }

        public List<SlotUnit> Discover(FtpClient ftp, SlotPlan plan)
        {
            if (string.IsNullOrEmpty(E.PcSaveRoot) || !Directory.Exists(E.PcSaveRoot))
                throw new InvalidOperationException(Lang.T("Eden save folder on the PC not found") + ": \"" + E.PcSaveRoot + "\" (" + Lang.T("Paths panel of the Switch \u00B7 Eden section") + ").");
            string ps = PsRoot(E.Ps5SaveRoot);
            var top = ftp.ListDir(ps);
            if (top == null) throw new InvalidOperationException(Lang.T("ProsperoEden save folder not found on the PS5 (start a game once in ProsperoEden to create the user)") + ": " + ps);
            PcProfileUsed = PickProfile(E.PcProfile, RealProfiles(Directory.GetDirectories(E.PcSaveRoot).Select(Path.GetFileName), n => HasRealPcSaves(Path.Combine(E.PcSaveRoot, n)), E.PcProfile, plan, "PC"), "PC");
            Ps5ProfileUsed = PickProfile(E.Ps5Profile, RealProfiles(top.Where(x => x.IsDir).Select(x => x.Name), n => HasRealPs5Saves(ftp, ps + "/" + n), E.Ps5Profile, plan, "PS5"), "PS5");
            plan.Notes.Add("PC profile " + PcProfileUsed + "  \u21C4  PS5 profile " + Ps5ProfileUsed);
            string pcProf = Path.Combine(E.PcSaveRoot, PcProfileUsed), psProf = ps + "/" + Ps5ProfileUsed;
            var titles = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(pcProf)) foreach (var d in Directory.GetDirectories(pcProf)) { var n = Path.GetFileName(d); if (Hex.Id16.IsMatch(n)) titles.Add(n.ToUpperInvariant()); }
            var pl = ftp.ListDir(psProf);
            if (pl != null) foreach (var d in pl.Where(x => x.IsDir)) if (Hex.Id16.IsMatch(d.Name)) titles.Add(d.Name.ToUpperInvariant());
            var res = new List<SlotUnit>();
            foreach (var t in titles)
            {
                string pcName = Directory.Exists(pcProf) ? Directory.GetDirectories(pcProf).Select(Path.GetFileName).FirstOrDefault(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)) ?? t : t;
                string psName = pl != null ? pl.Where(x => x.IsDir).Select(x => x.Name).FirstOrDefault(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)) ?? t : t;
                var u = new SlotUnit { Key = "eden|" + t, Group = t, Slot = t, Display = SwitchTitles.Name(t) };
                u.Parts.Add(new SlotPart { Name = "save", PcDir = Path.Combine(pcProf, pcName), Ps5Dir = psProf + "/" + psName });
                res.Add(u);
            }
            if (res.Count == 0) plan.Notes.Add(Lang.T("No title saves found for the selected profiles."));
            return res;
        }

        static bool IsMetaSaveName(string name)
        {
            return name.Equals(".yuzu_save_size", StringComparison.OrdinalIgnoreCase);
        }

        static bool HasRealPcSaves(string profileDir)
        {
            if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return false;
            try
            {
                foreach (var title in Directory.GetDirectories(profileDir))
                {
                    if (!Hex.Id16.IsMatch(Path.GetFileName(title))) continue;
                    foreach (var f in Directory.GetFiles(title, "*", SearchOption.AllDirectories))
                        if (!IsMetaSaveName(Path.GetFileName(f))) return true;
                }
            }
            catch { }
            return false;
        }

        static bool HasRealPs5Saves(FtpClient ftp, string profileDir)
        {
            var files = ftp.Walk(profileDir, 6);
            if (files == null || files.Count == 0) return false;
            foreach (var e in files.Values)
                if (!IsMetaSaveName(e.Name)) return true;
            return false;
        }

        // When the user has not picked a profile, skip folders with no real saves (empty, or only .yuzu_save_size).
        static IEnumerable<string> RealProfiles(IEnumerable<string> dirs, Func<string, bool> hasSaves, string configured, SlotPlan plan, string side)
        {
            var ids = dirs.Where(d => Hex.Id32.IsMatch(d) && !Hex.AllZero(d)).ToList();
            if (!string.IsNullOrEmpty(configured)) return ids;
            var keep = new List<string>();
            foreach (var id in ids)
            {
                if (hasSaves(id)) keep.Add(id);
            }
            int skipped = ids.Count - keep.Count;
            if (skipped > 0 && plan != null)
                plan.Notes.Add(Lang.F("Ignored {0} empty or metadata-only profile folder(s) on the", skipped) + " " + side + ".");
            return keep;
        }

        static string PickProfile(string configured, IEnumerable<string> dirs, string side)
        {
            var ids = dirs.Where(d => Hex.Id32.IsMatch(d) && !Hex.AllZero(d)).ToList();
            if (!string.IsNullOrEmpty(configured))
            {
                var m = ids.FirstOrDefault(x => x.Equals(configured.Trim(), StringComparison.OrdinalIgnoreCase));
                return m ?? configured.Trim().ToUpperInvariant();
            }
            if (ids.Count == 1) return ids[0];
            if (ids.Count == 0) throw new InvalidOperationException(Lang.T("No user profile folder found on the") + " " + side + ". " + Lang.T("The folder must end with nand\\user\\save\\0000000000000000 (on the PS5: .../save/0000000000000000) and contain the 32-character profile folders. Choose the profile in the Paths panel of the Switch \u00B7 Eden section."));
            throw new InvalidOperationException(Lang.T("More than one user profile on the") + " " + side + ": " + string.Join(", ", ids) + ". " + Lang.T("Choose one in the Paths panel of the Switch \u00B7 Eden section."));
        }

        public byte[] Canonical(SlotFile f, byte[] data) { return data; }
        public byte[] ForDestination(SlotFile f, byte[] data, Dir dir) { return data; }
    }

    // A handful of well-known title ids so the list is readable; anything else shows the id.
    static class SwitchTitles
    {
        static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "01007EF00011E000", "The Legend of Zelda: Breath of the Wild" },
            { "0100F2C0115B6000", "The Legend of Zelda: Tears of the Kingdom" },
            { "01006BB00C6F0000", "The Legend of Zelda: Link's Awakening" },
            { "0100152000022000", "Mario Kart 8 Deluxe" },
            { "01006A800016E000", "Super Smash Bros. Ultimate" },
            { "0100000000010000", "Super Mario Odyssey" },
            { "010028600EBDA000", "Super Mario 3D World + Bowser's Fury" },
            { "0100A3D008C5C000", "Pok\u00E9mon Scarlet" },
            { "01008F6008C5E000", "Pok\u00E9mon Violet" },
            { "01006F8002326000", "Animal Crossing: New Horizons" },
            { "010093801237C000", "Metroid Dread" },
            { "0100E95004038000", "Xenoblade Chronicles 2" },
            { "01003BC0000A0000", "Splatoon 2" },
            { "0100C2500FC20000", "Splatoon 3" },
            { "0100B04011742000", "Monster Hunter Rise" },
            { "0100FF500E34A000", "Xenoblade Chronicles: Definitive Edition" },
            { "01002DA013484000", "The Legend of Zelda: Skyward Sword HD" },
            { "0100A5C00D162000", "Cuphead" },
        };
        public static string Name(string tid) { string n; return Map.TryGetValue(tid, out n) ? n + "  (" + tid + ")" : tid; }
    }

    // ------------------------------------------------------------------ Xbox 360 (Xenia <-> PS5X360) and xbox-style recomps
    class X360Provider : ISlotProvider
    {
        readonly string pcRoot, psRoot, pcProfCfg, psProfCfg, id, title;
        readonly bool rewrite, hasPc;
        readonly List<string> excludes, includes;
        public string PcProfileUsed, Ps5ProfileUsed;
        // titles that hold the profile itself (dashboard / account): backup only
        static readonly HashSet<string> ProfileTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FFFE07D1" };

        public X360Provider(X360Settings x)
            : this("xbox360", "Xbox 360", x.PcContentRoot, x.Ps5SavesRoot, x.PcProfile, x.Ps5Profile, x.RewriteHeaderProfile, x.Excludes, null, true) { }

        public X360Provider(string id, string title, string pcRoot, string psRoot, string pcProfile, string psProfile, bool rewrite, List<string> excludes, List<string> includes, bool hasPc)
        {
            this.id = id; this.title = title; this.pcRoot = pcRoot; this.psRoot = "/" + (psRoot ?? "").Replace('\\', '/').Trim('/');
            pcProfCfg = pcProfile; psProfCfg = psProfile; this.rewrite = rewrite; this.excludes = excludes; this.includes = includes;
            this.hasPc = hasPc && !string.IsNullOrEmpty(pcRoot);
        }

        public string Id { get { return id; } }
        public string Title { get { return title; } }
        public bool HasPc { get { return hasPc; } }
        public List<string> Excludes { get { return excludes; } }
        public List<string> Includes { get { return includes; } }

        public List<SlotUnit> Discover(FtpClient ftp, SlotPlan plan)
        {
            if (hasPc && !Directory.Exists(pcRoot)) throw new InvalidOperationException(Lang.T("Xbox 360 content folder on the PC not found") + ": \"" + pcRoot + "\"");
            var top = ftp.ListDir(psRoot);
            if (top == null) throw new InvalidOperationException(Lang.T("Save folder not found on the PS5") + ": " + psRoot);
            Ps5ProfileUsed = Pick(psProfCfg, top.Where(x => x.IsDir).Select(x => x.Name), "PS5");
            PcProfileUsed = hasPc ? Pick(pcProfCfg, Directory.GetDirectories(pcRoot).Select(Path.GetFileName), "PC") : null;
            plan.Notes.Add(hasPc ? "PC XUID " + PcProfileUsed + "  \u21C4  PS5 XUID " + Ps5ProfileUsed : "PS5 profile " + Ps5ProfileUsed);
            string pcProf = hasPc ? Path.Combine(pcRoot, PcProfileUsed) : null, psProf = psRoot + "/" + Ps5ProfileUsed;

            // slot -> (has data folder, has header) per side
            var keys = new SortedDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);   // key -> [title, type, slot]
            Action<string, string, string> add = (t, ty, sl) => { var k = t.ToUpperInvariant() + "|" + ty + "|" + sl; if (!keys.ContainsKey(k)) keys[k] = new[] { t, ty, sl }; };
            var psHasData = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var pcHasData = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var psTitles = ftp.ListDir(psProf) ?? new List<RemoteEntry>();
            foreach (var t in psTitles.Where(x => x.IsDir && Hex.Id8.IsMatch(x.Name)))
            {
                if (ProfileTitles.Contains(t.Name)) continue;
                var types = ftp.ListDir(psProf + "/" + t.Name) ?? new List<RemoteEntry>();
                foreach (var ty in types.Where(x => x.IsDir && x.Name == "00000001"))
                    foreach (var sl in (ftp.ListDir(psProf + "/" + t.Name + "/" + ty.Name) ?? new List<RemoteEntry>()).Where(x => x.IsDir))
                    { add(t.Name, ty.Name, sl.Name); psHasData.Add(t.Name + "|" + sl.Name); }
                foreach (var h in (ftp.ListDir(psProf + "/" + t.Name + "/Headers/00000001") ?? new List<RemoteEntry>()).Where(x => !x.IsDir && x.Name.EndsWith(".header", StringComparison.OrdinalIgnoreCase)))
                    add(t.Name, "00000001", h.Name.Substring(0, h.Name.Length - 7));
            }
            if (hasPc && Directory.Exists(pcProf))
            {
                foreach (var td in Directory.GetDirectories(pcProf))
                {
                    var t = Path.GetFileName(td);
                    if (!Hex.Id8.IsMatch(t) || ProfileTitles.Contains(t)) continue;
                    var sd = Path.Combine(td, "00000001");
                    if (Directory.Exists(sd)) foreach (var sl in Directory.GetDirectories(sd)) { add(t, "00000001", Path.GetFileName(sl)); pcHasData.Add(t + "|" + Path.GetFileName(sl)); }
                    var hd = Path.Combine(td, "Headers", "00000001");
                    if (Directory.Exists(hd)) foreach (var h in Directory.GetFiles(hd, "*.header")) add(t, "00000001", Path.GetFileNameWithoutExtension(h));
                }
            }

            var res = new List<SlotUnit>();
            foreach (var kv in keys)
            {
                string t = kv.Value[0], ty = kv.Value[1], sl = kv.Value[2];
                var u = new SlotUnit { Key = id + "|" + t.ToUpperInvariant() + "|" + sl, Group = t.ToUpperInvariant(), Slot = sl };
                u.Parts.Add(new SlotPart { Name = "data", PcDir = hasPc ? Path.Combine(pcProf, t, ty, sl) : null, Ps5Dir = psProf + "/" + t + "/" + ty + "/" + sl });
                u.Parts.Add(new SlotPart { Name = "header", PcDir = hasPc ? Path.Combine(pcProf, t, "Headers", ty) : null, Ps5Dir = psProf + "/" + t + "/Headers/" + ty, FileOnly = sl + ".header" });
                bool anyData = psHasData.Contains(t + "|" + sl) || pcHasData.Contains(t + "|" + sl);
                if (!anyData) { u.Skip = true; u.Reason = "header without save data (orphan): skipped"; }
                // display name from the header
                try
                {
                    byte[] h = null;
                    var lp = hasPc ? Path.Combine(pcProf, t, "Headers", ty, sl + ".header") : null;
                    if (lp != null && File.Exists(lp)) h = File.ReadAllBytes(lp);
                    else h = ftp.Download(psProf + "/" + t + "/Headers/" + ty + "/" + sl + ".header");
                    u.HeaderName = X360Header.DisplayName(h);
                }
                catch { }
                u.Display = t.ToUpperInvariant() + " \u00B7 " + (u.HeaderName ?? sl);
                res.Add(u);
            }
            if (res.Count == 0) plan.Notes.Add(Lang.T("No save slots found for the selected profiles."));
            return res;
        }

        static string Pick(string configured, IEnumerable<string> dirs, string side)
        {
            var ids = dirs.Where(d => Hex.Id16.IsMatch(d) && !Hex.AllZero(d)).ToList();
            if (!string.IsNullOrEmpty(configured)) return ids.FirstOrDefault(x => x.Equals(configured.Trim(), StringComparison.OrdinalIgnoreCase)) ?? configured.Trim().ToUpperInvariant();
            if (ids.Count == 1) return ids[0];
            if (ids.Count == 0) throw new InvalidOperationException(Lang.T("No Xbox 360 profile (XUID) folder found on the") + " " + side + ".");
            throw new InvalidOperationException(Lang.T("More than one Xbox 360 profile on the") + " " + side + ": " + string.Join(", ", ids) + ". " + Lang.T("Choose one in the Paths panel of the Xbox 360 section."));
        }

        static bool IsHeader(SlotFile f) { return f.Part.Name == "header"; }

        public byte[] Canonical(SlotFile f, byte[] data) { return IsHeader(f) ? X360Header.Blank(data) : data; }

        public byte[] ForDestination(SlotFile f, byte[] data, Dir dir)
        {
            if (!rewrite || !IsHeader(f) || !hasPc) return data;
            return dir == Dir.ToPs5 ? X360Header.WithProfile(data, PcProfileUsed, Ps5ProfileUsed) : X360Header.WithProfile(data, Ps5ProfileUsed, PcProfileUsed);
        }
    }

    // ------------------------------------------------------------------ user-defined recomp entries
    class RecompProvider : ISlotProvider
    {
        public readonly RecompEntry R;
        X360Provider xbox;
        public bool IsXboxStyle { get { return xbox != null; } }
        public RecompProvider(RecompEntry r) { R = r; }
        public string Id { get { return "recomp-" + R.Id; } }
        public string Title { get { return R.Name; } }
        public bool HasPc { get { return R.SyncEnabled && !string.IsNullOrEmpty(R.PcPath); } }
        public List<string> Excludes { get { return R.Excludes; } }
        public List<string> Includes { get { return R.Includes; } }
        public string PsRoot { get { return "/" + (R.Ps5Path ?? "").Replace('\\', '/').Trim('/'); } }

        // xbox-style layout: <16 hex profile>/<8 hex title>/Headers
        public static bool LooksXbox(FtpClient ftp, string root)
        {
            var top = ftp.ListDir(root);
            if (top == null) return false;
            foreach (var p in top.Where(x => x.IsDir && Hex.Id16.IsMatch(x.Name)))
            {
                var ts = ftp.ListDir(root + "/" + p.Name) ?? new List<RemoteEntry>();
                foreach (var t in ts.Where(x => x.IsDir && Hex.Id8.IsMatch(x.Name)))
                {
                    var inner = ftp.ListDir(root + "/" + p.Name + "/" + t.Name) ?? new List<RemoteEntry>();
                    if (inner.Any(x => x.IsDir && x.Name.Equals("Headers", StringComparison.OrdinalIgnoreCase))) return true;
                }
            }
            return false;
        }

        public List<SlotUnit> Discover(FtpClient ftp, SlotPlan plan)
        {
            string root = PsRoot;
            if (ftp.ListDir(root) == null) throw new InvalidOperationException(Lang.T("Save folder not found on the PS5") + ": " + root);
            bool xs = R.SlotMode == "xbox360" || (R.SlotMode == "auto" && LooksXbox(ftp, root));
            if (xs)
            {
                // same profile id on both sides: a recomp keeps its own folder layout on PC and PS5
                string prof = null;
                var top = ftp.ListDir(root).Where(x => x.IsDir && Hex.Id16.IsMatch(x.Name) && !Hex.AllZero(x.Name)).ToList();
                if (top.Count >= 1) prof = top[0].Name;
                if (top.Count > 1) plan.Notes.Add(Lang.T("More than one profile folder: using") + " " + prof);
                xbox = new X360Provider(Id, R.Name, HasPc ? R.PcPath : null, root, prof, prof, false, R.Excludes, R.Includes, HasPc);
                var units = xbox.Discover(ftp, plan);
                foreach (var u in units) u.Key = Id + "|" + u.Group + "|" + u.Slot;
                return units;
            }
            xbox = null;
            int depth = Math.Max(1, Math.Min(6, R.SlotDepth));
            var slots = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);   // rel -> isDir
            CollectRemote(ftp, root, "", depth, slots);
            if (HasPc && Directory.Exists(R.PcPath)) CollectLocal(R.PcPath, "", depth, slots);
            var res = new List<SlotUnit>();
            foreach (var kv in slots)
            {
                string rel = kv.Key;
                int sl = rel.LastIndexOf('/');
                string parent = sl < 0 ? "" : rel.Substring(0, sl), name = sl < 0 ? rel : rel.Substring(sl + 1);
                var u = new SlotUnit { Key = Id + "|" + rel, Group = parent, Slot = rel, Display = rel };
                if (kv.Value) u.Parts.Add(new SlotPart { Name = "slot", Ps5Dir = root + "/" + rel, PcDir = HasPc ? Path.Combine(R.PcPath, rel.Replace('/', Path.DirectorySeparatorChar)) : null });
                else u.Parts.Add(new SlotPart { Name = "slot", Ps5Dir = parent.Length == 0 ? root : root + "/" + parent, PcDir = HasPc ? Path.Combine(R.PcPath, parent.Replace('/', Path.DirectorySeparatorChar)) : null, FileOnly = name });
                res.Add(u);
            }
            if (res.Count == 0) plan.Notes.Add(Lang.T("No save slots found."));
            return res;
        }

        void CollectRemote(FtpClient ftp, string abs, string rel, int depth, SortedDictionary<string, bool> outp)
        {
            var l = ftp.ListDir(abs);
            if (l == null) return;
            foreach (var e in l)
            {
                string r = rel.Length == 0 ? e.Name : rel + "/" + e.Name;
                if (Glob.AnyPath(R.Excludes ?? new List<string>(), r)) continue;
                if (depth <= 1 || !e.IsDir) outp[r] = e.IsDir;
                else CollectRemote(ftp, abs + "/" + e.Name, r, depth - 1, outp);
            }
        }

        void CollectLocal(string abs, string rel, int depth, SortedDictionary<string, bool> outp)
        {
            if (!Directory.Exists(abs)) return;
            foreach (var d in Directory.GetDirectories(abs))
            {
                string r = rel.Length == 0 ? Path.GetFileName(d) : rel + "/" + Path.GetFileName(d);
                if (Glob.AnyPath(R.Excludes ?? new List<string>(), r)) continue;
                if (depth <= 1) outp[r] = true; else CollectLocal(d, r, depth - 1, outp);
            }
            foreach (var f in Directory.GetFiles(abs))
            {
                string r = rel.Length == 0 ? Path.GetFileName(f) : rel + "/" + Path.GetFileName(f);
                if (Glob.AnyPath(R.Excludes ?? new List<string>(), r)) continue;
                outp[r] = false;
            }
        }

        public byte[] Canonical(SlotFile f, byte[] data) { return xbox != null ? xbox.Canonical(f, data) : data; }
        public byte[] ForDestination(SlotFile f, byte[] data, Dir dir) { return data; }

        public string LabelFor(SlotUnit u)
        {
            string l;
            if (R.SlotLabels != null && R.SlotLabels.TryGetValue(u.Key, out l) && !string.IsNullOrEmpty(l)) return l;
            return u.HeaderName ?? u.Slot;
        }
    }
}
