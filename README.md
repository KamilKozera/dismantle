<p align="center"><img src="docs/images/logo.png" width="88" alt=""></p>
<h1 align="center">Dismantle</h1>

<p align="center">
  <img src="docs/images/demo.gif" width="760" alt="Dismantle in action: the page is dimmed and only the sentence under the mouse stays bright, one sentence after another">
</p>

<p align="center">
  <b>Dims everything on your screen except what you're reading.</b><br>
  One line, one sentence, one paragraph at a time, in any app.
</p>

<p align="center">
  <a href="../../releases/latest"><b>Download for Windows</b></a> ·
  <a href="README.pl.md">Polski</a> ·
  <a href="CHANGELOG.md">What's new</a>
</p>

---

Walls of text pull your attention in every direction. Dismantle puts a soft, dark layer over the screen and
leaves a bright window only around what you're focusing on: the sentence under your mouse, a reading ruler,
a box that follows the pointer, a single table or image, or the window you're working in.

It was made for people with ADHD, and it helps anyone who studies, reads long documents or gets lost on busy pages.

- **Works everywhere** - browsers, PDFs, Word, OneNote, Notion, slides, chat apps, scanned documents.
- **One key** - tap <kbd>Right Ctrl</kbd> to focus, hold it to peek at the whole screen.
- **Private** - text recognition runs on your computer. No account, no telemetry, no internet needed.
- **Light** - the overlay is drawn by the graphics card, doesn't block the mouse, and uses no CPU when it's off.
- **7 languages** - English, Polski, Deutsch, Français, Español, Italiano, Русский.

## Focus modes

| Mode | What stays bright |
|---|---|
| **Text under mouse** | The **line**, **sentence** or **paragraph** under the pointer. Dismantle reads the screen with Windows' built-in text recognition (OCR), so it works in every app. <kbd>Right Ctrl</kbd> + <kbd>↓</kbd> / <kbd>↑</kbd> moves to the next or previous piece without touching the mouse. |
| **Element under mouse** | A paragraph, image, table, cell, list item or button, with exact edges from Windows UI Automation (the same information screen readers use). Scroll with <kbd>Right Ctrl</kbd> held to pick a bigger or smaller element (cell → row → table). |
| **Spotlight** | A rounded box that follows the mouse. Drag with <kbd>Right Ctrl</kbd> held to resize it. |
| **Reading ruler** | A horizontal strip as wide as the window, for reading line by line. |
| **Active window** | Only the window you're working in. |

<p align="center">
  <img src="docs/images/demo-paragraph.png" width="49%" alt="Paragraph mode">
  <img src="docs/images/demo-line.png" width="49%" alt="Line mode">
</p>

Every mode can be saved as a **profile** with its own look: dim color and strength, rounded corners, a soft edge,
an outline or a glow. The first nine profiles have shortcuts: <kbd>Right Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd>.

## Screenshots

<table>
  <tr>
    <td><img src="docs/images/settings-home.png" alt="Settings: Home page"></td>
    <td><img src="docs/images/settings-profiles-dark.png" alt="Settings: Profiles page with live preview, dark theme"></td>
  </tr>
  <tr>
    <td align="center">Settings follow the Windows 11 style, light or dark</td>
    <td align="center">Profiles with a live preview you can try with the mouse</td>
  </tr>
  <tr>
    <td><img src="docs/images/tour-key.png" alt="Quick tour: try the Dismantle key"></td>
    <td align="center"><img src="docs/images/tray-menu.png" alt="Tray menu"><br><br><img src="docs/images/osd.png" alt="On-screen hint"></td>
  </tr>
  <tr>
    <td align="center">A two-minute tour on first start</td>
    <td align="center">Tray menu and on-screen hints</td>
  </tr>
</table>

## Install

Download the latest version from the [**Releases**](../../releases/latest) page:

- **`Dismantle-<version>-setup.exe`** - installer (recommended). Installs for the current user without admin rights,
  adds a Start menu shortcut and, if you want, a desktop shortcut and autostart. Uninstall it from *Windows Settings → Apps*.
- **`Dismantle-<version>-win-x64-portable.zip`** - portable version: unzip anywhere and run `Dismantle.exe`.

Both include everything they need; you don't have to install .NET.

**Requirements:** Windows 10 (version 2004 or newer) or Windows 11, 64-bit. The text mode needs a Windows language
with text recognition. It's usually installed together with your Windows display language; to add one, open
*Settings → Time & language → Language & region*.

> Dismantle isn't signed with a paid certificate yet, so Windows SmartScreen may say it "protected your PC".
> Click **More info → Run anyway**. You can always build it yourself from this repository.

## Quick start

