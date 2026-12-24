using System.Drawing;

// Emulator modules: each one contributes a sidebar entry + page (and optionally a folder backup module).
// To add an emulator: implement IEmulatorModule, add it to Modules.All, and (optionally) an IBackupModule
// to FolderBackup.Modules. The sync engines stay independent of the UI.
namespace RetroSync
{
    interface IEmulatorModule
    {
        string Id { get; }
        string NavTitle { get; }
        Ico Icon { get; }
        bool Available { get; }       // false = shown greyed out with "soon"
        Page CreatePage(MainWindow w);
    }

    class RetroArchModule : IEmulatorModule
    {
        public string Id { get { return "retroarch"; } }
        public string NavTitle { get { return "RetroArch"; } }
        public Ico Icon { get { return Ico.Gamepad; } }
        public bool Available { get { return true; } }
        public Page CreatePage(MainWindow w) { return new RetroArchPage(w); }
    }

    class Ps2Module : IEmulatorModule
    {
        public string Id { get { return "ps2"; } }
        public string NavTitle { get { return "PS2"; } }
        public Ico Icon { get { return Ico.Card; } }
        public bool Available { get { return true; } }
        public Page CreatePage(MainWindow w) { return new Ps2Page(w); }
    }

    class DolphinModule : IEmulatorModule
    {
        public string Id { get { return "dolphin"; } }
        public string NavTitle { get { return "Dolphin"; } }
        public Ico Icon { get { return Ico.Dolphin; } }
        public bool Available { get { return true; } }
        public Page CreatePage(MainWindow w) { return new DolphinPage(w); }
    }

    // New in 2.6: Switch saves, Eden (PC) <-> ProsperoEden (PS5).
    class EdenModule : IEmulatorModule
    {
        public string Id { get { return "eden"; } }
        public string NavTitle { get { return "Switch \u00B7 Eden"; } }
        public Ico Icon { get { return Ico.Console; } }
        public bool Available { get { return true; } }
        public Page CreatePage(MainWindow w)
        {
            return new SlotPage(w, "eden", "Switch \u00B7 Eden",
                "Eden (PC) \u21C4 ProsperoEden (PS5) \u00B7 user saves per title \u00B7 profiles set in the Paths panel",
                "Press Analyze to compare the Switch saves of Eden and ProsperoEden. Nothing is written until you press Apply.",
                "Close Eden on the PC and ProsperoEden on the PS5 first.",
                s => new EdenProvider(s.Eden), s => s.Eden == null ? null : s.Eden.PcSaveRoot);
        }
    }

    // New in 2.6: Xbox 360 saves, Xenia (PC) <-> PS5X360 (PS5).
    class X360Module : IEmulatorModule
    {
        public string Id { get { return "xbox360"; } }
        public string NavTitle { get { return "Xbox 360"; } }
        public Ico Icon { get { return Ico.Gamepad; } }
        public bool Available { get { return true; } }
        public Page CreatePage(MainWindow w)
        {
            return new SlotPage(w, "xbox360", "Xbox 360",
                "Xenia (PC) \u21C4 PS5X360 (PS5) \u00B7 save slot + header together \u00B7 profiles (.gpd) backup only",
                "Press Analyze to compare the Xbox 360 save slots of Xenia and PS5X360. Nothing is written until you press Apply.",
                "Close Xenia on the PC and PS5X360 on the PS5 first.",
                s => new X360Provider(s.Xbox360), s => s.Xbox360 == null ? null : s.Xbox360.PcContentRoot);
        }
    }

    // New in 2.6 (beta): user-defined recomp / homebrew entries.
    class RecompModule : IEmulatorModule
    {
        public string Id { get { return "recomp"; } }
        public string NavTitle { get { return "Recomp"; } }
        public Ico Icon { get { return Ico.Archive; } }
        public bool Available { get { return true; } }
        public Page CreatePage(MainWindow w) { return new RecompPage(w); }
    }

    class Ps3Module : IEmulatorModule
    {
        public string Id { get { return "ps3"; } }
        public string NavTitle { get { return "PS3"; } }
        public Ico Icon { get { return Ico.Console; } }
        public bool Available { get { return false; } }   // coming soon
        public Page CreatePage(MainWindow w) { return null; }
    }

    static class Modules
    {
        public static readonly IEmulatorModule[] All = { new RetroArchModule(), new Ps2Module(), new DolphinModule(), new EdenModule(), new X360Module(), new RecompModule(), new Ps3Module() };
    }
}
