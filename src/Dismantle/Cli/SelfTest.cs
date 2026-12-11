using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Ipc;
using Dismantle.Localization;
using Dismantle.Text;

namespace Dismantle.Cli;

/// <summary>
/// `dismantle selftest`: szybkie testy spójności bez ekranu, OCR i działającej aplikacji. Każda porażka mówi,
/// czego oczekiwano, co wyszło i gdzie szukać (plik, klucz, ścieżka JSON). Uruchamiaj po każdej zmianie kodu.
/// </summary>
internal static partial class SelfTest
{
    private sealed class TestResult
    {
        public required string Name { get; init; }
        public required string Area { get; init; }
        public bool Passed => Failures.Count == 0;
        public List<string> Failures { get; } = new();
        public string? Detail { get; set; }
        public double Ms { get; set; }
    }

    private sealed class Checker(TestResult result)
    {
        public void True(bool condition, string failure)
        {
            if (!condition) result.Failures.Add(failure);
        }

        public void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                result.Failures.Add($"{what}: expected {Show(expected)}, got {Show(actual)}");
        }

        public string? Detail
        {
            set => result.Detail = value;
        }

        private static string Show<T>(T value) => value switch
        {
            null => "null",
            string s => $"\"{s}\"",
            IEnumerable<string> list => "[" + string.Join(", ", list.Select(x => $"\"{x}\"")) + "]",
            _ => value.ToString() ?? "null",
        };
    }

    public static object Run(CommandContext ctx)
    {
        var tests = new (string Name, string Area, Action<Checker> Body)[]
        {
            ("translations: same keys in every language", "src/Dismantle/Localization/*.json", Translations),
            ("translations: same {n} placeholders", "src/Dismantle/Localization/*.json", Placeholders),
            ("texts: no long dashes, only a plain hyphen", "src/Dismantle/Localization/*.json, Cli/Commands*.cs, Diagnostics/Errors.cs, Config/ConfigSchema.cs", NoLongDashes),
            ("config: defaults survive save + load", "src/Dismantle/Config/ConfigStore.cs", ConfigRoundTrip),
            ("config: validator finds broken files", "src/Dismantle/Config/ConfigValidator.cs", Validator),
            ("config: every field formats and parses back", "src/Dismantle/Config/ConfigSchema.cs", SchemaRoundTrip),
            ("config: units, percentages and aliases", "src/Dismantle/Config/ConfigSchema.cs", SchemaParsing),
            ("config: default profile names follow the language", "src/Dismantle/Config/AppConfig.cs", DefaultProfileNames),
            ("text: sentences and abbreviations", "src/Dismantle/Text/TextLayout.cs", Sentences),
            ("text: paragraphs from line spacing", "src/Dismantle/Text/TextLayout.cs", Paragraphs),
            ("text: tile fingerprints match from an array and from native memory", "src/Dismantle/Text/ScreenCapture.cs", Fingerprints),
            ("input: any key you don't type with can be the Dismantle key", "src/Dismantle/Input/DismantleKeyHandler.cs", DismantleKeys),
            ("errors: catalog is consistent", "src/Dismantle/Diagnostics/Errors.cs", ErrorCatalog),
            ("cli: every command and example parses", "src/Dismantle/Cli/Commands*.cs", CommandExamples),
            ("log: JSON lines round-trip", "src/Dismantle/Diagnostics/LogPipeline.cs", LogRoundTrip),
            ("ipc: request/response round-trip", "src/Dismantle/Ipc/IpcProtocol.cs", IpcRoundTrip),
            ("diagnostics: exceptions point to file:line", "src/Dismantle/Diagnostics/ExceptionInfo.cs", StackTraces),
        };

        var results = new List<TestResult>();
        foreach (var (name, area, body) in tests)
        {
            var result = new TestResult { Name = name, Area = area };
            var sw = Stopwatch.StartNew();
            try { body(new Checker(result)); }
            catch (Exception ex)
            {
                var info = ExceptionInfo.From(ex);
                result.Failures.Add($"threw {info.Summary}{(info.Origin is null ? string.Empty : $" at {info.Origin}")}");
            }
            result.Ms = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            results.Add(result);
        }

        int failed = results.Count(r => !r.Passed);
        if (failed > 0)
        {
            ctx.ExitCode = ExitCodes.Internal;
            foreach (var r in results.Where(r => !r.Passed))
                Log.Error(LogCat.Dev, $"selftest failed: {r.Name}", data: new { area = r.Area, failures = r.Failures }, code: ErrorCodes.AssertionFailed.Id);
        }
        return new
        {
            passed = results.Count - failed,
            failed,
            tests = results.Select(r => new { name = r.Name, passed = r.Passed, ms = r.Ms, area = r.Area, detail = r.Detail, failures = r.Failures }).ToList(),
        };
    }

    public static string Render(JsonElement e)
    {
        var sb = new StringBuilder();
        foreach (var t in e.GetProperty("tests").EnumerateArray())
        {
            bool ok = t.GetProperty("passed").GetBoolean();
            sb.AppendLine($"[{(ok ? "pass" : "FAIL")}] {t.Str("name")}{(t.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? $" - {d.GetString()}" : string.Empty)}");
            if (!ok)
            {
                sb.AppendLine($"       where: {t.Str("area")}");
                foreach (var f in t.GetProperty("failures").EnumerateArray()) sb.AppendLine($"       - {f.GetString()}");
            }
        }
        sb.Append($"{e.Str("passed")} passed, {e.Str("failed")} failed");
        return sb.ToString();
    }

    // ---------------- Tłumaczenia ----------------

    private static void Translations(Checker c)
    {
        var en = Loc.StringsFor("en");
        c.True(en.Count > 50, $"en.json has only {en.Count} keys - is it embedded (Dismantle.csproj, EmbeddedResource Localization\\*.json)?");
        foreach (var (code, _) in Loc.Languages.Where(l => l.Code != "en"))
        {
            var other = Loc.StringsFor(code);
            var missing = en.Keys.Except(other.Keys).OrderBy(k => k).ToList();
            var extra = other.Keys.Except(en.Keys).OrderBy(k => k).ToList();
            var empty = other.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
            if (missing.Count > 0) c.True(false, $"{code}.json misses {missing.Count} key(s): {string.Join(", ", missing.Take(8))}");
            if (extra.Count > 0) c.True(false, $"{code}.json has {extra.Count} key(s) that en.json does not: {string.Join(", ", extra.Take(8))}");
            if (empty.Count > 0) c.True(false, $"{code}.json has empty text for: {string.Join(", ", empty.Take(8))}");
        }
        c.Detail = $"{Loc.Languages.Count} languages × {en.Count} keys";
    }

    [GeneratedRegex(@"\{(\d+)(?:[:,][^}]*)?\}")]
    private static partial Regex PlaceholderRegex();

    private static void Placeholders(Checker c)
    {
        var en = Loc.StringsFor("en");
        static string Holes(string text) => string.Join(",", PlaceholderRegex().Matches(text).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x));
        foreach (var (code, _) in Loc.Languages)
        {
            foreach (var (key, text) in Loc.StringsFor(code))
            {
                if (!en.TryGetValue(key, out var reference)) continue;
                var expected = Holes(reference);
                var actual = Holes(text);
                if (expected != actual)
                    c.True(false, $"{code}.json \"{key}\": placeholders {{{actual}}} but en.json has {{{expected}}}");
                try { _ = string.Format(System.Globalization.CultureInfo.InvariantCulture, text, Enumerable.Range(0, 10).Select(i => (object)i).ToArray()); }
                catch (FormatException) { c.True(false, $"{code}.json \"{key}\": not a valid format string (unescaped {{ or }}?): {text}"); }
            }
        }
    }

    /// <summary>Teksty programu bez długich pauz (U+2014, U+2013): tylko zwykły „-” (decyzja projektu).</summary>
    private static void NoLongDashes(Checker c)
    {
        static bool Bad(string? text) => text is not null && (text.Contains('\u2014') || text.Contains('\u2013'));
        int checkedTexts = 0;
        foreach (var (code, _) in Loc.Languages)
            foreach (var (key, text) in Loc.StringsFor(code))
            {
                checkedTexts++;
                if (Bad(text)) c.True(false, $"{code}.json \"{key}\" has a long dash: {text}");
            }
        foreach (var def in Commands.All)
        {
            var texts = new[] { def.Summary, def.Details }.Concat(def.Examples)
                .Concat(def.Args.Select(a => a.Help)).Concat(def.Options.Select(o => o.Help));
            foreach (var text in texts)
            {
                checkedTexts++;
                if (Bad(text)) c.True(false, $"`{def.Path}` has a long dash: {text}");
            }
        }
        foreach (var e in ErrorCode.All)
        {
            checkedTexts += 2;
            if (Bad(e.Summary) || Bad(e.Hint)) c.True(false, $"{e.Id} has a long dash in its summary or hint");
        }
        foreach (var f in ConfigSchema.ProfileFields.Concat(ConfigSchema.GeneralFields))
        {
            checkedTexts += 2;
            if (Bad(f.Description) || Bad(f.Accepts)) c.True(false, $"setting {f.Name} has a long dash in its description");
        }
        c.Detail = $"{checkedTexts} texts";
    }

    // ---------------- Ustawienia ----------------

    private static void ConfigRoundTrip(Checker c)
    {
        var original = AppConfig.CreateDefault();
        original.Normalize();
        var json = ConfigStore.ToJson(original);
        var loaded = ConfigStore.ParseText(json);
        c.Equal(json, ConfigStore.ToJson(loaded), "config.json after save → load → save");
        var validation = ConfigValidator.Validate(json);
        c.True(validation.Issues.Count == 0, $"default config has validation issues: {string.Join("; ", validation.Issues.Select(i => $"{i.Path}: {i.Message}"))}");
        c.Detail = $"{original.Profiles.Count} default profiles";
    }

    private static void DefaultProfileNames(Checker c)
    {
        var en = Loc.StringsFor("en");
        var pl = Loc.StringsFor("pl");
        var cfg = AppConfig.CreateDefault();
        c.Equal(en["profile.default.outlined"], cfg.Profiles[0].Name, "the first default profile");

        // Ustawienia z polskiej wersji: dwie nazwy domyślne po polsku, jedna zmieniona przez użytkownika.
        cfg.Profiles[0].Name = pl["profile.default.outlined"];
        cfg.Profiles[1].Name = pl["profile.default.spotlight"];
        cfg.Profiles[2].Name = "My own profile";
        cfg.ActiveProfile = cfg.Profiles[1].Name;
        cfg.Language = "en";
        c.True(cfg.TranslateDefaultProfileNames(), "Polish default names were not translated to English");
        c.Equal(en["profile.default.outlined"], cfg.Profiles[0].Name, "profile 1 after switching to English");
        c.Equal(en["profile.default.spotlight"], cfg.Profiles[1].Name, "profile 2 after switching to English");
        c.Equal("My own profile", cfg.Profiles[2].Name, "a renamed profile keeps its name");
        c.Equal(cfg.Profiles[1].Name, cfg.ActiveProfile, "the active profile follows the new name");
        c.True(!cfg.TranslateDefaultProfileNames(), "a second call renamed profiles again");
        c.Detail = "pl → en, renamed profiles kept";
    }

    private static void DismantleKeys(Checker c)
    {
        int allowed = 0;
        for (int vk = 1; vk < 255; vk++)
        {
            if (!DismantleKeyHandler.CanBeDismantleKey(vk) || !Enum.IsDefined(typeof(System.Windows.Forms.Keys), vk)) continue;
            var name = DismantleKeyHandler.KeyName(vk);
            c.True(DismantleKeyHandler.TryParseKey(name, out var back) && back == vk, $"key 0x{vk:X2} is saved as \"{name}\" but read back as 0x{back:X2}");
            allowed++;
        }
        foreach (var typing in new[] { "A", "M", "D1", "Space", "Return", "Escape", "Down", "NumPad1", "OemPeriod" })
            c.True(!DismantleKeyHandler.IsAllowedKey(typing), $"the typing key \"{typing}\" is accepted as the Dismantle key");
        foreach (var key in new[] { "RightCtrl", "LeftCtrl", "RightAlt", "CapsLock", "F5", "F13", "Insert", "Apps", "" })
            c.True(DismantleKeyHandler.IsAllowedKey(key), $"\"{key}\" is refused as the Dismantle key");
        c.Equal(0xA3, DismantleKeyHandler.ParseKey("A"), "a typing key in config.json falls back to Right Ctrl");
        c.Detail = $"{allowed} keys can be the Dismantle key";
    }

    private static unsafe void Fingerprints(Checker c)
    {
        // Odciski z tablicy .NET (obraz do OCR) i z pamięci natywnej (bufor zrzutu) muszą się zgadzać,
        // inaczej każde sprawdzenie "czy treść się zmieniła" widziałoby zmianę i uruchamiało OCR bez końca.
        const int w = 301, h = 97;
        var pixels = new byte[w * h * 4];
        new Random(7).NextBytes(pixels);
        var fromArray = Text.CapturedImage.Fingerprints(pixels, w, h);
        var native = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)pixels.Length);
        try
        {
            pixels.CopyTo(new Span<byte>(native, pixels.Length));
            var fromNative = Text.CapturedImage.Fingerprints(new ReadOnlySpan<byte>(native, pixels.Length), w, h);
            c.True(fromArray.AsSpan().SequenceEqual(fromNative), "fingerprints differ between a managed array and native memory");
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free(native);
        }
        pixels[(48 * w + 150) * 4] ^= 0xFF; // jeden piksel na siatce próbkowania (co 3. kolumna, co 2. wiersz)
        var changed = Text.CapturedImage.Fingerprints(pixels, w, h);
        int differing = 0;
        for (int i = 0; i < changed.Length; i++) if (changed[i] != fromArray[i]) differing++;
        c.Equal(1, differing, "tiles changed by one sampled pixel");
        c.Detail = $"{fromArray.Length} tiles, one changed pixel changes one tile";
    }

    private static void Validator(Checker c)
    {
        var good = ConfigStore.ToJson(AppConfig.CreateDefault());

        // 1. Ucięty plik → błąd składni z linią.
        var truncated = good[..(good.Length / 2)];
        var v1 = ConfigValidator.Validate(truncated);
        c.True(!v1.IsValid, "a truncated file is reported as valid");
        c.True(v1.Issues.Any(i => i.Code == ErrorCodes.ConfigSyntax.Id && i.Line > 0), "a truncated file gives no DSM3001 with a line number");

        // 2. Literówka w nazwie pola → ostrzeżenie z podpowiedzią.
        var typo = """{ "version": 4, "activeProfile": "A", "profiles": [ { "name": "A", "widht": 300 } ] }""";
        var v2 = ConfigValidator.Validate(typo);
        var unknown = v2.Issues.FirstOrDefault(i => i.Code == ErrorCodes.ConfigUnknownProperty.Id);
        c.True(unknown is not null, "unknown property \"widht\" is not reported");
        c.True(unknown?.Message.Contains("width", StringComparison.Ordinal) == true || unknown?.Hint?.Contains("width", StringComparison.Ordinal) == true,
            $"no \"did you mean width\" for \"widht\": {unknown?.Message} {unknown?.Hint}");
        c.Equal("$.profiles[0].widht", unknown?.Path, "JSON path of the unknown property");

        // 3. Zły typ wartości → błąd ze ścieżką i linią.
        var wrongType = "{\n  \"version\": 4,\n  \"activeProfile\": \"A\",\n  \"profiles\": [\n    { \"name\": \"A\", \"dimOpacity\": \"lots\" }\n  ]\n}";
        var v3 = ConfigValidator.Validate(wrongType);
        var bad = v3.Issues.FirstOrDefault(i => i.Severity == "error");
        c.True(!v3.IsValid, "dimOpacity \"lots\" is reported as valid");
        c.Equal("$.profiles[0].dimOpacity", bad?.Path, "JSON path of the invalid value");
        c.Equal(5, bad?.Line ?? 0, "line of the invalid value");

        // 4. Wartość poza zakresem → błąd z zakresem w treści.
        var range = """{ "version": 4, "activeProfile": "A", "profiles": [ { "name": "A", "width": 999999 } ] }""";
        var v4 = ConfigValidator.Validate(range);
        c.True(v4.Issues.Any(i => i.Path == "$.profiles[0].width" && i.Message.Contains("8000", StringComparison.Ordinal)),
            $"width 999999 gives no message with the allowed maximum: {string.Join("; ", v4.Issues.Select(i => i.Path + " " + i.Message))}");

        // 5. Aktywny profil, którego nie ma.
        var missing = """{ "version": 4, "activeProfile": "Nope", "profiles": [ { "name": "A" } ] }""";
        var v5 = ConfigValidator.Validate(missing);
        c.True(v5.Issues.Any(i => i.Path == "$.activeProfile"), "activeProfile \"Nope\" (no such profile) is not reported");

        // 6. Dwa profile o tej samej nazwie.
        var duplicate = """{ "version": 4, "activeProfile": "A", "profiles": [ { "name": "A" }, { "name": "a" } ] }""";
        c.True(ConfigValidator.Validate(duplicate).Issues.Any(i => i.Path.StartsWith("$.profiles[1]", StringComparison.Ordinal)), "duplicate profile names are not reported");
    }

    private static void SchemaRoundTrip(Checker c)
    {
        var profile = AppConfig.CreateDefault().Profiles[0];
        var config = AppConfig.CreateDefault();
        int count = 0;
        foreach (var (field, owner) in ConfigSchema.ProfileFields.Select(f => (f, (object)profile)).Concat(ConfigSchema.GeneralFields.Select(f => (f, (object)config))))
        {
            if (field.ReadOnly) continue;
            var value = field.Get(owner);
            var text = field.Format(value);
            object parsed;
            try { parsed = field.Parse(text); }
            catch (DismantleException ex)
            {
                c.True(false, $"{field.Name}: its own formatted value \"{text}\" does not parse: {ex.Error.Message}");
                continue;
            }
            field.Set(owner, parsed);
            var again = field.Format(field.Get(owner));
            c.Equal(text, again, $"{field.Name} after format → parse → set");
            count++;
        }
        c.Detail = $"{count} fields";
    }

    private static void SchemaParsing(Checker c)
    {
        object Parse(string field, string text) =>
            (ConfigSchema.FindProfileField(field) ?? ConfigSchema.FindGeneralField(field) ?? throw new InvalidOperationException($"no field {field}")).Parse(text);

        c.Equal(0.75, (double)Parse("dimOpacity", "75%"), "dimOpacity 75%");
        c.Equal(0.75, (double)Parse("opacity", "0,75"), "opacity (alias) 0,75");
        c.Equal(0.07, Math.Round((double)Parse("smoothing", "70ms"), 3), "smoothing 70ms");
        c.Equal(FocusMode.Text, (FocusMode)Parse("mode", "ocr"), "mode alias ocr");
        c.Equal(FocusMode.ActiveWindow, (FocusMode)Parse("mode", "window"), "mode alias window");
        c.Equal(FocusMode.Element, (FocusMode)Parse("mode", "uia"), "mode alias uia");
        c.Equal(FocusMode.Text, (FocusMode)Parse("mode", "TEXT"), "mode in capitals");

        foreach (var (field, text) in new[] { ("width", "99999"), ("dimOpacity", "1.5"), ("mode", "laser"), ("width", "wide") })
        {
            try
            {
                Parse(field, text);
                c.True(false, $"{field} = \"{text}\" was accepted");
            }
            catch (DismantleException ex)
            {
                c.Equal(ErrorCodes.ConfigInvalidValue.Id, ex.Error.Code, $"error code for {field} = \"{text}\"");
                c.True(ex.Error.Message.Contains(field, StringComparison.OrdinalIgnoreCase) || ex.Error.Message.Contains(text, StringComparison.Ordinal),
                    $"message for {field} = \"{text}\" names neither the field nor the value: {ex.Error.Message}");
            }
        }
        c.Equal("width", ConfigSchema.Closest("widht", ConfigSchema.ProfileFields.Select(f => f.Name)), "closest field to \"widht\"");
    }

    // ---------------- Tekst ----------------

    /// <summary>Syntetyczny akapit: słowa po 9 px na znak, linie co 26 px - tak jak z OCR.</summary>
    private static List<OcrLineInfo> MakeLines(double top, double left, double width, params string[] rows)
    {
        var lines = new List<OcrLineInfo>();
        double y = top;
        foreach (var row in rows)
        {
            var words = new List<OcrWordInfo>();
            double x = left;
            foreach (var word in row.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                double w = word.Length * 9;
                words.Add(new OcrWordInfo(word, new RectD(x, y, x + w, y + 18)));
                x += w + 6;
            }
            Debug.Assert(x - left <= width + 200);
            lines.Add(new OcrLineInfo(words));
            y += 26;
        }
        return lines;
    }

    private static List<string> SentencesOf(TextParagraph p)
    {
        var list = new List<string>();
        for (int start = 0; start < p.Words.Count;)
        {
            var (s, e) = TextLayout.SentenceAround(p, start);
            list.Add(string.Join(' ', p.Words.Skip(s).Take(e - s + 1).Select(w => w.Text)));
            start = e + 1;
        }
        return list;
    }

    private static void Sentences(Checker c)
    {
        var cases = new (string Name, string[] Rows, string[] Expected)[]
        {
            ("English titles and e.g.",
                ["Dr. Smith went home early because he was tired, e.g. after", "a long day at work. Then he slept until noon."],
                ["Dr. Smith went home early because he was tired, e.g. after a long day at work.", "Then he slept until noon."]),
            ("Polish abbreviations",
                ["To jest np. krótki test, tzw. próba działania programu. Drugie", "zdanie kończy się tutaj. Trzecie też!"],
                ["To jest np. krótki test, tzw. próba działania programu.", "Drugie zdanie kończy się tutaj.", "Trzecie też!"]),
            ("question, exclamation and quotes",
                ["Did it work? \"Yes!\" she said. It did."],
                ["Did it work?", "\"Yes!\" she said.", "It did."]),
            ("initials do not end sentences",
                ["The novel by J. R. Tolkien is long. Read it."],
                ["The novel by J. R. Tolkien is long.", "Read it."]),
        };
        foreach (var (name, rows, expected) in cases)
        {
            var lines = MakeLines(100, 50, 600, rows);
            var snap = TextLayout.Build(new RectD(0, 0, 1400, 600), lines, []);
            if (snap.Paragraphs.Count != 1)
            {
                c.True(false, $"{name}: expected 1 paragraph, got {snap.Paragraphs.Count}");
                continue;
            }
            var actual = SentencesOf(snap.Paragraphs[0]);
            if (!expected.SequenceEqual(actual))
                c.True(false, $"{name}: expected [{string.Join(" | ", expected)}], got [{string.Join(" | ", actual)}]");
        }
        c.Detail = $"{cases.Length} cases";
    }

    private static void Paragraphs(Checker c)
    {
        var first = MakeLines(100, 50, 600, "First paragraph has two lines of text that", "continue here and end here.");
        var second = MakeLines(100 + 26 * 2 + 30, 50, 600, "Second paragraph starts after a gap and", "has two lines too.");
        var snap = TextLayout.Build(new RectD(0, 0, 1400, 600), [.. first, .. second], []);
        c.Equal(2, snap.Paragraphs.Count, "paragraphs separated by a 30 px gap");

        var select = TextLayout.SelectAt(snap, 120, 100 + 26 * 2 + 30 + 9, TextUnit.Paragraph, 4);
        c.True(select?.Text.StartsWith("Second paragraph", StringComparison.Ordinal) == true, $"paragraph under the point: \"{select?.Text}\"");
        var line = TextLayout.SelectAt(snap, 120, 100 + 9, TextUnit.Line, 4);
        c.Equal("First paragraph has two lines of text that", line?.Text, "line under the point");
        var next = line is null ? null : TextLayout.Step(snap, line, +1, 4);
        c.Equal("continue here and end here.", next?.Text, "next line");
    }

    // ---------------- Błędy, CLI, dziennik, potok ----------------

    private static void ErrorCatalog(Checker c)
    {
        var all = ErrorCode.All;
        foreach (var g in all.GroupBy(e => e.Id).Where(g => g.Count() > 1)) c.True(false, $"duplicate error id {g.Key}");
        foreach (var g in all.GroupBy(e => e.Name).Where(g => g.Count() > 1)) c.True(false, $"duplicate error name {g.Key}");
        foreach (var e in all)
        {
            c.True(Regex.IsMatch(e.Id, @"^DSM\d{4}$"), $"{e.Id}: id must look like DSM1234");
            c.True(ExitCodes.Descriptions.ContainsKey(e.ExitCode), $"{e.Id}: exit code {e.ExitCode} has no description in ExitCodes.Descriptions");
            c.True(e.Summary.Length > 10 && e.Hint.Length > 10, $"{e.Id}: summary and hint must be real sentences");
            c.True(e.ExitCode != ExitCodes.Ok, $"{e.Id}: an error cannot use exit code 0");
        }
        c.Detail = $"{all.Count} codes";
    }

    private static void CommandExamples(Checker c)
    {
        int examples = 0;
        foreach (var def in Commands.All)
        {
            c.True(def.Summary.Length > 5, $"`{def.Path}` has no summary");
            c.True(def.Path == def.Path.ToLowerInvariant(), $"`{def.Path}` must be lower case");
            foreach (var arg in def.Args.SkipWhile(a => a.Required).Where(a => a.Required))
                c.True(false, $"`{def.Path}`: required <{arg.Name}> after an optional argument");
            foreach (var example in def.Examples)
            {
                examples++;
                var tokens = Tokenize(example);
                if (tokens.Count == 0 || tokens[0] != "dismantle")
                {
                    c.True(false, $"`{def.Path}` example must start with \"dismantle\": {example}");
                    continue;
                }
                tokens.RemoveAt(0);
                try
                {
                    GlobalOptions.Extract(tokens);
                    if (def.Path == "help") continue;
                    var parsed = CliParser.Parse(tokens);
                    c.Equal(def.Path, parsed.Command.Path, $"example \"{example}\" runs");
                }
                catch (DismantleException ex)
                {
                    c.True(false, $"example of `{def.Path}` does not parse: {example} → {ex.Error.Code} {ex.Error.Message}");
                }
            }
        }
        c.Detail = $"{Commands.All.Count} commands, {examples} examples";
    }

    /// <summary>Podział wiersza jak w powłoce: spacje rozdzielają, cudzysłowy grupują.</summary>
    private static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var ch in line)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (ch == ' ' && !quoted)
            {
                if (any) tokens.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(ch);
                any = true;
            }
        }
        if (any) tokens.Add(current.ToString());
        return tokens;
    }

    private static void LogRoundTrip(Checker c)
    {
        Exception error;
        try { throw new InvalidOperationException("round-trip test"); }
        catch (Exception ex) { error = ex; }
        var entry = new LogEntry
        {
            Seq = 42,
            Time = DateTimeOffset.Now,
            Level = LogLevel.Warn,
            Category = LogCat.Ocr,
            Message = "zażółć \"quotes\" \n newline",
            Code = "DSM4002",
            Source = "src/Dismantle/Text/TextTracker.cs:123",
            Member = "Loop",
            Thread = "OCR",
            Data = new { width = 3, text = "ąę" },
            Error = ExceptionInfo.From(error),
            Repeated = 2,
        };
        var json = JsonFormat.Entry(entry);
        c.True(!json.Contains('\n'), "a JSONL entry must be a single line");
        var line = JsonFormat.Parse(json);
        c.True(line is not null, $"the entry does not parse back: {json}");
        if (line is null) return;
        c.Equal(entry.Message, line.Msg, "message");
        c.Equal("warn", line.Level, "level");
        c.Equal(entry.Code, line.Code, "code");
        c.Equal(entry.Source, line.Src, "source");
        c.Equal(2, line.Repeated, "repeated");
        c.Equal("InvalidOperationException", line.Error?.ShortType, "exception type");
        c.True(line.Data?.GetProperty("text").GetString() == "ąę", "data with Polish letters");
        var text = TextFormat.Entry(line.ToEntry());
        c.True(text.Contains("WARN", StringComparison.Ordinal) && text.Contains("TextTracker.cs:123", StringComparison.Ordinal), $"text form misses level or source: {text}");
    }

    private static void IpcRoundTrip(Checker c)
    {
        var request = new IpcRequest { Command = "profile set", Values = new() { ["field"] = "width", ["value"] = "900" }, Rest = ["a"], Verbose = true };
        var json = JsonSerializer.Serialize(request, Json.Lines);
        var back = JsonSerializer.Deserialize<IpcRequest>(json, Json.Lines);
        c.Equal(request.Command, back?.Command, "command");
        c.Equal("900", back?.Values.GetValueOrDefault("value"), "value");
        c.Equal(IpcProtocol.Version, back?.V ?? -1, "protocol version");

        var response = new IpcResponse { Ok = false, Error = Fail.Error(ErrorCodes.ProfileNotFound, "no such profile", hint: "use a number") };
        var r = JsonSerializer.Deserialize<IpcResponse>(JsonSerializer.Serialize(response, Json.Lines), Json.Lines);
        c.Equal(ErrorCodes.ProfileNotFound.Id, r?.Error?.Code, "error code over the pipe");
        c.Equal(ExitCodes.NotFound, r?.Error?.ExitCode ?? -1, "exit code over the pipe");
        c.Equal("use a number", r?.Error?.Hint, "hint over the pipe");
    }

    private static void StackTraces(Checker c)
    {
        Exception caught;
        try { ThrowForTest(); throw new UnreachableException(); }
        catch (Exception ex) { caught = ex; }
        var info = ExceptionInfo.From(caught);
        c.True(info.Origin is not null, "the exception has no Dismantle frame (origin)");
        c.True(info.Origin?.Contains("src/Dismantle/Cli/SelfTest.cs:", StringComparison.Ordinal) == true,
            $"origin should be a repo-relative path with a line (src/Dismantle/Cli/SelfTest.cs:N), got \"{info.Origin}\" - are PDBs shipped (DebugType embedded) and PathMap set in Dismantle.csproj?");
        var error = Fail.From(caught, "selftest");
        c.True(error.Source?.Contains("SelfTest.cs", StringComparison.Ordinal) == true || error.Cause?.Origin?.Contains("SelfTest.cs", StringComparison.Ordinal) == true,
            $"Fail.From does not carry the source: {error.Source}");
        c.Detail = info.Origin;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ThrowForTest() => throw new InvalidOperationException("selftest: where was I thrown?");
}
