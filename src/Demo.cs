using System;
using System.Collections.Generic;
using System.Linq;

// "--demo": fills the UI with sample data for screenshots. Nothing is read from or written to the PS5,
// RetroArch or the settings file while it is active (Apply/backup/wake buttons only show a notice).
namespace RetroSync
{
    static class Demo
    {
        public static bool On;
        public static bool SimulatePs5;   // Settings › debug options › "Simulate PS5 online": UI behaves as if the PS5 were online, sample data, nothing touches the PS5 or files

        // Sample/offline-safe behaviour: --demo screenshots, or the debug "Simulate PS5 online" toggle.
        public static bool Sample { get { return On || SimulatePs5; } }
        // Title used by the "nothing is written" notices.
        public static string NoticeTitle { get { return On ? "Demo" : Lang.T("Simulation"); } }
        public static string NoticeText(string demoText) { return On ? demoText : Lang.T("Simulation mode (debug option): nothing is read from or written to the PS5 or your files."); }
        public static bool UpdatePreview;
        public static bool OpenUpdateDialog;   // --demo-update-dialog: also opens the simulated UpdateDialog (screenshots)   // --demo-update: simulated newer release (3.1.0) for previewing the update badge and dialog

        public static void PrepareSettings(AppSettings s)
        {
            s.PcRetroArchRoot = @"C:\Games\RetroArch";
            s.FtpHost = "192.168.1.50"; s.FtpPort = 2121;
            s.Ps5RetroArchRoot = "/data/homebrew/RetroArch";
            s.Ps2.LocalDir = @"C:\Games\PCSX2\memcards";
            s.Wake.Credential = "1234567890123"; s.Wake.Nickname = "PS5-DEMO"; s.Wake.Mac = "demo"; s.Wake.PairedOn = "18/10/2026 22:40";
            s.Wake.AccountId = "1234567890123456789";
            s.Ui.StatusPollSeconds = 20;
            s.BackupRoot = @"C:\RetroSync\backups";
            s.Dolphin.PcUserDir = @"C:\Games\Dolphin\User"; s.Dolphin.Ps5UserDir = "/data/porpoise/saves/User";
            s.Ps2.PcEmuDir = @"C:\Games\PCSX2"; s.Ps2.Ps5EmuDir = "/data/PCSX2";
            s.Eden.PcSaveRoot = @"C:\Games\Eden\user\nand\user\save\0000000000000000";
            s.Eden.PcProfile = "A1B2C3D4E5F60718293A4B5C6D7E8F90"; s.Eden.Ps5Profile = "1F2E3D4C5B6A79880716253443526170";
            s.Xbox360.PcContentRoot = @"C:\Games\Xenia\content";
            s.Xbox360.PcProfile = "E000111122223333"; s.Xbox360.Ps5Profile = "E0004444555566AA";
            s.Recomp.Entries = new List<RecompEntry>
            {
                new RecompEntry { Id = "demosr", Name = "Saints Row: ReInstated", IconFile = "demo-sr.png", Ps5Path = "/mnt/usb0/homebrew/PPSA54107/saves", SlotMode = "xbox360",
                    SlotLabels = new Dictionary<string, string> { { "demosr|545107D1|SR1S0002", "Before the final mission" } } },
                new RecompEntry { Id = "demorc", Name = "Sample recomp game", IconFile = "demo-rc.png", Ps5Path = "/data/homebrew/PPSA00000/saves", PcPath = @"C:\Games\SampleRecomp\saves", SlotMode = "folders", SyncEnabled = true },
            };
        }

        static SlotUnit U(string key, string display, string group, string slot, string header, Dir dir, string reason, double? pcH, double? psH, long size, bool conflict = false, bool identical = false, bool skip = false)
        {
            var u = new SlotUnit
            {
                Key = key, Display = display, Group = group, Slot = slot, HeaderName = header, Direction = dir, Reason = reason, Conflict = conflict, Identical = identical, Skip = skip,
                PcExists = pcH.HasValue, Ps5Exists = psH.HasValue,
                PcMtime = pcH.HasValue ? Ago(pcH.Value) : (DateTime?)null, Ps5Mtime = psH.HasValue ? Ago(psH.Value) : (DateTime?)null,
                PcSize = pcH.HasValue ? size : 0, Ps5Size = psH.HasValue ? size : 0
            };
            u.Selected = dir != Dir.None && !skip && !conflict;
            return u;
        }

