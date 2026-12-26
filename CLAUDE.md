# Hookapp

Windows app (C#, WPF) that plays sounds on Claude Code hook events. The people using it may not be programmers: explain things in plain, short language.

## Install

1. Put the project in a folder where it can stay, such as `%USERPROFILE%\Hookapp`. Not in AppData or a temp folder: Claude's settings will point to it. If that folder already exists, ask before changing it.
   - With git: `git clone https://github.com/smilgver/hookapp "$env:USERPROFILE\Hookapp"`
   - Without git: download `https://github.com/smilgver/hookapp/archive/refs/heads/main.zip` and extract it there.
2. Run `powershell -NoProfile -ExecutionPolicy Bypass -File setup.ps1` in that folder. It builds `Hookapp.exe` and downloads `yt-dlp.exe`.
3. Open `Hookapp.exe` and ask the user to press **Connect**. Don't edit `~/.claude/settings.json` yourself; Connect does it and keeps a backup.

**Update:** `git pull`, then run `setup.ps1` again. If there is no git, extract the new zip over the folder. Keep `settings.json` and `sounds\`. Close and reopen the window; if it shows **Update**, the user presses it once.

## Files

- `src/Hookapp.cs`: settings, player, hook rules (`Hook`), connecting (`ClaudeSettings`), main window
- `src/Library.cs`: sound folders, random choice, Organize window
- `src/YouTube.cs`: the sound editor (`ClipWindow`: YouTube, imported MP3s, Edit) and MP3 conversion (`Mp3`)
- `src/Share.cs`: export, import and compare folders
- `src/*.xaml`: windows, built into the exe
- Not shared, made on each PC: `Hookapp.exe`, `yt-dlp.exe`, `settings.json`, `state\`, `temp\`, other sounds

`Hookapp.exe` has three modes: no arguments opens the window, `--hook` reads one event from stdin and decides, `--play` plays one sound and exits.

## Rules to keep

- **Never get in Claude's way.** Hooks are `async`, `--hook` prints nothing, swallows every error and exits 0.
- **No false alarms.** Only react to real signals, never guess from text. `Stop` = finished (held back while `subagent`/`workflow` background tasks run), `StopFailure` = failed, `Notification` with `permission_prompt` = waiting for the user. `PermissionRequest` is instant but can fire without the user being asked, so it isn't used.
- **One sound at a time**, through `state\playing.txt`. A finished or failed sound replaces the "every response" sound for the same message.
- Every folder in the app is a real folder in `sounds\`, one level deep. Replaced or deleted sounds go to the Recycle Bin.
- Treat imported zips as untrusted (see `Share.Read`).
- Keep `LICENSE` and the Credit section in `README.md` in every version, including forks.

## Building and testing

- `build.ps1` uses the compiler that comes with Windows, so code must be **C# 5**: no `$""` strings, `?.`, `nameof` or expression-bodied members. There are no packages to install.
- It replaces `Hookapp.exe` only if the build works, even while the window is open. Reopen the window to see changes.
- Test on a copy in another folder with `"Volume": 0` in its `settings.json` and `CLAUDE_CONFIG_DIR` set to an empty folder, so the real settings and sounds aren't touched.
- Test a rule: `'{"session_id":"t","hook_event_name":"Stop"}' | .\Hookapp.exe --hook`