1. Start Dismantle. A short tour opens the first time; the icon then waits in the tray next to the clock.
2. **Tap** <kbd>Right Ctrl</kbd>: everything except the area under the mouse dims. Tap again to turn it off.
3. **Hold** <kbd>Right Ctrl</kbd> to peek at the whole screen; let go to come back.
4. <kbd>Right Ctrl</kbd> + <kbd>M</kbd> switches modes, <kbd>Right Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd> switches profiles.
5. Right-click the tray icon for profiles, modes and **Settings**. Running `Dismantle.exe` again also opens the settings.

## Keyboard and mouse

Everything goes through one **Dismantle key**, <kbd>Right Ctrl</kbd> by default. It doesn't clash with
<kbd>Alt</kbd> shortcuts of tiling window managers or with <kbd>AltGr</kbd> letters. You can pick another key in the settings.

| Shortcut | Action |
|---|---|
| <kbd>Right Ctrl</kbd> (tap) | Turn dimming on or off |
| <kbd>Right Ctrl</kbd> (hold) | Peek at the whole screen; when dimming is off, dim for a moment |
| <kbd>Right Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd> | Switch profile |
| <kbd>Right Ctrl</kbd> + <kbd>M</kbd> | Next mode |
| <kbd>Right Ctrl</kbd> + <kbd>↓</kbd> / <kbd>↑</kbd> | Next / previous line, sentence, paragraph or element |
| <kbd>Right Ctrl</kbd> + <kbd>B</kbd> | Vertical lock: the bright area only moves up and down |
| <kbd>Right Ctrl</kbd> + <kbd>P</kbd> | Pin the bright area in place / release it |
| <kbd>Right Ctrl</kbd> + mouse wheel | Height. Text mode: line → sentence → paragraph. Element mode: bigger or smaller element |
| <kbd>Right Ctrl</kbd> + <kbd>Shift</kbd> + mouse wheel | Width; in ruler, text and element modes: dimming strength |
| <kbd>Right Ctrl</kbd> + drag | Stretch the bright area |
| Left-click the tray icon | Turn dimming on or off |

<kbd>M</kbd>, <kbd>B</kbd>, <kbd>P</kbd>, the arrows, the wheel and dragging only react while dimming is on. The rest of the
time <kbd>Ctrl</kbd> + those keys work in your apps as usual, and so do all other <kbd>Ctrl</kbd> shortcuts.

## How text recognition works

- Dismantle uses the OCR engine built into Windows. **Everything stays on your computer.**
- It captures a strip of the screen around the mouse, recognizes the lines, and groups them into paragraphs and
  sentences. Moving the mouse within that strip needs no new OCR; scrolling or changing the text triggers a fresh
  pass, while small animations (spinners, clocks, blinking cursors) don't, to save CPU.
- Sentence endings understand abbreviations in all seven languages (*e.g.*, *Dr.*, *np.*, *z. B.*, *p. ex.*, *т. е.*),
  initials, numbers, ellipses, quotes and list items. Paragraphs are separated by spacing, first-line indents and headings.
- Very small text (around 11 px) is automatically recognized again at 2× zoom, which makes it far more accurate.
- The dimming layer is hidden from screen capture so the OCR sees the real text. Side effect: screenshots and screen
  sharing don't show the dimming.

## Settings

Open them from the tray menu. Every change shows up immediately, both in the live preview and on the screen
(if dimming is on), and is saved automatically. **Undo changes** restores everything as it was when you opened the window.

All settings live in `%APPDATA%\Dismantle\config.json`. You can edit the file by hand. Dismantle reloads it as soon
as it's saved and keeps the previous settings if the file has a mistake.

<details>
<summary><b>Profile fields in config.json</b></summary>

Sizes are in logical pixels (at 125% scaling, 100 means 125 screen pixels).

| Field | Meaning | Example |
|---|---|---|
| `name` | Profile name | `"Reading ruler"` |
| `mode` | `Spotlight`, `Ruler`, `Text`, `Element` or `ActiveWindow` | `"Text"` |
| `textUnit` | Text mode: `Line`, `Sentence` or `Paragraph` | `"Sentence"` |
| `textPadding` | Space around the highlighted text or element | `6` |
| `width`, `height` | Size of the bright area | `760`, `200` |
| `offsetX`, `offsetY` | Shift relative to the pointer | `0`, `-40` |
| `cornerRadius` | Rounded corners | `18` |
| `feather` | Soft edge width (0 = sharp) | `28` |
| `dimColor`, `dimOpacity` | Dim color and strength (0-1) | `"#000000"`, `0.72` |
| `borderColor`, `borderWidth`, `borderOpacity` | Outline | `"#5AB4FF"`, `2`, `0.9` |
| `glow` | Glow around the bright area (0 = none) | `14` |
| `smoothing` | Motion smoothing in seconds (0 = instant) | `0.07` |
| `deadZone` | How far the mouse must move before the area follows | `3` |
| `axisLock` | `None`, `Vertical` or `Horizontal` | `"None"` |
| `monitors` | `All` or `CursorMonitor` | `"All"` |
| `rulerSpan` | `ActiveWindow`, `WindowUnderCursor` or `Monitor` | `"ActiveWindow"` |

