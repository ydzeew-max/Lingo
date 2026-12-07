# Lingo 1.4.0

[English](README.md) | [Русский](README.ru.md)

[![Version](https://img.shields.io/badge/version-1.4.0-blue.svg)](https://github.com/ydzeew-max/Lingo/releases/tag/v1.4.0)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078D6.svg)](https://github.com/ydzeew-max/Lingo)
[![Framework](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

**Lingo** is a fast, lightweight desktop translator for Windows 10 and Windows 11. It combines instant pop-up translation for selected text, in-place Photo Translation (OCR) on screenshots and image files, voice input, speech synthesis, and a built-in 54-dictionary offline database in a compact Windows 11 Fluent dark interface.

---

## Key Features

### Dual-Pane Text Translator
- Instant bidirectional translation with one-click language swap and automatic preference saving.
- Voice input button (uses Windows SAPI dictation if available, or triggers Windows Voice Typing `Win + H`).
- Text-to-Speech (TTS) playback for both source text and translated output.
- Drag & Drop or paste (`Ctrl + V`) images directly into the main window to launch Photo Translation.

### Quick Selection Translate (`Alt + Q`)
- Press `Alt + Q` in any application (browser, editor, chat, document) to translate the selected text in a floating pop-up right next to your cursor.
- Automatically detects the source language and selects the target language.
- **One-click Replace (`Enter`):** replaces the selected text in the active application with the translation.
- If no text is selected, opens in manual input mode (press `Enter` to translate).
- Pin the pop-up window, toggle original text preview, listen via TTS, or expand into the main Lingo window.

### In-Place Photo Translation (OCR)
- Capture any screen area with `Ctrl + Alt + S` (cancel anytime via `Esc` or right-click), paste an image with `Ctrl + V`, drag & drop an image file, or right-click an image file in Windows Explorer (`Translate with Lingo`).
- Powered by native **Windows.Media.Ocr** with automatic language detection and baseline line stitching.
- Renders translated text directly over the original background in place, matching colors and layout.
- Toggle between translated overlay and original image, zoom with the mouse wheel, pan by dragging, left-click any block to copy text, right-click a block to speak it, or save/copy the rendered image (`Ctrl + S` / `Ctrl + C`).

### Offline Dictionary & Translation Engines
- **Google Translate** — primary online translation engine.
- **Yandex Translate** — alternative online engine selectable in Settings or Photo Translation.
- **Smart Auto** — tries online engines first and seamlessly falls back to the offline dictionary if the network is unavailable.
- **Offline Dictionary (Local Database)** — works completely without internet access using **54 built-in bilingual dictionaries** (~612,194 verified entries) with combining stress mark normalization (`\u0301`/`\u0300`), language-scoped lemmatization, CJK greedy prefix matching, cross-pivot translation (via English/Russian), and QWERTY/ЙЦУКЕН layout correction.

### System Tray & Windows Integration
- Optional minimize-to-tray on close (`HideToTray` automatically releases OCR, dictionary, and speech memory).
- System tray context menu with DPI-aware positioning: **Open Lingo**, **Screen Snip**, **Settings**, **Exit**.
- Optional launch at Windows startup and Windows Explorer context menu integration.

---

## Supported Languages (15)

`Русский` • `English` • `Deutsch (Немецкий)` • `Français (Французский)` • `Español (Испанский)` • `Italiano (Итальянский)` • `中文 (Китайский)` • `日本語 (Японский)` • `한국어 (Корейский)` • `Português (Португальский)` • `Türkçe (Турецкий)` • `العربية (Арабский)` • `Polski (Польский)` • `Українська (Украинский)` • `Nederlands (Нидерландский)`

---

## Hotkeys

| Shortcut | Action | Scope |
| :--- | :--- | :--- |
| `Ctrl + Alt + T` | Show / hide the main Lingo window | Global |
| `Ctrl + Alt + S` | Capture screen region for Photo Translation | Global |
| `Alt + Q` | Quick Translate selected text at cursor | Global |
| `Ctrl + V` | Paste image from clipboard (opens Photo Translation) | Main Window |
| `Ctrl + S` | Save translated image to disk (PNG / JPG / BMP) | Photo Translation |
| `Ctrl + C` | Copy translated image to clipboard | Photo Translation |
| `Enter` | Translate typed text or replace selection in active window | Quick Translate |
| `Esc` | Cancel screen snip or close Quick Translate / Photo Translation | Pop-ups / Overlay |

---

## Downloads & Choosing the Right File (v1.4.0)

Lingo 1.4.0 is distributed in **6 variants** on the [GitHub Releases](https://github.com/ydzeew-max/Lingo/releases/tag/v1.4.0) page, split into two runtime families:

### Self-Contained vs. Framework-Dependent
- **Self-Contained:** Includes all required `.NET 10` libraries inside the package. **Works out of the box** on any compatible 64-bit Windows 10/11 PC with zero additional downloads.
- **Framework-Dependent:** Much smaller download size, because it uses the system-wide **[.NET Desktop Runtime 10.0 (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)** (the standard end-user desktop runtime from Microsoft; no developer SDK is needed).

### Which File Should I Download?

| File Name | Type | .NET 10 Required? | Best For |
| :--- | :--- | :---: | :--- |
| **`LINGO-1.4.0-Setup-SelfContained.exe`** | Installer | No | **Recommended for most users.** Standard Windows installer, works on any clean PC. |
| **`LINGO-1.4.0-Setup-FrameworkDependent.exe`** | Installer | Yes (Desktop Runtime x64) | Compact installer if `.NET Desktop Runtime 10 (x64)` is already installed. |
| **`LINGO-1.4.0-Portable-SelfContained.exe`** | Single EXE | No | Run immediately from a single file (USB drive / desktop) with no installation. |
| **`LINGO-1.4.0-Portable-FrameworkDependent.exe`** | Single EXE | Yes (Desktop Runtime x64) | Smallest single-file portable executable (~30 MB). |
| **`LINGO-1.4.0-Portable-SelfContained.zip`** | Portable ZIP | No | Extract to a folder and run `Lingo.exe` without installation or internet. |
| **`LINGO-1.4.0-Portable-FrameworkDependent.zip`** | Portable ZIP | Yes (Desktop Runtime x64) | Smallest portable folder archive (~15.8 MB). |

---

## Installation, First Launch & Settings

### Installer (`Setup`)
1. Run `LINGO-1.4.0-Setup-SelfContained.exe` (or `LINGO-1.4.0-Setup-FrameworkDependent.exe`).
2. By default, Lingo installs for your user account without requiring Administrator rights (you can also elevate to install system-wide).
3. If you run the Framework-Dependent setup without `.NET Desktop Runtime 10.0 (x64)`, the installer notifies you clearly and offers to open Microsoft's download page for **.NET Desktop Runtime 10.0 (x64)**.
4. Optionally enable Desktop shortcut and Windows Startup during setup.

### Portable Mode (`.exe` or `.zip`)
- Simply run the portable `.exe` or extract the `.zip` archive into any folder (even a USB drive or read-only directory) and launch `Lingo.exe`.
- **Where user data is stored:** Settings are always stored safely in `%APPDATA%\Lingo\settings.json` (never inside temporary extraction folders or read-only program directories), and error logs are stored in `%LOCALAPPDATA%\Lingo\error.log`.

### Settings Overview
Click the gear icon in the top-right corner (or right-click the system tray icon → **Settings**):
- **Translation Engine:** `Google Translate`, `Яндекс.Переводчик`, `Офлайн (Локальная база)`, or `Автовыбор (Smart Auto)`.
- **Always On Top:** Keep the main translator window above other windows.
- **Start with Windows:** Automatically launch Lingo on Windows sign-in.
- **Minimize to Tray on Close:** Clicking `×` hides Lingo to the system tray (releasing dictionary, OCR, and speech memory) instead of exiting.
- **Windows Explorer Context Menu:** Adds *Translate with Lingo* when right-clicking image files.

---

## System Requirements

- **OS:** Windows 10 (Version 1809 / Build 17763 or newer, 64-bit) or Windows 11 (64-bit).
- **Architecture:** x64 (`win-x64`).
- **RAM:** 512 MB available memory recommended.
- **Disk Space:** ~100–240 MB depending on the chosen package.
- **Prerequisite (Framework-Dependent builds only):** [.NET Desktop Runtime 10.0 (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

---

## Troubleshooting

- **"To run this application, you must install .NET Desktop Runtime":** You launched a `FrameworkDependent` build on a PC without `.NET Desktop Runtime 10.0 (x64)`. Either install the **x64 .NET Desktop Runtime 10.0** from Microsoft, or download a `SelfContained` build of Lingo.
- **OCR does not recognize a specific language in Photo Translation:** Lingo uses the built-in Windows OCR engine (`Windows.Media.Ocr`). Make sure the language pack for that language is installed in **Windows Settings → Time & Language → Language & Region**.
- **`Alt + Q` or `Ctrl + Alt + T` does not respond:** Ensure another running app has not globally reserved the same shortcut, or check that Lingo is running in the system tray. When selecting text inside elevated (Admin) apps, run Lingo with matching privileges if Windows UIPI blocks `Ctrl+C` capture.
- **Where to reset settings:** Delete `%APPDATA%\Lingo\settings.json` while Lingo is closed and restart the application.

---

## Build from Source

Requirements: Windows 10/11 (x64), [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), and optionally [Inno Setup 6](https://jrsoftware.org/isdl.php) for `.iss` installers.

```bash
git clone https://github.com/ydzeew-max/Lingo.git
cd Lingo
dotnet build Lingo.csproj -c Release
```

Run headless quality tests:
```bash
dotnet run --project Tests/Phase4QualityTests.csproj -c Release
```

Publish commands:
```bash
# Portable Self-Contained Single EXE
dotnet publish Lingo.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/publish-sc-exe

# Portable Framework-Dependent Single EXE
dotnet publish Lingo.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/publish-fd-exe

# Portable Self-Contained Folder (for ZIP / Setup)
dotnet publish Lingo.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o artifacts/staging/LINGO-1.4.0-Portable-SelfContained

# Portable Framework-Dependent Folder (for ZIP / Setup)
dotnet publish Lingo.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o artifacts/staging/LINGO-1.4.0-Portable-FrameworkDependent
```

---

## License

MIT License. See [LICENSE](LICENSE) for details.
