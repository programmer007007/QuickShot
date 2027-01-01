# QuickShot

A fast, lightweight screenshot tool for Windows that lives in the system tray. Press a key, drag over what you want, then save, copy or share a temporary link in one click. Built-in AI can translate, explain or answer questions about any screenshot.

![QuickShot editor with toolbar: Save, Copy, Get temp link, Pin, Text, Translate, Explain, Ask and annotation tools](docs/main_img.jpg)

## Download & install

1. Download **`QuickShot-Setup-1.8.0.exe`** from the [Releases](https://github.com/programmer007007/QuickShot/releases) page.
2. Run it. No admin rights are needed, and the .NET runtime is bundled.
3. QuickShot starts in the tray. Press **Ctrl+PrintScreen** to take your first screenshot.

**Requirements:** Windows 10 (1809) or newer, x64.

## Features

- **Capture modes:** region, window, full screen, active monitor and repeat last region, each with a global hotkey. Optional delay (3/5/10 s) and mouse cursor. Multi-monitor and high-DPI aware.
- **Precise selection:** frozen screen, size label, 8× magnifier with colour picker, and one-click window snapping.
- **Editor:** save as PNG/JPG, copy, pin on top, extract text (OCR), and annotate with arrows, boxes, text, numbered steps, highlighter, blur, pixelate and crop. Unlimited undo.
- **Auto-copy:** every new screenshot goes straight to the clipboard, as the image or as a temp file with its path. Add an arrow, text or any other change in the editor and the changed version is copied again by itself. Choose which, or nothing, in Settings.
- **Recent screenshots:** the editor shows the last 50 screenshots as small previews at the right, newest on top. Click one (or press `Page Up` / `Page Down`) to switch; annotations on the others are kept while the window is open, and an orange dot marks unsaved ones. New screenshots arrive in the window that is already open. The files are kept for 7 days in `%TEMP%\QuickShot\Captures`. Each part can be switched off in Settings.
- **Clean up or save them together:** the × on a preview deletes that screenshot, **Clear all** deletes every kept one (both ask first), and **Save all** saves everything shown, with annotations, into one folder.
- **Group save:** click **Group save** in the editor (or `Ctrl+G`) and pick a folder. That screenshot and every one after it go to that folder with a single **Save**: the editor closes after each one and no notification pops up. Click **Stop group**, in the editor or the tray menu, to go back to the default folder.
- **Temporary share links:** one click uploads to an anonymous temp host (tmpfiles.org or Litterbox) and copies the link.
- **AI on screenshots** (bring your own API key: OpenRouter, OpenAI, Claude, Gemini, Ollama and more):
  - **Translate** any text in the image to English.
  - **Explain** what the image shows, including photos with no text.
  - **Ask** a question about the image, with optional [Exa](https://exa.ai) web search and clickable sources.
- **Pins and history:** pinned screenshots stay on top; recent captures and links are kept for reuse.
- **Private by default:** screenshots leave your PC only when you upload or use an AI action. API keys are encrypted with Windows DPAPI.

### AI in action

| Explain | Ask |
|---|---|
| ![Explain describing a photo of a stone Mazu statue](docs/demo-explain.jpg) | ![Ask answering who made the statue of David and where it is](docs/demo_4.jpg) |

## Default hotkeys

| Action | Hotkey |
|---|---|
| Region capture | `Ctrl+PrintScreen` |
| Full screen | `PrintScreen` |
| Active monitor | `Shift+PrintScreen` |
| Window | `Alt+Shift+PrintScreen` |
| Repeat last region | `Ctrl+Alt+PrintScreen` |
| Open QuickShot | `Ctrl+Alt+Shift+S` |

In the editor: `Enter` save · `Ctrl+G` group save · `Ctrl+C` copy · `Ctrl+U` temp link · `Ctrl+P` pin · `Ctrl+O` OCR · `Ctrl+Shift+O` translate · `Ctrl+Shift+E` explain · `Ctrl+Shift+A` ask · `Ctrl`+wheel zoom · wheel scroll · `Esc` discard.

All hotkeys can be changed in **Settings**.

## Settings

| General | Output | Hotkeys |
|---|---|---|
| ![General settings](docs/settings-general.png) | ![Output settings](docs/settings-output.png) | ![Hotkey settings](docs/settings-hotkeys.png) |
| **Upload** | **Translation (AI)** | **About** |
| ![Upload settings](docs/settings-upload.png) | ![AI provider and Exa settings](docs/settings-translation.png) | ![About](docs/settings-about.png) |

## Building from source

Requires the .NET 8 SDK, and Inno Setup 6 or 7 for the installer.

```powershell
dotnet test tests/QuickShot.Tests/QuickShot.Tests.csproj
.\build.ps1 -Version 1.8.0    # -> artifacts\installer\QuickShot-Setup-1.8.0.exe
```
