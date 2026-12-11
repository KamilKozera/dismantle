# Changelog

All notable changes to Dismantle are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/),
and version numbers follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Changed
- The profile preview in Settings draws 2 to 4 times faster: the dimming is computed on all processor cores, so
  moving a slider or the mouse over the preview no longer stutters, even in a wide window at 150% scaling. The
  heaviest default profile went from about 11 ms to about 3 ms per frame. `dismantle --dev dev bench` measures it.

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