General fields: `activeProfile`, `language` (`auto`, `en`, `pl`, `de`, `fr`, `es`, `it`, `ru`), `ocrLanguage`
(`auto` or a Windows language tag such as `en-US`), `dismantleKey` (`RightCtrl`, `RightShift`, `Apps`, `ScrollLock`,
`Pause`, `Insert`, `F13`…`F24`), `holdDelayMs`, `fadeMs`, `startEnabled`, `showOsd`.
</details>

<details>
<summary><b>Command line</b></summary>

Every function of Dismantle is also a command, handy for scripts, launchers and AI agents. Use `Dismantle.com`,
the console version next to `Dismantle.exe` (the installer can add it to PATH as `dismantle`):

```powershell
dismantle status                  # is it running, which mode and profile
dismantle on                      # turn dimming on (off, toggle, peek)
dismantle mode text               # spotlight, ruler, text, element, activeWindow, next
dismantle profile select 2        # like Right Ctrl + 2
dismantle profile set opacity 80%
dismantle config validate         # every problem in config.json with line, column and a fix
dismantle doctor                  # check OCR languages, GPU, keyboard hook, settings
dismantle logs tail --level warn  # recent log entries with their source line
dismantle help                    # all commands; `dismantle commands --json` for tools
```

Add `--json` for machine-readable output. Exit codes, error codes (`dismantle errors`), logs and the developer mode
are described in [AGENTS.md](AGENTS.md). Start options: `--on` (dimming on), `--tour` (quick tour).
`--config-dir FOLDER` (or `DISMANTLE_CONFIG_DIR`) uses a separate settings folder and instance, for example when testing.
</details>

<details>
<summary><b>Tip for tiling window managers (GlazeWM)</b></summary>

To keep the settings window floating, add this to `window_rules` in `~/.glzr/glazewm/config.yaml`:

```yaml
  - commands: ['set-floating']
    match:
      - window_process: { equals: 'Dismantle' }
```

The settings window also adapts to narrow tiles: the sidebar shrinks to icons and the profile list moves above the editor.
</details>

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet publish src/Dismantle -c Release -o dist
dist\Dismantle.exe
```

To build the portable zip and the installer (the installer needs [Inno Setup 6](https://jrsoftware.org/isinfo.php),
`winget install JRSoftware.InnoSetup`):

```powershell
powershell -ExecutionPolicy Bypass -File build/package.ps1
```

The files land in `artifacts/`. Pushing a tag such as `v1.0.0` makes the
[release workflow](.github/workflows/release.yml) build both packages and publish a GitHub release.

<details>
<summary><b>Project layout</b></summary>

```
src/Dismantle/
  Program.cs, DismantleApp.cs   start-up, single instance, tray, actions
  Config/                       profiles and config.json (load, save, live reload)
  Core/                         what stays bright, smoothing, axis lock, geometry
  Rendering/                    overlay windows and the Direct3D 11 + DirectComposition renderer, HLSL shader
  Input/                        low-level keyboard and mouse hooks, the Dismantle key
  Text/                         screen capture, Windows OCR, lines → paragraphs → sentences
  Element/                      element under the mouse (UI Automation)
  Localization/                 translations (one JSON file per language)
  UI/                           tray menu, on-screen hints, settings window, quick tour, shared styles
build/                          packaging script, Inno Setup installer
docs/brand/                     the logo: logo.svg, logo-off.svg, small/ (pixel designs, 16-40 px); the app draws it in UI/IconFactory.cs
docs/demo/                      the animation at the top of this page (make_demo_gif.py)
tests/test-page/                a page with tricky cases for the text mode
```
</details>

## Translations

Every language is a single JSON file in [`src/Dismantle/Localization`](src/Dismantle/Localization).
Fixes and new languages are very welcome; see [CONTRIBUTING.md](CONTRIBUTING.md).

## Privacy

Dismantle doesn't connect to the internet. It reads the screen only while the text mode is on, keeps the result in
memory, and never saves or sends it anywhere. Settings, logs and crash reports stay in `%APPDATA%\Dismantle`.

## License

Dismantle is free for personal use and for noncommercial organizations such as schools, charities and public
institutions, under the [PolyForm Noncommercial License 1.0.0](LICENSE).

**Commercial use** (for example in a company, or by an employee for their work) needs a paid license.
To get one, open an issue titled "Commercial license" or contact the author through
[GitHub](https://github.com/KamilKozera).

Dismantle uses [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) for Direct3D and DirectComposition,
plus the OCR and UI Automation APIs built into Windows. Their licenses are in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