        // Sample plans for the Switch and Xbox 360 pages (--demo).
        public static SlotPlan SlotPlan(string page)
        {
            var plan = new SlotPlan { DryRun = true };
            if (page == "eden")
            {
                plan.Units.Add(U("eden|0100152000022000", "Mario Kart 8 Deluxe  (0100152000022000)", "0100152000022000", "0100152000022000", null, Dir.ToPs5, Reasons.OnlyPc, 3, null, 80736));
                plan.Units.Add(U("eden|01007EF00011E000", "The Legend of Zelda: Breath of the Wild  (01007EF00011E000)", "01007EF00011E000", "01007EF00011E000", null, Dir.ToPs5, Reasons.ChangedPc, 5, 30, 6299784));
                plan.Units.Add(U("eden|01006A800016E000", "Super Smash Bros. Ultimate  (01006A800016E000)", "01006A800016E000", "01006A800016E000", null, Dir.ToPc, Reasons.FirstNewerPs5, 80, 20, 8262840));
                plan.Units.Add(U("eden|01006BB00C6F0000", "The Legend of Zelda: Link's Awakening  (01006BB00C6F0000)", "01006BB00C6F0000", "01006BB00C6F0000", null, Dir.ToPs5, Reasons.OnlyPc, 40, null, 214464));
                plan.Units.Add(U("eden|0100000000010000", "Super Mario Odyssey  (0100000000010000)", "0100000000010000", "0100000000010000", null, Dir.None, Reasons.Identical, 90, 90, 2194304, identical: true));
            }
            else
            {
                plan.Units.Add(U("x360|4D5307D2|SLOT0001", "4D5307D2 \u00B7 Kameo", "4D5307D2", "SLOT0001", "Kameo", Dir.ToPs5, Reasons.OnlyPc, 26, null, 9273));
                plan.Units.Add(U("x360|545107D1|SR1S0002", "545107D1 \u00B7 Chapter 4 11.26.26 04:55:21", "545107D1", "SR1S0002", "Chapter 4 11.26.26 04:55:21", Dir.ToPc, Reasons.OnlyPs5, null, 8, 74752));
                plan.Units.Add(U("x360|545107D1|SR1S0003", "545107D1 \u00B7 Chapter 2 11.26.26 04:32:07", "545107D1", "SR1S0003", "Chapter 2 11.26.26 04:32:07", Dir.None, "header without save data (orphan): skipped", null, null, 0, skip: true));
                plan.Units.Add(U("x360|5454082B|RDR2SAVE0", "5454082B \u00B7 RDR2SAVE0.SAV", "5454082B", "RDR2SAVE0", null, Dir.ToPs5, Reasons.OnlyPc, 700, null, 74951));
                plan.Units.Add(U("x360|4D5307F1|SLOT0001", "4D5307F1 \u00B7 Adventure 1", "4D5307F1", "SLOT0001", "Adventure 1", Dir.None, Reasons.Identical, 300, 300, 167900, identical: true));
            }
            return plan;
        }

        // Sample plan for the Dolphin page (debug "Simulate PS5 online").
        public static DolphinPlan DolphinPlan()
        {
            var plan = new DolphinPlan { DryRun = true };
            Action<string, string, Dir, string, double?, double?, long, bool, bool> add = (key, display, dir, reason, pcH, psH, size, conflict, identical) =>
            {
                var it = new DolphinItem { Key = key, Display = display, Kind = "gc", Direction = dir, Reason = reason, Conflict = conflict, Identical = identical,
                    PcExists = pcH.HasValue, Ps5Exists = psH.HasValue,
                    PcMtime = pcH.HasValue ? Ago(pcH.Value) : (DateTime?)null, Ps5Mtime = psH.HasValue ? Ago(psH.Value) : (DateTime?)null,
                    PcSize = pcH.HasValue ? size : 0, Ps5Size = psH.HasValue ? size : 0 };
                it.Selected = dir != Dir.None && !conflict;
                plan.Items.Add(it);
            };
            add("gc|GZLE01", "GZLE01 \u00B7 The Legend of Zelda: The Wind Waker", Dir.ToPs5, Reasons.ChangedPc, 4, 50, 131072, false, false);
            add("gc|GM4E01", "GM4E01 \u00B7 Metroid Prime", Dir.ToPc, Reasons.ChangedPs5, 60, 6, 65536, false, false);
            add("gc|GALE01", "GALE01 \u00B7 Super Smash Bros. Melee", Dir.ToPs5, Reasons.OnlyPc, 20, null, 98304, false, false);
            add("gc|GXXE01", "GXXE01 \u00B7 Mario Kart: Double Dash!!", Dir.None, Reasons.Identical, 120, 120, 147456, false, true);
            return plan;
        }

