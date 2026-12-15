# QuickShot

A fast, lightweight screenshot tool for Windows that lives in the system tray. Press a key, drag over what you want, then save it as PNG or JPG, copy it, or get a shareable temporary link. Each of these takes one click or one key.

## Screenshots

**Editor:** after a capture, save, copy, get a temporary link, pin, extract text or translate in one click.

![QuickShot editor with toolbar: Save, Copy, Get temp link, Pin, Text, Translate and annotation tools](docs/demo-editor.jpg)

**Explain:** one click describes what is in a screenshot, even a photo with no text.

![QuickShot Explain describing a photo of a stone Mazu statue in front of a Chinese temple](docs/demo-explain.jpg)

**Ask (new in 1.4.0):** type a question about the screenshot. Tick the Exa option when the answer may need outside facts, and the answer comes back with clickable sources.

![QuickShot Ask answering who made the statue of David, why, and where it is](docs/demo_4.jpg)

**Tray menu:** every capture mode and its hotkey, one right-click away.

![QuickShot tray menu listing capture modes and hotkeys](docs/demo-tray-menu.jpg)

## Download & install

1. Download **`QuickShot-Setup-1.4.0.exe`** from the [Releases](https://github.com/programmer007007/QuickShot/releases) page.
2. Run it and follow the wizard. No admin rights are needed; it installs for the current user by default.
   - Optional: **Create a desktop shortcut**
   - Optional: **Start QuickShot when Windows starts**
3. QuickShot starts in the tray (the blue viewfinder icon). Press **Ctrl+PrintScreen** to take your first screenshot.

The installer bundles the .NET runtime, so there is nothing else to install. Uninstall from **Settings → Apps** or the Start-menu entry; this also removes the startup entry.

**Requirements:** Windows 10 (1809) or newer, Windows 11, x64.

---

## Features

### Capture modes
| Mode | Default hotkey | What it does |
|---|---|---|
| **Region** | `Ctrl+PrintScreen` | Freezes the screen; drag to select an area, or click a window to capture just that window |
| **Full screen** | `PrintScreen` | Captures all monitors at once |
| **Active monitor** | `Shift+PrintScreen` | Captures the monitor the mouse is on |
| **Window** | `Alt+Shift+PrintScreen` | Hover to highlight a window, click to capture it (borders are trimmed cleanly) |
| **Repeat last region** | `Ctrl+Alt+PrintScreen` | Re-captures the exact same area as last time, with no selection needed |
| **Open QuickShot** | `Ctrl+Alt+Shift+S` | Shows the main window |

- **Delayed capture:** 3, 5 or 10 seconds, with an on-screen countdown (Esc cancels). Useful for menus and tooltips.
- **Optional mouse cursor** in the screenshot.
- **Multi-monitor and high-DPI aware.** Works across monitors with different scaling and captures at full physical resolution.
- **One-click tray capture:** left-click the tray icon to start a region capture.

### Selection overlay
- The screen is frozen and dimmed; the selected area stays bright, with a live **W × H** size label.
- **Magnifier:** 8× zoom with a pixel grid, cursor coordinates and the colour under the cursor (`#RRGGBB`).
- **Window snapping:** hovering highlights the window under the cursor, and a single click captures it.
- **Release to capture:** releasing the mouse finishes the selection; there is no extra confirm click.
- **Keyboard:**

  | Key | Action |
  |---|---|
  | Arrows | Nudge the cursor 1 px (`Shift` for 10 px) |
  | `F` / `Space` | Capture the whole monitor |
  | `A` | Capture all screens |
  | `C` | Copy the colour under the cursor as hex |
  | `M` | Toggle the magnifier |
  | `Enter` | Confirm |
  | `Esc` / right-click | Cancel |

### Editor
After a capture, the editor opens. It asks what you want to do, and every main action is one click or one key:

| Action | Key | Description |
|---|---|---|
| **Save** | `Enter` / `Ctrl+S` | Saves to your screenshots folder in the selected format |
| **PNG \| JPG** toggle | — | Sits right next to Save; JPG shows a quality picker (70–100) |
| **Save As…** | `Ctrl+Shift+S` | Choose the folder, name and format (PNG, JPG or BMP). Opens in the folder you last saved to with Save As |
| **Copy** | `Ctrl+C` | Copies the image to the clipboard (keeps transparency for apps that support PNG) |
| **Get temp link** | `Ctrl+U` | Uploads to a temporary host and copies the link to the clipboard; Copy and Open buttons appear |
| **Temp file** | `Ctrl+T` | Saves to the temp folder and copies the file path and the file itself (paste straight into Explorer or chat apps) |
| **Pin** | `Ctrl+P` | Pins the screenshot on top of all windows |
| **Text (OCR)** | `Ctrl+O` | Extracts the text from the image (Windows built-in OCR) and copies it |
| **Translate** | `Ctrl+Shift+O` | Reads the text with a vision model and shows an English translation |
| **Explain** | `Ctrl+Shift+E` | Describes what the image is about and what is in it |
| **Ask** | `Ctrl+Shift+A` | Lets you ask a question about the image; optionally uses Exa web search |
| **Discard** | `Esc` | Closes the editor (asks first if you have unsaved annotations) |

Save, Save As and Copy close the editor automatically. Tick **Keep open** to stay in it.

#### Translate to English
**Translate** sends the screenshot to the AI provider you configure and gets back the detected language,
the original text and an English translation in one request. Because a vision model reads the image
directly, it does not need language packs installed, and it works with any language (or mix of languages)
the model can read. It also avoids the transcription errors that local OCR can introduce on small,
stylised or mixed-language text.

- The result opens in a panel under the toolbar: **Copy English**, **Show original**, **Hide**.
- While translating, **Cancel** (or `Esc`) stops the request.
- If no provider is configured, QuickShot offers to open **Settings → Translation**.
- Screenshots are sent to the selected provider only when you click **Translate**, **Explain** or **Ask**.

![QuickShot editor showing an English translation of Chinese screenshot text](docs/translation-panel.png)

#### Explain the image
**Explain** sends the screenshot to the same AI provider and asks for a plain-English description:
what kind of screen, document or scene it is, what the main objects or subjects are, what the visible
text means (including any non-English text), and other notable details. It works for photos, charts,
diagrams, UI screens and pages, not just text.

- The result appears in the same panel with a single **Copy explanation** button.
- While explaining, **Cancel** (or `Esc`) stops the request.
- Both **Translate** and **Explain** use the provider configured under **Settings → Translation**.

![QuickShot editor showing an explanation of a screenshot](docs/explain-panel.png)

It also works on photos with no text. Here it identifies a statue of Mazu and describes the temple behind it:

![QuickShot Explain describing a photo of a stone Mazu statue in front of a Chinese temple](docs/demo-explain.jpg)

#### Ask about the image
**Ask** opens a question box under the toolbar. Type anything about the screenshot and press **Ask** (or
`Ctrl+Enter`). The same vision model answers using what it can see in the image, and you can edit the
question and ask again without reopening the panel.

- Tick **Search the web with Exa** before asking when the answer might need outside facts — for example
  "who is this statue?", "is this product still supported?" or "where is this building?". The model first
  decides whether a web search is actually needed and writes a few focused search queries. QuickShot runs
  those through [Exa](https://exa.ai) and sends the results back to the model, which cites them as `[1]`,
  `[2]`, … under the answer. If the image is enough to answer, Exa is not called.
- Grounded answers list their **Sources** under the answer as clickable links. **Copy answer** copies the
  answer together with those source links.
- Exa is optional. Add an Exa API key under **Settings → Translation → Web search for Ask (Exa)**. You can
  get a key from the [Exa dashboard](https://dashboard.exa.ai/api-keys). Only the question and the short
  search queries are sent to Exa; the screenshot itself stays with your AI provider.
- While asking or searching, **Cancel** (or `Esc`) stops the request. A failed request offers **Retry** and
  **Settings**.
- Ask uses the provider configured under **Settings → Translation**, just like Translate and Explain.

Here it answers who the sculpture shows, who made it, why, and where it is. With the Exa option ticked, the
model decided the image was enough on its own (“Answered from the image”), so no web search was run:

![QuickShot Ask answering who made the statue of David, why, and where it is](docs/demo_4.jpg)

#### Annotation tools
| Tool | Key | Tool | Key |
|---|---|---|---|
| Select / move | `V` | Pen (freehand) | `P` |
| Rectangle | `R` | Highlighter | `H` |
| Highlight box (filled) | `B` | Text | `T` |
| Ellipse | `E` | Numbered steps (1, 2, 3…) | `N` |
| Line | `L` | Blur | `U` |
| Arrow | `A` | Pixelate | `X` |
| Crop | `C` | | |

- **Colour and size:** 8 quick colour swatches plus a custom colour picker, and an adjustable stroke size.
- **Constrain:** hold `Shift` for perfect squares and circles, and to snap lines to 15° steps.
- **Undo / redo:** unlimited, with `Ctrl+Z` / `Ctrl+Y`.
- **Delete:** `Del` removes the selected annotation.
- **Zoom & pan:**

  | Input | Action |
  |---|---|
  | Mouse wheel (or `Ctrl+wheel`) | Zoom around the cursor |
  | `Shift+wheel` | Scroll sideways |
  | `Ctrl+0` | Fit to window |
  | `Ctrl+1` | 100% |
  | Middle-drag or `Space`+drag | Pan |

- **Drag out:** `Alt`+drag the image to drop it into another app as a file.
- **Status bar:** shows the image size, zoom, format and the last saved file or link. Click it to open the file or link.

### Pinned screenshots
- **Always on top:** borderless, with a drop shadow, so you can keep a reference image beside your work.
- **Move:** drag it anywhere.
- **Zoom:** mouse wheel (25–400%).
- **Transparency:** `Ctrl+wheel` (20–100%).
- **Close:** double-click or `Esc`.
- **Right-click menu:** Copy, Save As, Zoom 100%, Opacity, Close, Close all pins.

### Temporary share links
- **One-click upload:** uploads the screenshot to an anonymous temporary file host and puts the link on your clipboard.

| Host | Link lifetime |
|---|---|
| **tmpfiles.org** (default) | About 60 minutes |
| **Litterbox** (litterbox.catbox.moe) | 1 h, 12 h, 24 h or 72 h (your choice) |
| **0x0.st** | Uploads currently disabled by the host |

- **Open in browser:** optionally opens the link right after upload.
- **History:** every link is kept in history, so you can copy it again later.

> Anyone with the link can view the image until it expires. Don't upload anything sensitive.

### After-capture behaviour
Choose what happens right after you take a screenshot:
- **Open editor:** ask to save, copy or get a link (default).
- **Save + copy automatically:** no window at all; a notification shows the saved file.
- **Copy to clipboard only.**
- **Upload & copy temp link:** the fastest way to share.

### Main window
- **Capture buttons:** one click each for Region, Window, Full screen, Monitor and Last region, with their hotkeys shown.
- **Quick options:** delay (0 / 3 / 5 / 10 s), PNG / JPG format, and the after-capture action. They are saved instantly.
- **Recent captures:** thumbnails and links.
  - Double-click to reopen a capture in the editor.
  - Right-click to copy the image, path or link, get a temp link, show it in its folder, or remove it.
- **Drag & drop:** drop any image file on the window to open it in the editor.
- **Close to tray:** closing the window keeps QuickShot running in the tray.

### Tray icon
- **Click:** left-click starts a region capture; double-click opens the main window.
- **Right-click menu:**
  - every capture mode
  - Capture with delay
  - Open image in editor
  - Pin image from clipboard
  - Open screenshots folder
  - Settings
  - Start with Windows
  - Exit

### Settings
- **General:**
  - start with Windows, start minimized
  - capture sound, notifications
  - include cursor, magnifier
  - copy to clipboard after every capture
  - default delay, after-capture action

  ![Settings, General tab: startup, sound, notifications, cursor, magnifier, delay and after-capture action](docs/settings-general.png)

- **Output:**
  - **Save folder:** default `Pictures\QuickShot`.
  - **Format:** PNG, JPG or BMP, with a JPG quality setting.
  - **Open folder after save.**
  - **File name pattern**, with a live preview. It defaults to `QuickShot_{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}`. Available tokens:

    | Token | Meaning |
    |---|---|
    | `{yyyy}` `{MM}` `{dd}` `{HH}` `{mm}` `{ss}` `{fff}` | Date and time |
    | `{mode}` | Capture mode |
    | `{window}` | Window title |
    | `{process}` | Process name |
    | `{w}` `{h}` | Width and height |
    | `{counter}` | Auto-incrementing number |

  ![Settings, Output tab: save folder, file name pattern with preview, format and JPG quality](docs/settings-output.png)

- **Hotkeys:**
  - **Change a hotkey:** click a box and press the new combination.
  - **Clear a hotkey:** the × button, `Backspace` or `Del`.
  - **Reset to defaults.**
  - Duplicate combinations are flagged.
  - If another app already uses a combination, QuickShot tells you which one.

  ![Settings, Hotkeys tab: one box per capture mode, with clear buttons and Reset to defaults](docs/settings-hotkeys.png)

- **Upload:** choose the host and the link lifetime, and optionally open the link in the browser after upload.

  ![Settings, Upload tab: Litterbox, tmpfiles.org or 0x0.st, link lifetime and open-in-browser option](docs/settings-upload.png)

- **Translation:** choose the provider, model, base URL and API key used by **Translate**, **Explain** and **Ask**.
  - Built-in providers: **OpenRouter, OpenAI, Anthropic (Claude), Google Gemini, Groq, Mistral AI,
    DeepSeek, xAI (Grok), Together AI, Cerebras, Ollama** (local), and any **custom OpenAI-compatible**
    endpoint.
  - **Test connection** sends a tiny generated image ("Hola mundo") and reports the translated result.
  - API keys are encrypted with Windows DPAPI (current-user scope) and stored in
    `%AppData%\QuickShot\translation-secrets.dat`; they are never written to `settings.json`.
  - For Ollama, pull a vision model first, for example `ollama pull qwen2.5vl:7b`.
  - A vision-capable model is required. The model and base URL can be edited if a provider changes
    its defaults.
  - **Web search for Ask (Exa):** optional Exa API key used when **Search the web with Exa** is ticked in
    the Ask panel. It is encrypted with Windows DPAPI and stored in the same local vault as the other keys.

  ![Settings, Translation tab: provider, model, API key, base URL, Test connection and the optional Exa key for Ask](docs/settings-translation.png)

- **About:** version, data and log folders (click to open), and the command-line options.

  ![Settings, About tab: version, data and log folder links and command-line help](docs/settings-about.png)

### Other
- **Single instance:** launching QuickShot again just brings up the running copy.
- **Notifications:** for saved files, copied links and errors. Clicking one opens the file or link.
- **Capture sound:** a camera-shutter sound, which you can turn off.
- **Crash-safe:** errors are logged and shown, and never take the app down.
- **Portable data:** settings, history and logs are stored in `%AppData%\QuickShot`.

### Command line
```
QuickShot.exe --capture region|window|fullscreen|monitor|last   # take a screenshot right away
QuickShot.exe --minimized                                       # start in the tray
QuickShot.exe --autostart on|off                                # enable/disable start with Windows
```

---

## Building from source

Requirements:
- .NET 8 SDK
- Inno Setup 6 or 7, for the installer

```powershell
dotnet build QuickShot.sln -c Release
dotnet test tests/QuickShot.Tests/QuickShot.Tests.csproj

# Tests + self-contained exe + installer -> artifacts\installer\QuickShot-Setup-<version>.exe
.\build.ps1 -Version 1.4.0 -Iscc "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

### Project layout
```
src/QuickShot/
  Core/       contracts, models, settings, paths, logging
  Capture/    screen capture, window detection, selection overlay
  Editor/     editor window, annotations, undo/redo, pins, OCR, AI result panel (translate / explain / ask)
  Services/   settings storage, global hotkeys, autostart, history, saving, uploads, notifications, translation
  UI/         tray icon, main window, settings window, capture workflow
tests/QuickShot.Tests/   xUnit tests
installer/QuickShot.iss  Inno Setup script
build.ps1                one-command release build
```
