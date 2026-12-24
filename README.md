# RetroSync

Sync emulator saves and config between a Windows PC and a jailbroken PS5. Supports RetroArch, PS2 memory cards, GameCube / Wii (Dolphin), and — new in 2.6.1, marked beta — Switch (Eden ⇄ ProsperoEden), Xbox 360 (Xenia ⇄ PS5X360) and recomp / homebrew games. Also mirrors PS5 folders for backup, and can wake the console from rest mode (and put it back) over the network.

![Dashboard](docs/screenshots/1-dashboard.webp)

## Features

- **RetroArch sync** — saves, states, config, cores, shaders and playlists between Steam RetroArch on Windows and RetroArch on the PS5 (FTP). Preview before apply; dry-run mode; per-file actions (PC→PS5, PS5→PC, merge, skip).
- **PS2 memory cards** — compare and move saves with `mymc`, with backups before writing.
- **GameCube / Wii (new in 2.2)** — Dolphin on Windows ↔ Porpoise on PS5. GameCube saves are synced as per-game GCI files (Dolphin *GCI folder* mode, `User/GC/<EUR|USA|JAP>/Card A/`), matched by the game code inside the GCI header, so differently named files for the same save are still paired. Optional Wii save data (`User/Wii/title/<type>/<id>/data`). Same rules as the other systems: newest wins with time tolerance, history-based change detection, backup before every overwrite. Savestates are **not** synced (different Dolphin builds cannot load each other's states).
- **Tray and autostart (new in 2.2)** — optional *Start with Windows* (starts hidden in the notification area) and *Minimize / close to the notification area*.
- **PS5 backup mirror** — one-way PS5→PC folder mirror and dated per-emulator folder backups. Optional Task Scheduler command.
- **Remote power-on** — wake from rest mode via Sony’s discovery protocol (UDP 9302). One-time **automatic pairing**: RetroSync sends a small helper ELF to the jailbreak ELF loader (port 9021); the helper reads the signed-in user’s account ID (read-only) and a Remote Play PIN, returns them over TCP 9303 with a one-time token, then exits. RetroSync registers on TCP 9295 and stores the wake credential. You can also paste an existing credential.
- **Rest mode** — *Rest mode* button sends a one-shot helper that calls the system standby API only (no reboot / shutdown). Confirmation dialog first.
- **Language** — English by default (new installs). Italian, French and Spanish under *Settings → Advanced → Language / Langue* (restart recommended after changing).
- **In-app updates (new in 2.6.1)** — check GitHub releases from Settings (automatic about once a day; you can skip a version).
- **Switch · Eden ⇄ ProsperoEden (new in 2.6.1, beta)** — user saves per title, with configurable profile mapping. Preview before apply.
- **Xbox 360 · Xenia ⇄ PS5X360 (new in 2.6.1, beta)** — each save slot is copied together with its header; profile data (`.gpd`) is backup-only.
- **Recomp and homebrew (new in 2.6.1, beta)** — one entry per game, renamable slots, dated zip backups, optional PC folder and optional sync (default: backup only).
- **PS2 emulator backup (new in 2.6.1)** — copy PCSX2 / PS5SX2 data folders (settings, cards, per-game settings, cheats) from the Backup page.
- **PlayStation 3** — shown as Coming soon; not available yet.



## Download

Latest release: [https://github.com/aleksejsgx/RetroSync/releases/latest](https://github.com/aleksejsgx/RetroSync/releases/latest)

| Package | File | Notes |
|---|---|---|
| **Windows portable** | `RetroSync-*-win-x64-portable.zip` (or `.exe`) | Settings next to the exe. Drop the folder anywhere. |
| **Windows installer** | `RetroSync-*-win-x64-setup.exe` | Per-user install (`%LOCALAPPDATA%\Programs\RetroSync`), Start menu, uninstaller. Settings in `%APPDATA%\RetroSync`. |
| **Linux experimental** | `RetroSync-*-linux-x64-experimental.tar.gz` | Runs under Mono (`retrosync.sh`). Untested on real desktops — see `README-LINUX.md` in the archive. |

Checksums are in `SHA256SUMS.txt` on the release page.

## Tested with

- **RetroArch:** Steam RetroArch on Windows ↔ RetroArch homebrew port on PS5.
- **PS2:** PCSX2 on Windows ↔ [PS5SX2](https://github.com/Swordpdf/PS5SX2) on PS5.
- **GameCube / Wii:** [Dolphin](https://dolphin-emu.org/) on Windows ↔ [Porpoise](https://github.com/elripalda/Porpoise-Dolphin-Emulator-for-PS5) (Dolphin port for PS5). Set the Dolphin `User` folder (portable: `<dolphin>\User`) and the Porpoise `User` folder on the PS5 (default `/data/porpoise/saves/User`) in *Settings → GameCube / Wii*. Dolphin must use **GCI folder** memory cards (not a `.raw` memory card image).
- **Switch (beta):** [Eden](https://eden-emu.dev/) on Windows ↔ ProsperoEden on PS5. In *Settings → Switch · Eden*, set the NAND **user save folder** — the directory that *contains* the 32-character profile folders, not the `save` folder above it. The last component must be `0000000000000000`:
  - Portable Eden: `<Eden folder>\user\nand\user\save\0000000000000000`
  - Installed Eden (default data folder): `%APPDATA%\eden\nand\user\save\0000000000000000`
  - ProsperoEden on the PS5: `/data/prosperoeden/user/nand/user/save/0000000000000000`

  If Analyze reports no profile folder, the path is usually one level too high (for example `...\save` instead of `...\save\0000000000000000`). If Eden has more than one profile, Analyze will list them: copy the 32-character folder name from inside `0000000000000000` (or from Eden's user manager) into *PC profile* and *PS5 profile* under *Settings → Switch · Eden*. Leave those fields empty only when there is a single profile on that side. Empty profile folders, or ones that only contain a `.yuzu_save_size` file and no real save data, are ignored; if a single real profile remains, it is selected automatically. Device saves are not synced.
- **Xbox 360 (beta):** [Xenia](https://xenia.jp/) (Canary) on Windows ↔ PS5X360 on PS5. Set Xenia's content folder and the PS5X360 saves folder, plus the profile XUIDs, in *Settings → Xbox 360*.

Eden, Xbox 360 and Recomp are beta: confirm the Analyze preview before applying a sync. Other emulators or ports have not been tested and are not supported for now.

## Screenshots

English UI, dark theme, RetroSync 3.0.0 (sample data).

| Dashboard | RetroArch | PS2 | Switch · Eden (beta) | Xbox 360 (beta) |
|---|---|---|---|---|
| ![Dashboard](docs/screenshots/1-dashboard.webp) | ![RetroArch](docs/screenshots/2-retroarch.webp) | ![PS2](docs/screenshots/3-ps2.webp) | ![Switch Eden](docs/screenshots/4-switch-eden.webp) | ![Xbox 360](docs/screenshots/5-xbox360.webp) |

| Recomp (beta) | Backup | RetroArch · Paths panel | Settings · updates | Remote power-on |
|---|---|---|---|---|
| ![Recomp](docs/screenshots/6-recomp.webp) | ![Backup](docs/screenshots/7-backup.webp) | ![RetroArch Paths panel](docs/screenshots/8-retroarch-paths.webp) | ![Settings updates](docs/screenshots/9-settings-updates.webp) | ![Wake](docs/screenshots/10-settings-wake.webp) |

## Requirements

- Windows 10/11 with .NET Framework 4.8 (included with Windows).
- Jailbroken PS5 with an FTP payload (default port 2121) and RetroArch homebrew; PC and PS5 on the same LAN.
- Steam RetroArch on the PC (other installs work if you set the folder).
- For PS2 cards: PCSX2 on the PC, [PS5SX2](https://github.com/Swordpdf/PS5SX2) on the PS5, and `mymc.exe`.
- For pairing / rest mode: ELF loader listening on port **9021**, user signed in, Remote Play enabled. For wake from rest: *Stay Connected to the Internet* and *Enable Turning On PS5 from Network*.

## Install

**Portable:** unzip the portable package (or copy the `.exe`) into its own folder and run `RetroSync.exe`. Settings live next to the exe (`RetroSync.settings.json`). To update, replace only the exe.

**Installer:** run `RetroSync-*-win-x64-setup.exe` (per-user, no admin). Shortcuts go to the Start menu; settings are stored in `%APPDATA%\RetroSync`.

Then open **Settings**, set the PS5 IP, RetroArch folders and backup folder, and use **Sync all** with dry-run on to inspect the preview.

### First-time remote power-on

1. On the PS5: enable Remote Play; enable network features in rest mode; start the jailbreak ELF loader on 9021; sign in.
2. In RetroSync → **Settings → Remote power-on** → **Pair PS5**.
3. Put the PS5 in rest mode, then try **Test wake** or **Wake PS5** on the Dashboard.

## Command line

```
RetroSync.exe --dry-run [--saves | --config | --all] [--no-ps2] [--dolphin | --no-dolphin] [--log <file>]
RetroSync.exe --backup-ps5 [--move-deleted] [--log <file>]
RetroSync.exe --baseline [--saves | --config | --all]
RetroSync.exe --wake [--backup-ps5 | --dry-run ...]
RetroSync.exe --minimized          (start hidden in the notification area; used by "Start with Windows")
RetroSync.exe --demo [--page dashboard|retroarch|ps2|backup|settings|wake|log]
RetroSync.exe --lang en|it|fr|es
```

## Build

Windows (no Visual Studio required):

```
cd src
build.bat
```

Uses the .NET Framework C# compiler (`build.bat`). Embeds `lang.tsv` and the helper ELFs (`retrosync-pair`, `retrosync-rest`, `retrosync-awake`).

Linux/macOS with Mono:

```
cd src
mcs -langversion:5 -target:winexe -sdk:4.5 -win32icon:app.ico -out:RetroSync.exe \
    -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll -r:System.Web.Extensions.dll \
    -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll \
    -resource:lang.tsv,lang.tsv \
    -resource:retrosync-pair.elf,retrosync-pair.elf -resource:retrosync-rest.elf,retrosync-rest.elf \
    -resource:retrosync-awake.elf,retrosync-awake.elf *.cs
```

Rebuild the helpers (optional) with the [PS5 payload SDK](https://github.com/ps5-payload-dev/sdk):

```
cd payload
make PS5_PAYLOAD_SDK=/opt/ps5-payload-sdk
cp retrosync-*.elf ../src/
```

Offline tests: `tests/run_tests.sh` (Mono, Node, a C compiler, Python 3; clone [playactor](https://github.com/dhleong/playactor) for reference keys).

## Roadmap

### Done in 2.6.1
- In-app update check (GitHub releases).
- Backup of PS2 emulator settings and saves (PCSX2 / PS5SX2 data folders).
- Clearer, consistent sync-reason wording on every preview.
- Single instance, including when RetroSync sits in the notification area.
- Full Italian, French and Spanish translations; the language setting is saved and loaded correctly.
- Switch · Eden ⇄ ProsperoEden user-save sync (**beta**).
- Xbox 360 · Xenia ⇄ PS5X360 slot + header sync (**beta**); `.gpd` profiles backup-only.
- Generic recomp / homebrew mode: custom name and icon, renamable slots, dated zip backups, optional sync (**beta**).

### Planned (next release)
- **Auto-detect Eden save folder and profile** — just pick the Eden folder (portable or installed) and RetroSync finds the saves. If more than one profile is present, choose it from a list (name from `profiles.dat`, plus how many saves each profile has).

### Coming soon
- **PlayStation 3** — already listed in the app as Coming soon; not available yet.

## Credits

- [playactor](https://github.com/dhleong/playactor) by Daniel Leong (**ISC**) — Remote Play registration algorithm; PS5 key tables included as data. See THIRD_PARTY_NOTICES.
- [ps5-payload-dev/sdk](https://github.com/ps5-payload-dev/sdk) (**GPL-3.0-or-later** toolchain) — used to build the pairing and rest helpers. FreeBSD headers in the SDK are BSD-licensed; the CRT/runtime linked into the ELFs is GPL-3+. Helper **source** in `payload/` is MIT; redistributed **ELF binaries** are GPL-3+ combined works. Corresponding Source: `payload/*.c` in this repo plus the SDK.
- [PS5Upload](https://github.com/phantomptr/ps5upload) (GPL-3.0) — behaviour reference only (wake flow, rest mode API name, console checklist). No code copied.
- [ps5-wake](https://github.com/iharosi/ps5-wake) / [chiaki-ng](https://github.com/streetpea/chiaki-ng) — protocol behaviour reference only.

RetroSync is not affiliated with Sony Interactive Entertainment or with RetroArch / PCSX2 / PS5SX2 / Dolphin / Porpoise. “PlayStation” and “PS5” are trademarks of Sony Interactive Entertainment.

## Licence

MIT (application). The optional pairing / rest-mode helper ELFs link the [ps5-payload-dev SDK](https://github.com/ps5-payload-dev/sdk) CRT and are therefore **GPL-3.0-or-later as binaries**; their own C source under `payload/` is MIT. See [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
