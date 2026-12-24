# Changelog

## 3.0.0 — 2026-12

### New
- **Auto-updater from GitHub Releases**: when a newer release is found, an update badge appears in the top bar and a dialog shows the version, the release notes and *Download and install* / *Later* / *Skip this version*. The download is checked against `SHA256SUMS.txt` before installing; settings and history are kept.
- **Paths panel in every section**: each platform page (RetroArch, PS2, Dolphin, Switch · Eden, Xbox 360, Backup) has a collapsible *Paths* panel at the top, so folders are set where you work instead of in a separate Settings page.
- **Help badges (?)**: small question-mark badges next to options (for example dry-run / preview) show a tooltip on hover and a short explanation on click.
- **Debug options** (collapsed at the bottom of Settings): *Simulate available update* previews the update badge and dialog with a simulated release, and *Simulate PS5 online (green LED)* lets you try the interface while the PS5 is off, using sample data; nothing is downloaded, written or sent. Command-line flag `--demo-update` for the same update preview.

### Changed
- Layout reworked so labels and buttons wrap instead of overlapping, including in Italian, French and Spanish.
- Every platform section now runs the same automatic read-only analysis when opened and the PS5 is online (previously only PS2 did).
- Window buttons: **–** minimizes to the taskbar; **X** closes to the notification area when that option is enabled.
- Dashboard redesigned: compact PC, PS5 and last-sync cards, a grid of all configured platforms, fewer quick actions, and free space shown in GB/TB.
- Global Settings now only hold connection, backup, remote power-on and application options.

### Fixed
- Long lines in the Dashboard *Needs attention* list end with an ellipsis instead of being cut mid-word.
- Hints that still pointed to Settings for platform folders now point to the *Paths* panel of the section.
- Dark drawing of the Recomp game list and the Dolphin list header under Mono on Linux.

## 2.6.1 — 2026-12

### New
- **In-app update check**: compare the running version with the latest GitHub release; automatic check about once a day, manual button, skip-this-version, toggle under Settings.
- **PS2 emulator settings and saves backup**: dated copies of the PCSX2 (PC) and PS5SX2 (PS5) data folders from the Backup page (settings, memory cards, per-game settings, cheats).
- **Switch · Eden ⇄ ProsperoEden** (beta): user saves per title, configurable 32-character profile mapping; preview before apply.
- **Xbox 360 · Xenia ⇄ PS5X360** (beta): save slot and header always copied together; profile data (`.gpd`) backup-only; optional destination profile rewrite in copied headers.
- **Recomp / homebrew mode** (beta): per-game entries with custom name and icon, PS5 path (`/mnt/usb0` or `/data`), optional PC path, include/exclude filters, renamable slot labels stored by RetroSync, dated zip backups per slot or per game (optional extras), optional per-entry sync (default: backup only). No emulated↔recomp conversion.
- **PlayStation 3** is listed as Coming soon (not available).

### Changed
- Sync preview reasons use the same wording on every engine.
- Single-instance mutex also restores a window that is only in the tray; language-change restart waits until the mutex is released.
- UI language: Italian, French and Spanish; the chosen language is saved and loaded (this was broken).
- Version bump to 2.6.1.

### Fixed
- Settings never loaded or saved `Ui.Language`.
- Mojibake in some Italian strings (wrong dash / ellipsis characters).
- Italian literals left in the English UI are now English keys translated through `lang.tsv`.


## 2.2.3 — 2026-10

### New
- **Wake & sign in** (experimental): after a network wake, open a Remote Play control session (no video) with the stored RP-Key so the console signs the user in. Setting (default on when paired); graceful fallback + notice if it fails.
- **Console agent** (`retrosync-agent.elf`, optional): resident Payload Manager payload on TCP 9310 for keep-awake + rest without needing ELF loader 9021 after boot.
- **Keep-awake**: prefers the console agent; falls back to `retrosync-awake.elf` on 9021. Setting (default on).
- **Single instance**: a second launch restores the existing window / tray and exits.
- **Auto-save log**: Log page lines also go to a rotating file under the data directory (`logs/`, last 5 files).

### Changed
- First-sync preview reasons: "first sync, newer on PS5/PC" instead of "no history, …" (EN + IT).
- Rest mode: stronger warning that it can be unstable on jailbroken consoles; still manual only; prefers console agent, then 9021 helper.
- Rest mode no longer triggers keep-awake by mistake.
- Version bump to 2.2.3.


## 2.2.0 — 2026-10

### New
- **Dolphin ↔ Porpoise** (GameCube / Wii) save sync: GCI files per region (`GC/<EUR|USA|JAP>/Card A`) matched by GCI header game code + maker + internal file name; optional Wii `title/.../data` sync; history + newest-wins with time tolerance; backups under `<BackupRoot>\Dolphin`. New sidebar page, Settings card, Dolphin folder backup module and CLI preview (`--dry-run --dolphin`).
- **Start with Windows** (HKCU Run entry, starts hidden with `--minimized`) and **minimize / close to the notification area** with a tray menu (Open, Sync saves, Dolphin saves, Exit).

### Fixed
- RetroArch / Opera (3DO): games found inside a core sub tree (`opera/per_game/<game>.0.srm` on the PC, `Opera/opera/per_game/...` on the PS5) are now indexed to the Opera core, so their flat savestates and other per-game files resolve to the right PS5 core folder.

### Changed
- Version shown from a single constant (`Program.Version`); assembly version metadata added.

## 2.1.1 – 2026-10

### Changed
- Settings and state use a writable **data directory**: next to the exe when portable; `%APPDATA%\RetroSync` when `installed.flag` is present or the exe folder is not writable. Existing portable installs with settings beside the exe are unchanged.
- Release packages: Windows portable exe/zip, per-user NSIS setup, experimental Linux Mono tarball.

### Tests
- Offline coverage for data-directory resolution (portable / installed.flag / non-writable).

## 2.1.0 – 2026-10

### New
- Automatic PS5 pairing (*Pair PS5*) via a one-shot helper payload.
- Rest mode button (*Rest mode*) via a one-shot helper (standby only).
- UI language: English default; Italian optional (Settings → Advanced).

### Changed
- Default settings use empty paths and no personal IP (first-run setup).
- Public docs and screenshots use placeholder data only.

## 2.0.0 – 2026-10

- Unified dark UI, RetroArch/PS2/Backup pages, remote wake, dry-run, CLI `--wake`.