        // Sample slots for the Recomp page (--demo).
        public static SlotPlan RecompPlan(RecompEntry r, bool sync)
        {
            var plan = new SlotPlan { DryRun = true };
            if (r.Id == "demosr")
            {
                plan.Units.Add(U("demosr|545107D1|SR1S0002", "545107D1 \u00B7 Chapter 4 11.26.26 04:55:21", "545107D1", "SR1S0002", "Chapter 4 11.26.26 04:55:21", Dir.None, "backup only (no PC folder)", null, 8, 74752));
                plan.Units.Add(U("demosr|545107D1|SR1S0004", "545107D1 \u00B7 Rigging the Deck 12.02.26 19:15:59", "545107D1", "SR1S0004", "Rigging the Deck 12.02.26 19:15:59", Dir.None, "backup only (no PC folder)", null, 14, 41288));
                plan.Units.Add(U("demosr|545107D1|SR1S0001", "545107D1 \u00B7 Chapter 1 11.25.26 21:02:40", "545107D1", "SR1S0001", "Chapter 1 11.25.26 21:02:40", Dir.None, "backup only (no PC folder)", null, 160, 37120));
                plan.Units.Add(U("demosr|545107D1|SR1S0003", "545107D1 \u00B7 Chapter 2 11.26.26 04:32:07", "545107D1", "SR1S0003", "Chapter 2 11.26.26 04:32:07", Dir.None, "header without save data (orphan): skipped", null, null, 0, skip: true));
            }
            else
            {
                plan.Units.Add(U("demorc|slot1", "slot1", "", "slot1", null, Dir.ToPs5, Reasons.ChangedPc, 2, 40, 52224));
                plan.Units.Add(U("demorc|slot2", "slot2", "", "slot2", null, Dir.ToPc, Reasons.ChangedPs5, 70, 6, 52224));
                plan.Units.Add(U("demorc|slot3", "slot3", "", "slot3", null, Dir.None, Reasons.Identical, 90, 90, 52224, identical: true));
            }
            return plan;
        }

        static DateTime Ago(double hours) { return DateTime.UtcNow.AddHours(-hours); }
        static string Sha(int seed) { var r = new Random(seed); var b = new byte[32]; r.NextBytes(b); return BitConverter.ToString(b).Replace("-", ""); }

        public static void Apply(MainWindow w)
        {
            w.MachineName = "DESKTOP-DEMO";
            w.Status = new Ps5State
            {
                Power = Ps5Power.FtpOnline, LatencyMs = 4,
                Ddp = new DdpStatus { Code = 200, StatusText = "Ok", HostName = "PS5-DEMO", HostType = "PS5", SystemVersion = "04030000" }
            };
            var now = DateTime.Now;
            ActivityLog.ReplaceForDemo(new List<ActivityEntry>
            {
                new ActivityEntry { When = now.Date.AddHours(5).AddMinutes(20).Ticks, Kind = "Backup", Title = "Recomp \u00B7 Saints Row: ReInstated", Detail = "20261205-051500 game.zip", Status = "ok", Files = 4 },
                new ActivityEntry { When = now.Date.AddHours(5).AddMinutes(12).Ticks, Kind = "Switch \u00B7 Eden", Title = "Switch \u00B7 Eden", Detail = "4 slot", Status = "ok", ToPs5 = 2, ToPc = 2, Files = 4 },
                new ActivityEntry { When = now.Date.AddHours(5).AddMinutes(8).Ticks, Kind = "Xbox 360", Title = "Xbox 360", Detail = "Preview \u00B7 dry-run, 3 slots", Status = "dry" },
                new ActivityEntry { When = now.Date.AddHours(5).AddMinutes(2).Ticks, Kind = "Saves", Title = "Sync Saves", Detail = "12 files \u00B7 Star Fox 64, Rayman 2 and others", Status = "ok", ToPs5 = 9, ToPc = 3, Files = 12, Bytes = 3565158 },
                new ActivityEntry { When = now.Date.AddHours(4).AddMinutes(58).Ticks, Kind = "RetroArch", Title = "Preview", Detail = "Sync RetroArch \u00B7 dry-run, 7 differences", Status = "dry" },
                new ActivityEntry { When = now.Date.AddDays(-1).AddHours(21).AddMinutes(40).Ticks, Kind = "PS2", Title = "Memory card PS2", Detail = "2 save PC \u2192 PS5 (mymc)", Status = "ok" },
                new ActivityEntry { When = now.Date.AddDays(-1).AddHours(21).AddMinutes(31).Ticks, Kind = "Wake", Title = "Wake PS5", Detail = "PS5 awake, FTP up after 41 s", Status = "ok" },
                new ActivityEntry { When = now.Date.AddDays(-3).AddHours(22).AddMinutes(14).Ticks, Kind = "Backup", Title = "Full PS5 mirror", Detail = "41.2 GB \u00B7 18,904 files, 312 copied", Status = "ok", Files = 312, Bytes = 1288490188 },
                new ActivityEntry { When = now.Date.AddDays(-5).AddHours(3).Ticks, Kind = "Backup", Title = "Backup RetroArch", Detail = "312 MB \u00B7 1,204 files", Status = "ok" },
                new ActivityEntry { When = now.Date.AddDays(-10).AddHours(3).Ticks, Kind = "Backup", Title = "Full PS5 mirror", Detail = "40.8 GB \u00B7 18,611 files, 96 copied", Status = "ok" },
            });
            w.ApplyStatus();
            foreach (var l in new[]
            {
                "RetroSync 2.0 \u2014 DEMO mode: sample data, no access to PS5 or RetroArch.",
                "PS5 status: online (FTP up) \u00B7 192.168.1.50:2121 \u00B7 4 ms",
                "Remote Play: PS5-DEMO \u00B7 awake \u00B7 firmware 4.03",
            }) w.Log(l);
            w.SetDryRun(true);
            FillRetroArch(w.RetroArch, SyncScope.All);
            if (w.CurrentPage != null) w.CurrentPage.Entered();
        }

