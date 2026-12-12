# AGENTS.md - working on Dismantle with an AI agent

Dismantle is a Windows tray app (C# / .NET 10, WinForms host + WPF windows, Direct3D 11 overlay) that dims the
screen except the part being read: a spotlight at the mouse, a ruler strip, text under the mouse (Windows OCR),
an element under the mouse (UI Automation) or the active window.

Everything the app can do is reachable from a **command line** with machine-readable output, stable exit codes,
an error catalog and logs that point to the source line. Use it to inspect, drive and test the app instead of
guessing.

## Ground rules

1. **Never touch the user's real instance or settings while testing.** Pass `--config-dir <scratch folder>` to
   every command (or set `DISMANTLE_CONFIG_DIR`). That folder gets its own `config.json`, logs, crash reports,
   single-instance mutex and command pipe, so a test instance runs next to the user's copy without talking to it.
2. **Don't change what is on the user's screen** unless they asked: `on`, `toggle`, `peek`, `wheel`, `osd`,
   `settings`, `tour`, `start --on` and `start --tour` dim the screen or open windows. Everything else is
   invisible. Before `start` on a fresh folder run `config set tourCompleted true` and `config set showOsd false`
   so no tour or hint appears.
3. **After changing code:** build, then `dismantle selftest` (must end with `0 failed`), then `dismantle doctor`.
4. Use `--json` when you parse output, and check the exit code.
5. Keep personal data (names, e-mails, paths with a user name) out of code, docs, logs you commit and screenshots.
   Crash reports already replace the profile path with `%USERPROFILE%`; the build maps source paths to `/_/`.

## Build and run

```powershell
dotnet build src/Dismantle                      # Debug build (developer mode is on by default)
$d = "src/Dismantle/bin/Debug/net10.0-windows10.0.22621.0/Dismantle.com"
& $d --config-dir "$env:TEMP\dm-test" selftest
powershell -ExecutionPolicy Bypass -File build/package.ps1   # release zip + installer in artifacts/
```

- `Dismantle.exe` without a command starts the tray app. With a command (`Dismantle.exe status`) it runs the CLI.
- `Dismantle.com` is the same program as a console app: terminals wait for it and show its output. Builds and
  publishes create it next to `Dismantle.exe` (target `DismantleConsoleLauncher*` in `Dismantle.csproj`). In
  bash, call it with the full path or `./Dismantle.com`; in PowerShell `dismantle` resolves to it when the folder
  is on PATH (the installer has an opt-in "Add to PATH" task).
- Installed copy: `%LOCALAPPDATA%\Programs\Dismantle\Dismantle.com`. Settings: `%APPDATA%\Dismantle`.

## A safe test session

```bash
D=src/Dismantle/bin/Debug/net10.0-windows10.0.22621.0/Dismantle.com
T="$TEMP/dm-test"                                   # any scratch folder
$D --config-dir "$T" -q config set tourCompleted true
$D --config-dir "$T" -q config set showOsd false
$D --config-dir "$T" start                          # waits until the app answers (default 20 s)
$D --config-dir "$T" status
$D --config-dir "$T" mode text                      # live change, nothing visible while dimming is off
$D --config-dir "$T" --json state                   # everything the app knows, as JSON
$D --config-dir "$T" logs tail -n 20 --level debug
$D --config-dir "$T" quit
```

## CLI reference

`dismantle help`, `dismantle help <command>` and `dismantle commands --json` (the full schema: arguments,
options, choices, examples, where each command runs) are the source of truth. Overview:

| Group | Commands |
|---|---|
| General | `help`, `version`, `commands`, `errors [code]`, `monitors`, `doctor`, `selftest` |
| Running app | `start [--on] [--tour] [--no-wait]`, `quit`, `ping`, `status`, `state`, `perf`, `settings [page]`, `tour`, `osd <title>` |
| Dimming | `on`, `off`, `toggle`, `peek [--ms]`, `pin [on\|off\|toggle]`, `axis [none\|vertical\|horizontal\|toggle]`, `mode [mode\|next] [--save]`, `unit [line\|sentence\|paragraph]`, `wheel <notches> [--shift]`, `next`, `prev`, `element level bigger\|smaller` |
| Profiles | `profile list`, `profile show [ref]`, `profile select <ref> [--keep-off]`, `profile set <field> <value> [--profile ref]`, `profile add <name> [--mode] [--copy-of] [--select]`, `profile rename`, `profile delete`, `profile move` |
| Settings | `config path`, `config show`, `config get <key>`, `config set <key> <value>`, `config schema`, `config validate [--file]`, `config reload`, `config reset --yes`, `language [code]`, `autostart [on\|off]` |
| Text and elements | `ocr languages`, `ocr at <x> <y> [--out] [--lang]`, `ocr file <image-or-folder> [--out] [--lang]`, `text`, `uia at <x> <y>`, `element`, `ui snapshot <dir> [--lang] [--theme]` |
| Logs and crashes | `logs path`, `logs tail [-n] [--level] [--cat] [--code] [--since] [--grep] [--follow]`, `logs level [level] [--cat] [--reset]`, `logs clear --yes`, `crashes`, `crashes show [id\|latest]` |
| Developer | `dev throw [unexpected\|assert\|crash\|background]`, `dev icon <ico>`, `dev bench` (profile preview frame time), `dev uia` (element chain cache check) - all need developer mode |

Global options: `--json`, `--quiet/-q`, `--verbose/-v` (debug log on stderr, full stacks), `--timeout <ms>`,
`--config-dir <dir>`, `--dev`, `--log <spec>`, `--no-color`, `--help/-h`.

Where commands run: *local* (in the CLI process: files, OCR on images, diagnostics), *instance* (in the running app
over the named pipe `Dismantle-7f3c2a1e-cli[-hash]`; fails with DSM1001 if nothing runs) or *hybrid* (the running
app if there is one, otherwise `config.json` directly - profile and settings edits work either way).

Profiles are referred to by number (1…N, the Dismantle key + number shortcut), exact name or a unique name prefix.
Setting values accept aliases and units: `opacity 80%`, `smoothing 70ms`, `mode ocr` (= text), `mode window`.

### Output contract

- Text by default; `--json` prints exactly one JSON object on stdout:
  `{"ok": true, "command": "...", "exitCode": 0, "data": ...}` or
  `{"ok": false, "command": "...", "exitCode": N, "error": {...}}`.
- stdout/stderr are UTF-8 when redirected (pipes, files).
- The error object: `code` (DSMxxxx), `name`, `message`, `hint` (what to do), `source` (repo-relative
  `file:line` that raised it), `member`, `data` (the values involved), `cause` (exception: `type`, `message`,
  `hresult` with a name, `origin` = first Dismantle frame as `file:line`, cleaned `stack`, `inner`), `exitCode`.

| Exit code | Meaning |
|---|---|
| 0 | success |
| 1 | the operation failed |
| 2 | wrong command, missing or invalid argument |
| 3 | no running Dismantle instance (for this settings folder) |
| 4 | the running instance did not answer in time |
| 5 | invalid data (config.json, value out of range, failed validation) |
| 6 | feature unavailable on this PC (OCR language, GPU, input hooks) |
| 7 | not possible in the current state (e.g. `next` outside text mode, `pin` while dimming is off) |
| 8 | profile, file or report not found |
| 10 | internal error in Dismantle (unexpected exception, failed assertion, failed selftest) |

## Errors

Every error has a stable code from the catalog in `src/Dismantle/Diagnostics/Errors.cs`
(`dismantle errors` lists them, `dismantle errors DSM4001` explains one and prints a grep command).
Areas: 1xxx command pipe, 2xxx CLI, 3xxx settings/profiles, 4xxx OCR/capture, 5xxx rendering/GPU,
6xxx keyboard/mouse hooks, 7xxx app state/UI Automation, 8xxx windows/translations, 9xxx internal bugs.

In code:

```csharp
throw Fail.Because(ErrorCodes.ProfileNotFound, $"Profile \"{name}\" does not exist.",
    hint: "Use the profile number from `dismantle profile list`.", data: new { name });
```

`Fail.Because` records the calling file and line automatically. Helpers that validate on behalf of a caller
(`ParsedArgs.Int/Require/Invalid`, `FieldDef.Parse`) pass the caller's location through, so `source` points at the
command or check, not at the helper. To add a code: append it to `ErrorCodes` with the next free number in its
area, an exit code, a one-sentence summary and a hint; `selftest` checks the catalog.

## Logging

- Files in the settings folder: `dismantle.log` (one line per entry, for people) and `dismantle.jsonl` (JSON
  Lines, for tools). Each rotates to `.1` at 2 MB / 4 MB. A 500-entry ring buffer goes into crash reports.
- Every entry carries time, level, category, message, optional error code, **source file:line and member**,
  thread, structured data and an exception (type, HRESULT, origin file:line, stack).
- Levels: trace, debug, info, warn, error, fatal. Categories: app, config, input, render, ocr, text, uia, ui, ipc,
  cli, loc, perf, dev.
- Choose levels with `DISMANTLE_LOG=info,ocr=trace` (or `--log` for one CLI call), or live in the running app:
  `dismantle logs level trace --cat ocr`, `dismantle logs level --reset`.
- Read: `dismantle logs tail -n 50 --level warn`, `--cat ocr`, `--code DSM4002`, `--since 10m`, `--grep text`,
  `--json`, `--follow`.
- Identical entries (same level, category and source) are limited to 5 per 10 s; the next one says how many
  were suppressed.

In code (category constants are in `LogCat`; caller file, line and member are added automatically):

```csharp
Log.Info(LogCat.Ocr, "OCR engine created", new { language, ms });
Log.Warn(LogCat.Render, "Falling back to WARP", data: new { hr }, ex: ex, code: ErrorCodes.GpuInitFailed.Id);
Log.Error(LogCat.Config, "Saving failed", ex, new { path }, ErrorCodes.ConfigWriteFailed.Id);
```

## Developer mode and fail-fast

| Variable | Effect |
|---|---|
| `DISMANTLE_DEV=1` (or `--dev`; default in Debug builds, `DISMANTLE_DEV=0` turns it off) | debug logging, log on the console for CLI calls, `dev` commands, strict mode by default |
| `DISMANTLE_STRICT=1/0` | strict mode: an unexpected exception crashes the app at once with a crash report, instead of being logged and survived |
| `DISMANTLE_NO_DIALOGS=1` | no error dialogs (default in developer mode) |
| `DISMANTLE_DEBUG_EXCEPTIONS=1` | log every first-chance exception (also ones that are caught) |
| `DISMANTLE_CONFIG_DIR=<dir>` | separate settings folder, logs and instance (same as `--config-dir`) |
| `DISMANTLE_SHOW_IN_CAPTURE=1` | let the overlay appear in screenshots (normally excluded so OCR does not see it) |

Patterns (`src/Dismantle/Diagnostics/Diag.cs`):

- `Diag.Unexpected(ex, LogCat.X, "what we were doing", data)` - an exception that means a bug. Logged as an error
  (DSM9001 or the given code); in strict mode rethrown, or - where throwing is impossible (keyboard hooks, render
  loop, background threads: `canThrow: false`) - the app crashes right after on the UI thread.
- `Diag.Expected(ex, LogCat.X, "why this is normal")` - an exception that can legitimately happen (a window closed
  while UI Automation read it). Trace level only.
- `Diag.Assert(condition, "message")` - the failing condition's source text is included automatically.
- Unhandled exceptions (WinForms, WPF, threads, tasks) write `crashes/crash-*.json`: version, commit,
  environment, app state, the error with `file:line`, and the last 150 log entries. Read with
  `dismantle crashes show latest`.
- `dismantle dev throw` raises a test error in the running app to check the whole chain.

## Where things are

| Path | What |
|---|---|
| `src/Dismantle/Program.cs` | entry point: `--config-dir`, developer mode, crash handling, CLI vs tray app |
| `src/Dismantle/DismantleApp.cs` | tray app start and shutdown; split into `DismantleApp.Actions.cs` (keys, trackers), `.Windows.cs` (settings, tour), `.Overlay.cs` (renderer, monitors), `.Tray.cs` (icon, menu) and `.Cli.cs` (API for the pipe, `State()`) |
| `src/Dismantle/Core/FocusController.cs` | what is bright: modes, profiles, axis lock, pin, peek, smoothing |
| `src/Dismantle/Rendering/` | Direct3D 11 + DirectComposition overlay (`Overlay.hlsl` draws the rounded, feathered holes) |
| `src/Dismantle/Text/` | screen capture, Windows OCR, `TextLayout` (lines → paragraphs → sentences), `TextTracker` |
| `src/Dismantle/Element/` | UI Automation element under the mouse |
| `src/Dismantle/Input/` | low-level keyboard/mouse hooks, the Dismantle key (tap / hold / chords) |
| `src/Dismantle/Config/` | `AppConfig`, `Profile`, `ConfigStore` (load/save/watch), `ConfigSchema` (fields, ranges, aliases), `ConfigValidator` |
| `src/Dismantle/UI/` | WPF settings window (`SettingsWindow.xaml.cs` + `.Profiles.cs` + `.General.cs`) and tour, tray menu, on-screen hints, shared pieces (`ModeButtons`, `Shortcuts`, `Brand` colors, `IconFactory` logo), `UiSnapshot` |
| `src/Dismantle/Localization/` | `Loc` and `<lang>.json` (en, pl, de, fr, es, it, ru - same keys and placeholders) |
| `src/Dismantle/Cli/` | CLI: parser and output (`CliCore`), dispatch (`CliApp`), commands (`Commands*.cs`), `Doctor`, `SelfTest` |
| `src/Dismantle/Ipc/` | instance names (mutex, events, pipe) and the JSON-lines pipe protocol |
| `src/Dismantle/Diagnostics/` | `Log`, log pipeline, error catalog, `ExceptionInfo`, `Diag`, `Dev`, `CrashReporter` |
| `build/` | `package.ps1` (zip + installer), `installer.iss`, `userpath.iss` + `test-userpath.iss` (PATH option) |
| `src/Dismantle/UI/IconFactory.cs`, `docs/brand/` | the logo (`logo.svg`, `logo-off.svg`, pixel designs for 16-40 px in `small/`); after changing it run `dismantle --dev dev icon src/Dismantle/Assets/Dismantle.ico` |
| `tests/test-page/` | HTML test page for OCR (render it to PNG and run `dismantle ocr file`) |
| `docs/demo/` | the README animation: `article.html` rendered by Edge, sentence rectangles from `dismantle ocr file --json`, frames by `make_demo_gif.py` (Python, numpy, Pillow) |

## Testing recipes

- **Sentence/paragraph detection:** render or capture a PNG, then
  `dismantle ocr file page.png --out out/ --json` - paragraphs, sentences, the line/sentence/paragraph at the
  biggest paragraph, plus annotated and "dimmed" preview images in `out/`. `ocr at <x> <y>` does the same on the
  live screen (it captures the screen, so only when the user agrees).
- **Settings files:** `dismantle config validate --file broken.json --json` lists every problem with JSON path,
  line, column, message and fix.
- **UI:** `dismantle ui snapshot out/ --lang de --theme dark` renders every settings page, the tour, the tray
  menu and hints offscreen to PNG files.
- **Element mode:** `dismantle uia at <x> <y>` lists the UI Automation chain and the level the app would pick.
- **Live state:** `dismantle --json state` (controller, bright areas, renderer, OCR, UIA, hooks, pipe, memory).
- **Environment problems:** `dismantle doctor` (Windows version, OCR languages, GPU, monitors, keyboard hook,
  UI Automation, config, running app, recent errors, crash reports).

## Conventions

- Code comments are in Polish (the existing codebase); identifiers, CLI output, log messages and error texts are
  in English. User-facing UI text goes through `Loc` and must exist in all 7 language files (`selftest` checks it).
- Messages should say what happened, with the values involved, and what to do next. Put variable data in `data`,
  not only in the message.
- Exceptions are never swallowed silently: use `Diag.Expected` (normal), `Diag.Unexpected` (bug) or rethrow.
- Commit messages (subject and body) are in English. Don't add `Co-Authored-By` lines or other AI attribution
  to commits.
- Keep idle resource use low: the app waits in the tray most of the time (lazy OCR engine, GPU device and WPF).
- Style is defined in `.editorconfig`. Before a commit, check for unused code and usings:

  ```powershell
  dotnet build src/Dismantle --no-incremental -p:EnforceCodeStyleInBuild=true -p:GenerateDocumentationFile=true "-p:NoWarn=CS1591%3BCS1570%3BCS1572%3BCS1573%3BCS1574%3BCS1587%3BWPF0001"
  dotnet format src/Dismantle style --diagnostics IMPORTS --verify-no-changes
  ```
