# WARDOGS_PROFIT_HUD v1.1.0 (English Edition)

> 🌐 **[한국어 안내 (README.md)](README.md)**

[![Release](https://img.shields.io/github/v/release/37song/wardogs_hud?color=brightgreen)](https://github.com/37song/wardogs_hud/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Buy Me A Coffee](https://img.shields.io/badge/Buy%20Me%20A%20Coffee-Donate-yellow.svg)](https://buymeacoffee.com/37song)

A lightweight, external overlay HUD that displays your real-time **WARDOGS** match profit (`+$` / `-$`) and session history directly on screen via Steam Rich Presence.

---

## 🚀 Key Features

1. **Real-Time Steam Chat Sync**
   - Syncs live match profit/loss values directly from your Steam Friends & Chat status.
   - Clearly shows **"Steam Login Required"** before sign-in or when re-authentication is needed.
2. **Game-Friendly Transparent Overlay**
   - Always-On-Top transparent overlay with free drag positioning, adjustable font size (mouse wheel or control panel), and opacity control.
   - Click-through lock mode (`F8` default) so mouse clicks pass straight through to the game.
   - **Right-click rebindable hotkeys**: Right-click `HUD ON` or `Unlocked` buttons to rebind hotkeys (`ESC` to cancel).
3. **2-Line Compact HUD & Match History *(New in v1.1.0)***
   - **Line 1**: Current match real-time profit (`+$28,294` / `Main Menu`)
   - **Line 2**: Session cumulative profit & match count (`+$142,500 (5 games)`)
   - **Match History Window**: Click **`Match History`** to view per-match profit/loss breakdown, timestamps, total/average summary, and reset history.
   - **Smart Session Reset**: Continues seamlessly past midnight and automatically resets after **6+ hours of inactivity**. Includes `$0` false-entry filtering and a 6-second Main Menu confirmation guard against refreshes.
4. **Easy Account Switching**
   - Right-click the **`Steam Login`** button to reset the saved session and sign in with another Steam account.

---

## ⚡ How to Use

1. Download **`WARDOGS_PROFIT_HUD_EN.exe`** or **`WARDOGS_PROFIT_HUD_EN.zip`** from [Latest Releases](https://github.com/37song/wardogs_hud/releases).
2. Run `WARDOGS_PROFIT_HUD_EN.exe`.
   - *(Tip: Use Borderless Windowed mode in WARDOGS so the overlay stays above the game.)*
3. Click **`Steam Login (Right-Click: Switch / Reset)`**.
4. Sign in to your Steam account in the browser window that opens.
5. Once signed in, your live profit (`+$` / `-$`) will automatically sync to the HUD overlay!

> ⚠️ **Important**: Keep the Steam browser window **minimized (`_`)**, do not close it — it runs lightly in the background to keep live sync active.

---

## ⚙️ How It Works & Anti-Cheat Safety

- **Zero Game Memory / File Interference**: Never reads or writes memory of `WardogsClient-Win64-Shipping.exe`, injects DLLs, or modifies game files.
- **Steam Rich Presence Only**: Reads Steam's own Friends/Chat web Rich Presence over local loopback (`127.0.0.1`), with minimal CPU/memory footprint (equivalent to 1 browser tab).

---

## ☕ Support

If you find this tool helpful, consider buying me a coffee!  
[![Buy Me A Coffee](https://www.buymeacoffee.com/assets/img/custom_images/orange_img.png)](https://buymeacoffee.com/37song)

- **Link**: https://buymeacoffee.com/37song

---

## 📄 License
MIT License