        public static void FillRetroArch(RetroArchPage page, SyncScope scope)
        {
            var items = new List<SyncItem>();
            Func<string, string, Dir, string, double?, double?, long, SyncItem> mk = (cat, rel, dir, reason, pcH, psH, size) =>
            {
                var it = new SyncItem
                {
                    Category = cat, PcRel = rel, Ps5Rel = rel, Kind = ItemKind.Raw,
                    PcFull = @"C:\Games\RetroArch\" + rel.Replace('/', '\\'),
                    Ps5Path = "/data/homebrew/RetroArch/" + rel,
                    PcExists = pcH.HasValue, Ps5Exists = psH.HasValue,
                    PcMtime = pcH.HasValue ? Ago(pcH.Value) : (DateTime?)null, Ps5Mtime = psH.HasValue ? Ago(psH.Value) : (DateTime?)null,
                    PcSize = pcH.HasValue ? size : 0, Ps5Size = psH.HasValue ? size : 0,
                    PcSha = pcH.HasValue ? Sha(rel.Length) : null, Ps5Sha = psH.HasValue ? Sha(rel.Length + 7) : null,
                    Direction = dir, Reason = reason
                };
                it.Options = dir == Dir.None ? new List<Dir> { Dir.None } : new List<Dir> { dir, Dir.None };
                it.Selected = dir != Dir.None;
                items.Add(it);
                return it;
            };
            mk("Saves", "saves/Mupen64Plus-Next/Star Fox 64 (USA).srm", Dir.ToPs5, "PC newer", 9, 70, 524288);
            mk("Saves", "saves/Mupen64Plus-Next/Rayman 2 - The Great Escape (USA).srm", Dir.ToPs5, "new on PC", 10.5, null, 32768);
            var z = mk("Saves", "saves/Snes9x/Zelda - A Link to the Past (USA).srm", Dir.ToPc, "changed on both", 36, 10.2, 8192);
            z.Conflict = true; z.Selected = false; z.Options = new List<Dir> { Dir.ToPs5, Dir.ToPc, Dir.None };
            z.Details.Add("Last sync: 12/10/2026 21:05 \u2014 both files changed since then.");
            z.Details.Add("Differing bytes: 214 (offset 0x0400\u20130x05FF)");
            mk("Saves", "saves/Mesen/Ghosts'n Goblins (USA).srm", Dir.ToPc, "PS5 newer", 190, 52, 8192);
            mk("States", "states/Mupen64Plus-Next/Star Fox 64 (USA).state1", Dir.ToPs5, "PC newer", 9.1, 69, 4404019);
            var cfg = mk("Config", "retroarch.cfg", Dir.Merge, "12 different keys", 3, 180, 98304);
            cfg.Kind = ItemKind.KeyValue; cfg.Options = new List<Dir> { Dir.Merge, Dir.ToPs5, Dir.ToPc, Dir.None };
            cfg.Ps5Path = "/data/homebrew/RetroArch/config/retroarch.cfg";
            cfg.Details.AddRange(new[]
            {
                "Shared keys in common: 812, platform/path keys ignored: 143",
                "\u2192 PS5  menu_driver: \"xmb\" \u2192 \"ozone\"",
                "\u2192 PS5  video_shader_enable: \"false\" \u2192 \"true\"",
                "\u2192 PS5  rewind_enable: \"false\" \u2192 \"true\"",
                "\u2192 PC   input_overlay_opacity: \"0.700000\" \u2192 \"0.500000\"",
                "\u2192 PC   savestate_auto_load: \"false\" \u2192 \"true\"",
            });
            var opt = mk("Config", "config/Mupen64Plus-Next/Mupen64Plus-Next.opt", Dir.ToPc, "PS5 only", null, 120, 2048);
            opt.Selected = false;
            mk("Remap", "config/remaps/Snes9x/Snes9x.rmp", Dir.ToPs5, "new on PC", 100, null, 1024);
            var ex = mk("Config", "retroarch-core-options.cfg", Dir.None, "excluded (settings)", 3, 180, 20480);
            ex.Info = true;
            var id = mk("Saves", "saves/Snes9x/Super Metroid (JU).srm", Dir.None, "identical (hash)", 260, 260, 8192);
            id.Identical = true; id.Ps5Sha = id.PcSha;
            var plan = new SyncPlan { Scope = scope };
            plan.Items.AddRange(items.Where(i => scope == SyncScope.All || ((i.Category == "Saves" || i.Category == "States") == (scope == SyncScope.Saves))));
            page.ShowPlan(null, plan, true);
        }

