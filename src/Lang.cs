// UI language: English (default), Italiano, Français, Español.
// Chosen in Settings > Advanced (saved as Ui.Language) or forced with --lang en|it|fr|es.
// Translations live in lang.tsv (embedded resource): one line per English source string,
// columns: en <TAB> it <TAB> fr <TAB> es ("\n" = new line, "\t" = tab). Missing cells fall back to English.
// Controls (buttons, labels, cards, banners, dialogs, nav) pass their text through Lang.T, so any
// English string that appears in lang.tsv is translated automatically.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace RetroSync
{
    static class Lang
    {
        public static readonly string[] Codes = { "en", "it", "fr", "es" };
        public static readonly string[] Names = { "English", "Italiano", "Fran\u00E7ais", "Espa\u00F1ol" };

        public static string Code = "en";
        public static string Forced;   // set by --lang; wins over settings

        public static string Normalize(string c)
        {
            c = (c ?? "").Trim().ToLowerInvariant();
            if (c.StartsWith("it")) return "it";
            if (c.StartsWith("fr")) return "fr";
            if (c.StartsWith("es") || c.StartsWith("sp")) return "es";
            return "en";
        }

        public static int IndexOf(string code) { code = Normalize(code); return Math.Max(0, Array.IndexOf(Codes, code)); }

        public static void Apply(AppSettings s)
        {
            if (!string.IsNullOrEmpty(Forced)) { Code = Normalize(Forced); return; }
            Code = Normalize(s != null && s.Ui != null ? s.Ui.Language : "en");
        }

        public static bool IsIt { get { return Code == "it"; } }
        public static bool IsEn { get { return Code == "en"; } }

        // Translate an English UI string. Unknown strings (and strings already translated) are returned unchanged.
        public static string T(string en)
        {
            if (en == null || IsEn) return en;
            string v;
            var m = Table(Code);
            if (m != null && m.TryGetValue(en, out v) && v.Length > 0) return v;
            // tolerate trailing ellipsis / colon variants
            return en;
        }

        // Older call sites carry the Italian text inline. Italian uses it directly; French / Spanish
        // look the English text up in lang.tsv.
        public static string T(string en, string it)
        {
            if (Code == "it") { string v; var m = Table("it"); return (it != null && it.Length > 0) ? it : (m != null && m.TryGetValue(en, out v) && v.Length > 0 ? v : en); }
            return T(en);
        }

        // string.Format on the translated pattern, e.g. Lang.F("{0} save(s) to sync", n)
        public static string F(string en, params object[] args)
        {
            try { return string.Format(T(en), args); } catch (FormatException) { return string.Format(en, args); }
        }

        // ------------------------------------------------------------------ tables
        static Dictionary<string, Dictionary<string, string>> tables;
        static readonly object gate = new object();

        static Dictionary<string, string> Table(string code)
        {
            lock (gate)
            {
                if (tables == null) tables = Load();
                Dictionary<string, string> m;
                return tables.TryGetValue(code, out m) ? m : null;
            }
        }

        public static int Count(string code) { var m = Table(code); return m == null ? 0 : m.Count; }

        static string Unescape(string s) { return s.Replace("\\n", "\n").Replace("\\t", "\t"); }

        static Dictionary<string, Dictionary<string, string>> Load()
        {
            var res = new Dictionary<string, Dictionary<string, string>>();
            foreach (var c in Codes) res[c] = new Dictionary<string, string>(StringComparer.Ordinal);
            string text = null;
            try
            {
                // a lang.tsv next to the exe wins (lets translators test without rebuilding)
                string side = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lang.tsv");
                if (File.Exists(side)) text = File.ReadAllText(side, Encoding.UTF8);
                else
                {
                    using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("lang.tsv"))
                        if (st != null) using (var r = new StreamReader(st, Encoding.UTF8)) text = r.ReadToEnd();
                }
            }
            catch { }
            if (text == null) return res;
            LoadInto(res, text);
            return res;
        }

        public static void LoadInto(Dictionary<string, Dictionary<string, string>> res, string text)
        {
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length < 2) continue;
                string en = Unescape(p[0]);
                for (int i = 1; i < p.Length && i < Codes.Length; i++)
                {
                    if (p[i].Length == 0) continue;
                    var m = res[Codes[i]];
                    if (!m.ContainsKey(en)) m[en] = Unescape(p[i]);
                }
            }
        }

        // For tests: load a table from text instead of the resource.
        public static void LoadForTests(string text)
        {
            lock (gate)
            {
                tables = new Dictionary<string, Dictionary<string, string>>();
                foreach (var c in Codes) tables[c] = new Dictionary<string, string>(StringComparer.Ordinal);
                LoadInto(tables, text);
            }
        }
    }

    // Wording shared by every sync engine, so the preview reasons read the same everywhere.
    static class Reasons
    {
        public const string Identical = "identical";
        public const string OnlyPc = "only on the PC: will be copied to the PS5";
        public const string OnlyPs5 = "only on the PS5: will be copied to the PC";
        public const string DeletedOnPs5 = "deleted on the PS5 since the last sync (not copied again)";
        public const string DeletedOnPc = "deleted on the PC since the last sync (not copied again)";
        public const string ChangedPc = "changed on the PC since the last sync";
        public const string ChangedPs5 = "changed on the PS5 since the last sync";
        public const string NeitherChanged = "different, but neither side changed since the last sync";
        public const string FirstNewerPc = "first sync: the PC copy is newer";
        public const string FirstNewerPs5 = "first sync: the PS5 copy is newer";
        public const string FirstSameTime = "first sync: same date on both sides, choose the direction";
        public const string BothNewerPc = "changed on both sides: the PC copy is newer";
        public const string BothNewerPs5 = "changed on both sides: the PS5 copy is newer";
        public const string BothSameTime = "changed on both sides at the same time: choose the direction";

        public static string Conflict(bool firstSync, Dir newer)
        {
            if (firstSync) return newer == Dir.ToPs5 ? FirstNewerPc : newer == Dir.ToPc ? FirstNewerPs5 : FirstSameTime;
            return newer == Dir.ToPs5 ? BothNewerPc : newer == Dir.ToPc ? BothNewerPs5 : BothSameTime;
        }
    }
}
