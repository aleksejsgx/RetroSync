using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace RetroSync
{
    static class RetroSync30Tests
    {
        static int pass, fail;

        static void Check(string name, bool cond, string detail = "")
        {
            if (cond) { pass++; Console.WriteLine("PASS  " + name); }
            else { fail++; Console.WriteLine("FAIL  " + name + (detail.Length > 0 ? " : " + detail : "")); }
        }

        static void TestSizeFormatter()
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Check("Size: 0 B", Util.Size(0) == "0 B", Util.Size(0));
            Check("Size: negative clamped", Util.Size(-5) == "0 B", Util.Size(-5));
            Check("Size: 512 B", Util.Size(512) == "512 B", Util.Size(512));
            Check("Size: 1.5 KB", Util.Size(1536) == "1.5 KB", Util.Size(1536));
            Check("Size: 12.5 MB", Util.Size((long)(12.5 * 1048576)) == "12.5 MB", Util.Size((long)(12.5 * 1048576)));
            Check("Size: 2.50 GB", Util.Size((long)(2.5 * 1073741824L)) == "2.50 GB", Util.Size((long)(2.5 * 1073741824L)));
            long tb203 = (long)(2.03 * 1099511627776L);
            Check("Size: 2.03 TB", Util.Size(tb203) == "2.03 TB", Util.Size(tb203));
        }

        static void TestUpdater()
        {
            Check("Version: 3.0.1 > 3.0.0", UpdateCheck.IsNewer("v3.0.1", "3.0.0"));
            Check("Version: 3.1.0 > 3.0.0", UpdateCheck.IsNewer("v3.1.0", "3.0.0"));
            Check("Version: 4.0 > 3.0.0", UpdateCheck.IsNewer("4.0", "3.0.0"));
            Check("Version: 3.0.0 == 3.0.0", !UpdateCheck.IsNewer("v3.0.0", "3.0.0"));
            Check("Version: 2.6.1 < 3.0.0", !UpdateCheck.IsNewer("v2.6.1", "3.0.0"));
            Check("Version: empty", !UpdateCheck.IsNewer("", "3.0.0"));

            string json = "{"
                + "\"tag_name\":\"v3.1.0\","
                + "\"name\":\"RetroSync 3.1.0\","
                + "\"html_url\":\"https://github.com/aleksejsgx/RetroSync/releases/tag/v3.1.0\","
                + "\"body\":\"- New UI\\n- Auto-updater\","
                + "\"draft\":false,"
                + "\"prerelease\":false,"
                + "\"assets\":["
                + "{\"name\":\"RetroSync-3.1.0-linux.tar.gz\",\"browser_download_url\":\"https://example.com/linux.tar.gz\",\"size\":123456},"
                + "{\"name\":\"RetroSync-3.1.0-win.zip\",\"browser_download_url\":\"https://example.com/win.zip\",\"size\":234567},"
                + "{\"name\":\"RetroSync-3.1.0-Setup.exe\",\"browser_download_url\":\"https://example.com/setup.exe\",\"size\":345678},"
                + "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://example.com/SHA256SUMS.txt\",\"size\":256}"
                + "]}";

            var win = UpdateCheck.ParseReleaseJson(json, "3.0.0", true);
            Check("ParseReleaseJson Win: Newer", win.Newer);
            Check("ParseReleaseJson Win: prefers Setup.exe", win.Asset != null && win.Asset.Name == "RetroSync-3.1.0-Setup.exe", win.Asset == null ? "null" : win.Asset.Name);
            Check("ParseReleaseJson Win: SHA256SUMS", win.Sha256SumsUrl == "https://example.com/SHA256SUMS.txt");

            var lin = UpdateCheck.ParseReleaseJson(json, "3.0.0", false);
            Check("ParseReleaseJson Linux: picks linux.tar.gz", lin.Asset != null && lin.Asset.Name == "RetroSync-3.1.0-linux.tar.gz", lin.Asset == null ? "null" : lin.Asset.Name);

            string preJson = json.Replace("\"prerelease\":false", "\"prerelease\":true");
            var pre = UpdateCheck.ParseReleaseJson(preJson, "3.0.0", true);
            Check("ParseReleaseJson: ignores prerelease", !pre.Newer);

            string draftJson = json.Replace("\"draft\":false", "\"draft\":true");
            var dr = UpdateCheck.ParseReleaseJson(draftJson, "3.0.0", true);
            Check("ParseReleaseJson: ignores draft", !dr.Newer);

            string sums = "# RetroSync checksums\n"
                + "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  RetroSync-3.1.0-win.zip\n"
                + "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb *dist/RetroSync-3.1.0-Setup.exe\n";
            Check("ParseSha256Sums: exact match", UpdateCheck.ParseSha256Sums(sums, "RetroSync-3.1.0-win.zip") == new string('a', 64));
            Check("ParseSha256Sums: basename + star match", UpdateCheck.ParseSha256Sums(sums, "RetroSync-3.1.0-Setup.exe") == new string('b', 64));
            Check("ParseSha256Sums: missing returns null", UpdateCheck.ParseSha256Sums(sums, "nonexistent.zip") == null);
        }

        static void TestLocalization()
        {
            var s = new AppSettings();
            s.Ui.Language = "it"; Lang.Apply(s);
            Check("Lang IT: {0} of {1}", Lang.F("{0} of {1}", "2.03 TB", "3.64 TB") == "2.03 TB di 3.64 TB", Lang.F("{0} of {1}", "2.03 TB", "3.64 TB"));
            Check("Lang IT: Paths", Lang.T("Paths") == "Percorsi", Lang.T("Paths"));
            Check("Lang IT: Show", Lang.T("Show") == "Mostra", Lang.T("Show"));
            Check("Lang IT: Download and install", Lang.T("Download and install") == "Scarica e installa", Lang.T("Download and install"));
            Check("Lang IT: Close (X) to tray", Lang.T("Close (X) to the notification area (tray icon)") == "Chiudi (X) nell'area di notifica (icona)", Lang.T("Close (X) to the notification area (tray icon)"));
            Check("Lang IT: Platforms", Lang.T("Platforms") == "Piattaforme", Lang.T("Platforms"));

            s.Ui.Language = "fr"; Lang.Apply(s);
            Check("Lang FR: {0} of {1}", Lang.F("{0} of {1}", "1 GB", "2 GB") == "1 GB sur 2 GB", Lang.F("{0} of {1}", "1 GB", "2 GB"));
            s.Ui.Language = "es"; Lang.Apply(s);
            Check("Lang ES: {0} of {1}", Lang.F("{0} of {1}", "1 GB", "2 GB") == "1 GB de 2 GB", Lang.F("{0} of {1}", "1 GB", "2 GB"));
            s.Ui.Language = "en"; Lang.Apply(s);
            Check("Lang EN: version is 3.0.0", Program.Version == "3.0.0", Program.Version);
        }

        static bool Overlaps(Control a, Control b)
        {
            return a.Bounds.IntersectsWith(b.Bounds);
        }

        static void TestToolbarWrapNoOverlap()
        {
            var s = new AppSettings();
            s.Ui.Language = "it"; Lang.Apply(s);

            // Recomp left panel (240px) with IT buttons: Aggiungi, Modifica, Rimuovi
            var add = new DarkButton("Add", BtnKind.Primary, Ico.Check, true);
            var edit = new DarkButton("Edit", BtnKind.Normal, Ico.Gear, true);
            var rem = new DarkButton("Remove", BtnKind.Ghost, Ico.Close, true);
            Ui.LayoutWrap(0, 0, 240, 6, 6, add, edit, rem);
            bool leftOverlap = Overlaps(add, edit) || Overlaps(add, rem) || Overlaps(edit, rem);
            bool leftBounds = add.Right <= 240 && edit.Right <= 240 && rem.Right <= 240;
            Check("LayoutWrap IT Recomp left: no overlap", !leftOverlap);
            Check("LayoutWrap IT Recomp left: fits within 240px", leftBounds);

            // Recomp right panel at minimum window width (1120 - 224 - 56 - 256 = 584px)
            var rf = new DarkButton("Refresh slots", BtnKind.Normal, Ico.Search, true);
            var rn = new DarkButton("Rename slot", BtnKind.Normal, null, true);
            var bs = new DarkButton("Back up checked slots", BtnKind.Normal, Ico.Archive, true);
            var bg = new DarkButton("Back up whole game", BtnKind.Primary, Ico.Archive, true);
            var ob = new DarkButton("Open backups", BtnKind.Normal, Ico.Folder, true);
            var all = new Control[] { rf, rn, bs, bg, ob };
            Ui.LayoutToolbar(256, 0, 584, 6, 6, new Control[] { rf, rn, bs, bg }, new Control[] { ob });
            bool rightOverlap = false;
            for (int i = 0; i < all.Length; i++)
                for (int j = i + 1; j < all.Length; j++)
                    if (Overlaps(all[i], all[j])) rightOverlap = true;
            Check("LayoutToolbar IT Recomp right (min window): no overlap", !rightOverlap);
        }

        public static int Main()
        {
            TestSizeFormatter();
            TestUpdater();
            TestLocalization();
            TestToolbarWrapNoOverlap();
            Console.WriteLine("RetroSync 3.0 tests: " + pass + " passed, " + fail + " failed");
            return fail == 0 ? 0 : 1;
        }
    }
}
