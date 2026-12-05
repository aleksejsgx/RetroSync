# RetroSync 2.6.1

## What's new in 2.6.1

### In-app update check
- RetroSync can check GitHub releases (`aleksejsgx/RetroSync`) for a newer version. Automatic check about once a day after startup; toggle and a manual “Check for updates now” button live under Settings. You can skip a version. Settings and history stay in place when you update.

### PS2 emulator settings and saves backup
- The Backup page can now copy the PCSX2 (PC) and PS5SX2 (PS5) data folders (settings, memory cards, per-game settings, cheats). Set the folders under Settings › PS2. This is a backup only: nothing is written to the PS5.

### Switch · Eden ⇄ ProsperoEden (beta)
- Sync user saves per title between Eden on the PC and ProsperoEden on the PS5. Device saves are not synced. Press Analyze first; nothing is written until you press Apply.
- In Settings › Switch · Eden, set the NAND **user save folder**: the directory that contains the 32-character profile folders. The last component must be `0000000000000000`:
  - Portable Eden: `<Eden folder>\user\nand\user\save\0000000000000000`
  - Installed Eden (default data folder): `%APPDATA%\eden\nand\user\save\0000000000000000`
  - ProsperoEden on the PS5: `/data/prosperoeden/user/nand/user/save/0000000000000000`
- If Analyze reports no profile folder, the path is usually one level too high (for example `...\save` instead of `...\save\0000000000000000`). If more than one profile is present, copy the 32-character folder name from inside `0000000000000000` (or from Eden's user manager) into *PC profile* and *PS5 profile*. Leave those fields empty only when there is a single profile on that side. Empty profile folders, or ones that only contain a `.yuzu_save_size` file and no real save data, are ignored; if a single real profile remains, it is selected automatically.

### Xbox 360 · Xenia ⇄ PS5X360 (beta)
- Each save slot is always copied together with its header. Profile data (`.gpd`, achievements) is included in backups only. Optional rewrite of the destination profile ID in copied headers. Press Analyze first; nothing is written until you press Apply.

### Recomp and homebrew saves (beta)
- Add an entry for each recomp or homebrew game: pick its PS5 save folder (`/mnt/usb0` or `/data`), optionally a PC folder, include/exclude filters, a custom name and icon, and slot labels stored by RetroSync (game folders are never renamed). Dated zip backups per slot or per whole game, with optional extra paths. Per-entry sync is off by default (backup only). There is no conversion between an emulated save and a recomp save.

### Clearer sync reasons
- Preview reasons use the same wording on every sync page (first sync, changed on one side or both, identical, and so on).

### Single instance
- Only one instance of RetroSync can run at a time, including when the first one sits in the notification area. A second launch brings the existing window to the front. Restart after a language change happens once the mutex is released.

### Languages
- Full translations for Italian, French and Spanish. The language chosen under Settings › Advanced is saved and applied on the next start (this was broken before). Changing the language offers a restart so every page updates.

### PlayStation 3
- Shown in the app as **Coming soon**. The mode is not available yet.

## Fixes
- The language setting was neither loaded nor saved; it is now.
- Italian texts that showed mojibake (wrong dash / ellipsis characters) are corrected.
- Mixed Italian literals in the English UI were turned into English keys and translated through `lang.tsv`.

## Notes
- Eden, Xbox 360 and Recomp are **beta**: they have been exercised in preview / read-only analysis. Confirm the Analyze preview before applying a sync, and keep a backup.
- The GitHub Sponsors button is prepared but hidden until the Sponsors profile is approved.
- Close RetroSync before replacing the exe. Older settings files load unchanged; new sections (`Eden`, `Xbox360`, `Recomp`, `Ps2` emulator folders, `Ui.CheckForUpdates`) are added on first save.

## Upgrade notes
- Portable: replace only `RetroSync.exe`. Settings stay next to the exe.
- Installed: replace the exe under `%LOCALAPPDATA%\Programs\RetroSync`. Settings stay in `%APPDATA%\RetroSync`.
- To try 2.6.1 without touching the installed 2.2.3 app, use a separate folder with its own `RetroSync.settings.json`.