        public static void FillPs2(Ps2CardForm f)
        {
            var now = DateTime.Now;
            var p = new Plan
            {
                Action = Act.Merge, Title = "Per-save sync",
                Reason = "2 to the PS5, 1 to the PC. Double-click a save to change direction.",
                Local = new CardInfo { Exists = true, When = now.AddHours(-14), Size = 8650752, SaveCount = 14, LastSave = now.AddHours(-14), LastSaveName = "BASLUS-21005 \u00B7 Ratchet & Clank" },
                Remote = new CardInfo { Exists = true, When = now.AddDays(-2), Size = 8650752, SaveCount = 13, LastSave = now.AddDays(-1).AddHours(-3), LastSaveName = "BESLES-50330 \u00B7 Gran Turismo 3" },
            };
            p.Items.Add(new SaveItem { Name = "BASLUS-21005", Title = "Ratchet & Clank", Kb = 160, PcMod = now.AddHours(-14), PsMod = now.AddDays(-6), PcHash = "a", PsHash = "b", Status = "PC newer", Dir = 1 });
            p.Items.Add(new SaveItem { Name = "BASLUS-20963", Title = "Jak and Daxter", Kb = 96, PcMod = now.AddDays(-1), PcHash = "c", Status = "PC only", Dir = 1 });
            p.Items.Add(new SaveItem { Name = "BESLES-50330", Title = "Gran Turismo 3 A-spec", Kb = 512, PcMod = now.AddDays(-20), PsMod = now.AddDays(-1).AddHours(-3), PcHash = "d", PsHash = "e", Status = "PS5 newer", Dir = 2 });
            p.Items.Add(new SaveItem { Name = "BASLUS-20199", Title = "Final Fantasy X", Kb = 288, PcMod = now.AddDays(-40), PsMod = now.AddDays(-40), PcHash = "f", PsHash = "f", Status = "identical", Dir = 0 });
            p.Items.Add(new SaveItem { Name = "BASLUS-21065", Title = "Shadow of the Colossus", Kb = 64, PcMod = now.AddDays(-55), PsMod = now.AddDays(-55), PcHash = "g", PsHash = "g", Status = "identical", Dir = 0 });
            string t = now.ToString("HH:mm:ss");
            f.ShowSample(p, new[]
            {
                t + "  Reading the card on the PC\u2026",
                t + "  Reading the card on the PS5 (192.168.1.50:2121)\u2026",
                t + "  Downloading the PS5 card to a temp file to compare saves\u2026",
                t + "  Reading saves with mymc\u2026",
                t + "  Saves read: PC 14, PS5 13.",
                t + "  Per-save sync — 2 to the PS5, 1 to the PC.",
            });
        }
    }
}
