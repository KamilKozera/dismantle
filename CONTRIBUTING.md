# Contributing to Dismantle

Thanks for helping! Bug reports, ideas, translations and code are all welcome.

## Reporting a bug

Open an issue with:

- your Windows version and display scaling (for example *Windows 11 23H2, 150%*),
- the mode and profile you were using,
- what you expected and what happened instead,
- if it's about the text mode: a screenshot of the text (without anything private) or the output of
  `dismantle ocr file IMAGE --out FOLDER`,
- the output of `dismantle doctor`, and `dismantle logs tail --level warn` (or `dismantle crashes show latest`
  after a crash).

## Translations

Every language is one file in [`src/Dismantle/Localization`](src/Dismantle/Localization), named with a two-letter code
(`en.json`, `pl.json`, `de.json` …). [`en.json`](src/Dismantle/Localization/en.json) is the reference: every key in it
must exist in every other file.

**To fix a translation**, edit the file and open a pull request.

**To add a language:**

1. Copy `en.json` to `<code>.json` (for example `pt.json`) and translate the values. Keep the keys as they are.
2. Keep the placeholders: `{0}`, `{1}` are replaced with names (like the key name or a profile), and `{0:0}` with numbers.
3. Add the language to the list in [`Loc.cs`](src/Dismantle/Localization/Loc.cs) (`Languages`), using its own name
   (for example `("pt", "Português")`).
4. Add the code to `SatelliteResourceLanguages` in [`Dismantle.csproj`](src/Dismantle/Dismantle.csproj)
   and, if Inno Setup has a translation for it, to the `[Languages]` section of [`build/installer.iss`](build/installer.iss).
5. If the language has abbreviations that don't end a sentence (like *e.g.* or *z. B.*), add them to
   `NeverEndAbbreviations` in [`TextLayout.cs`](src/Dismantle/Text/TextLayout.cs).

Tips for good UI text:

- Use the words Windows uses in your language (for the tray, settings, toggles and keys).
- Keep it short and friendly. Many people read it while trying to concentrate.
- Check the result without installing anything:

  ```powershell
  dotnet build src/Dismantle -c Debug
  $env:DISMANTLE_CONFIG_DIR = "$env:TEMP\dismantle-test"
  src\Dismantle\bin\Debug\net10.0-windows10.0.22621.0\Dismantle.com ui snapshot "$env:TEMP\dismantle-ui" --lang pt --theme light
  ```

  This renders every page of the settings window, the tour and the tray menu to PNG files in that folder,
  so you can spot cut-off or awkward text.

## Code

- .NET 10, C#, WinForms for the tray and hooks, WPF for the settings window and the tour, Direct3D 11 for the overlay.
- Build with `dotnet build src/Dismantle`. Use `DISMANTLE_CONFIG_DIR` to test with a separate settings folder, so your
  own settings and the running copy stay untouched.
- After a change run `dismantle selftest` (translations, settings, sentence splitting, CLI, error catalog) and
  `dismantle doctor`. [AGENTS.md](AGENTS.md) describes the CLI, logs, error codes and the developer mode.
- Text-mode changes can be checked on images instead of the live screen:
  `dismantle ocr file IMAGE-OR-FOLDER --out OUTPUT-FOLDER [--lang LANG]` writes the recognized paragraphs and
  sentences, plus preview images of the dimming. [`tests/test-page`](tests/test-page) has a page with many tricky cases.
- Keep the app light: nothing should run in the background while dimming is off.
- Code comments are mostly in Polish (the project started that way); English comments are welcome in new code.

Dismantle is source-available under the [PolyForm Noncommercial License 1.0.0](LICENSE), and its author also
sells commercial licenses. By sending a contribution (code, translations, images or text), you confirm that you
have the right to do so and you grant the author a perpetual, worldwide, royalty-free license to use, change and
relicense it under any terms, including the PolyForm Noncommercial License and commercial licenses.
