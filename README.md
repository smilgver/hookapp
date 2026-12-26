<img src="hookapp-icon.png" width="120" alt="Hookapp icon">

# Hookapp

A small Windows app that plays sounds when Claude Code:

- **finishes** and it's your turn
- **needs you**: a permission request or question has been waiting about 6 seconds
- **fails** because of an error
- writes **any message** (optional)

Pick a sound for each one, or a random sound from a folder. You can import MP3s, get a sound from a YouTube link, cut it, fade it, change its volume, and share folders with friends.

## Install

Needs Windows 10 or 11 and Claude Code (desktop app or terminal). Paste this into Claude Code:

> Install Hookapp from https://github.com/smilgver/hookapp by following the Install steps in its CLAUDE.md, then open it so I can press Connect.

Or do it yourself: download this project into a folder where it can stay, right-click `setup.ps1`, choose **Run with PowerShell**, open `Hookapp.exe` and press **Connect**.

Connect adds Hookapp to Claude's settings file. Disconnect removes it. To uninstall, press Disconnect and delete the folder.

## Make it your own

Press **Fork** at the top of this page, install your copy, open its folder in Claude Code and say what you want changed. `CLAUDE.md` tells Claude how the app works. No programming tools are needed: it builds with what comes with Windows.

## Credit

Made by [smilgver](https://github.com/smilgver). You're welcome to use, change and share Hookapp. Please keep the credit: the [license](LICENSE) requires its copyright notice to stay with every copy, including your own version.

## Good to know

- Your settings and your own sounds stay on your PC. Only `sounds/Developer Pack` is part of this project.
- "From YouTube" uses [yt-dlp](https://github.com/yt-dlp/yt-dlp), which setup downloads. Some videos also need [Node.js](https://nodejs.org).
- The license covers the app, not the meme clips or the character style of the icon. Those belong to their original owners and are here for personal fun. Hookapp isn't made by or connected to Anthropic.
