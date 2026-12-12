# Changelog

All notable changes to Dismantle are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/),
and version numbers follow [Semantic Versioning](https://semver.org/).

## [1.0.3] - 2026-12-12

### Changed
- **New logo**: five lines of a paragraph on a dark tile, and only one of them is lit, which is what Dismantle
  does. While dimming is off, the tray icon shows the same lines in grey. Small sizes (16 to 40 px, for the
  tray, menus and Explorer) are drawn pixel by pixel from their own designs, so they stay sharp.
- The logo in the settings window and in About is drawn at the screen's scale, and window icons include every
  size, so the title bar and the taskbar no longer show a shrunk, blurry logo.

## [1.0.2] - 2026-12-12

Faster and lighter in use; nothing changes in how Dismantle looks or works.

### Added
- `dismantle --dev dev uia` checks the element chain with and without the UI Automation cache on a test window in a
  second process, off screen.

### Changed
- Text mode checks the screen with one reused capture buffer instead of allocating about 26 MB every 0.35 s, so
  .NET garbage collection no longer pauses the overlay while you read. Each text recognition makes one image copy
  less.
- Element mode gets each element's rectangle, type and name together with the element (one UI Automation request
  instead of four or five), about 20 fewer calls to the program under the mouse for a typical chain.
- The render loop, the text recognition loop and the profile preview no longer allocate memory on every frame.

### Fixed
- `$x = dismantle start` (or `dismantle start | ...`) no longer waits until the tray app quits.
- Screen captures wait until Windows has finished copying the pixels before reading them.

## [1.0.1] - 2026-12-11

### Added
- **Black or white dimming**: a Black / White switch in each profile (Settings > Profiles, next to the dimming
  strength) and in the tray menu under Dimming. The dim color list in "More options" has white too.
- **Any key as the Dismantle key**: Settings > Keyboard & mouse > "Other key…", then press the key. Keys you type
  with (letters, digits, space, punctuation, Enter, Tab, Backspace, Esc, arrows) are refused. The list also offers
  Caps Lock, and `dismantle config set dismantleKey` accepts names such as LeftCtrl, RightAlt or F5.
- Every release also has `Dismantle-setup.exe` and `Dismantle-win-x64-portable.zip`, so
  `https://github.com/dismantle-app/dismantle-windows/releases/latest/download/Dismantle-setup.exe` always downloads the
  newest installer.
- `dismantle --dev dev bench` measures how long the profile preview in Settings takes to draw a frame.

### Changed
- **New logo**: one calm ribbon of warm light on a slate tile, simpler and easier to see in the tray. The app icon,
  tray icon, windows, installer, README and social preview use it.
- Default profiles that were never renamed follow the app language: switching the language, or starting with
  settings saved in another language, translates their names. Renamed profiles keep their names.
- "Outlined spotlight" is the first default profile (<kbd>Right Ctrl</kbd> + <kbd>1</kbd>) and the one a new
  install starts with. Existing profile lists keep their order.
- The profile preview in Settings draws 2 to 4 times faster (on all processor cores), so moving a slider or the
  mouse over it no longer stutters, even in a wide window at 150% scaling.
- The tray submenu "Dimming strength" is now "Dimming", because it also holds Black / White.

### Fixed
- The on-screen hint no longer flickers while you resize the bright area with the Dismantle key and the wheel or by
  dragging: it stays in place and only its text changes.
- A Dismantle key that isn't Ctrl, Shift, Alt or Windows (Menu, Insert, Scroll Lock, Caps Lock, F13…) no longer also
  does its usual job, such as opening the context menu or switching insert mode.

## [1.0.0] - first public release

### Focus modes
- **Text under mouse**: lights up the line, sentence or paragraph under the pointer, in any app, using the OCR built
  into Windows. <kbd>Right Ctrl</kbd> + <kbd>↓</kbd> / <kbd>↑</kbd> steps through the text without touching the mouse.
- **Element under mouse**: a paragraph, image, table, cell, list item or button, using UI Automation. The wheel picks
  a bigger or smaller element.
- **Spotlight**, **reading ruler** and **active window** modes.
- Profiles with their own look (dim color and strength, rounded corners, soft edge, outline, glow) and shortcuts
  <kbd>Right Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd>.

### Text recognition
- Sentence endings understand abbreviations in English, Polish, German, French, Spanish, Italian and Russian,
  as well as initials, numbers, ellipses, quotes and list items.
- Paragraphs are separated by spacing, first-line indents and headings.
- Very small text is recognized again at 2× zoom for much better accuracy.
- OCR runs only when needed (new area, scrolling, changed text) to keep CPU use low.

### Interface
- Settings window in the Windows 11 style, light or dark, with a live preview that uses the same math as the overlay,
  and a layout that adapts to narrow windows.
- A two-minute quick tour on first start: try the key, see the modes, choose autostart.
- Windows 11-style tray menu and on-screen hints.
- Seven languages: English, Polski, Deutsch, Français, Español, Italiano, Русский.

### Command line and diagnostics
- `dismantle` command line (`Dismantle.com`) covering every function: dimming, modes, profiles, settings, OCR and
  UI Automation diagnostics, window snapshots, logs, crash reports; `--json` output and stable exit codes.
- Error catalog (DSMxxxx) with hints; errors and log entries point to the source file and line.
- Log in text and JSON Lines with levels per category; crash reports with app state and recent log entries.
- Developer mode with fail-fast, `dismantle doctor` (environment check) and `dismantle selftest`.
- `config validate` reports every problem in config.json with JSON path, line, column and a fix.
- `ocr file --json` lists every sentence with the rectangles the text mode lights up (the README animation in
  `docs/demo/` is made from them).

### License
- Free for personal and noncommercial use under the PolyForm Noncommercial License 1.0.0; commercial use needs a
  paid license.

### Under the hood
- GPU overlay (Direct3D 11 + DirectComposition): click-through, per-monitor DPI, no CPU use while idle.
- Resources are created on demand and released when unused; about 10 MB of RAM while waiting in the tray.
- Installer (per user, no admin rights) and a portable zip; the installer can close a running copy cleanly.
