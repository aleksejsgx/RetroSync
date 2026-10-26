# RetroSync 2.2.3

## What's new in 2.2.3

### Wake & sign in (experimental)
- After a network wake, RetroSync can open a short Remote Play **control** session (no video) using the keys from pairing, so the PS5 signs the user in instead of sitting on the user-select screen.
- Default **on** when the console has been paired (RP-Key stored). Toggle under Settings › Remote power-on.
- If sign-in fails (login passcode, unsupported firmware, or keys that do not fit this console), RetroSync logs a clear message, shows a notice, and continues with the wake. Reminder: *The PS5 will return to rest about 5 minutes after a network wake if nobody signs in.*
- Protocol reimplemented from playactor (ISC); behaviour only studied elsewhere. Needs a real-console check on your firmware.

### Console agent (optional, experimental)
- New resident payload **`retrosync-agent.elf`** for Payload Manager autoload (`local/retrosync-agent`, TCP **9310**).
- Handles **keep-awake** and **rest** without needing the ELF loader on 9021 after boot.
- RetroSync prefers the agent when it answers; otherwise falls back to the one-shot helpers on 9021, with a clear message if neither is available.
- Settings › Remote power-on shows whether the agent is online.

### Keep-awake helper during sync/backup
- Prefers the console agent (`KEEPAWAKE`); otherwise the one-shot `retrosync-awake` payload on 9021. Resets auto-rest timers about every 15 s for up to 15 minutes (agent hard cap 30 minutes).
- Default **on**. Toggle under Settings › Remote power-on.

### Single instance
- Only one instance of RetroSync can run at a time now. A second launch restores the existing window (or the tray icon) and exits.

### Clearer first-sync reasons
- Preview reasons that used to say “no history, newer on …” now say **“first sync, newer on PS5”** / **“first sync, newer on PC”** (English and Italian).

### Session log file
- The Log page is also written to a rotating file under the settings folder (`logs\`, last 5 files): next to the exe when portable, or `%APPDATA%\RetroSync` when installed.

### Rest mode
- Still an **explicit** manual action only (never automatic after a sync), with a stronger warning that rest mode can be unstable on jailbroken consoles.

## Fixes
- Rest mode no longer starts the keep-awake helper first (that was a bug when port 9021 was down).

## Upgrade notes
- Close RetroSync before replacing the exe. Settings gain `Wake.SignInAfterWake` and `Wake.KeepAwakeDuringJobs` (both default true); older settings files load unchanged.
- Prefer the optional **retrosync-agent** (Payload Manager autoload, TCP 9310) for keep-awake and rest when the ELF loader on 9021 is not listening after boot. Without the agent, those features still need port 9021. Pairing must have stored an RP-Key for sign-in.
- Agent package for Payload Manager is in `agent/retrosync-agent/` (ELF + meta.json). See `agent/README.md`. Do not edit autoload until you approve the install.
