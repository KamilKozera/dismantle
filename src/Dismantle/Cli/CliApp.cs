using System.Text;
using System.Text.Json;
using Dismantle.Config;
using Dismantle.Diagnostics;
using Dismantle.Ipc;

namespace Dismantle.Cli;

/// <summary>
/// Wiersz poleceń Dismantle: `dismantle &lt;komenda&gt; [argumenty] [opcje]`.
/// Zaprojektowany dla ludzi i modeli AI: każda funkcja programu ma komendę, wynik może być JSON-em (--json),
/// kody wyjścia są stałe, a błędy mają kod z katalogu, opis, podpowiedź i miejsce w kodzie.
/// <para>
/// Konsolowy <c>Dismantle.com</c> (ten sam program, podsystem konsoli) to wygodne wejście z terminala -
/// powłoka czeka na wynik. <c>Dismantle.exe &lt;komenda&gt;</c> też działa (np. w skryptach z przekierowanym wyjściem).
/// </para>
/// </summary>
internal static class CliApp
{
    /// <summary>Parametry uruchomienia aplikacji (nie komendy CLI).</summary>
    private static readonly HashSet<string> StartupFlags = new(StringComparer.OrdinalIgnoreCase) { "--on", "--tour", "--dev" };

    /// <summary>Czy argumenty to komenda CLI (a nie zwykłe uruchomienie programu w zasobniku).</summary>
    public static bool IsCommand(string[] args) => args.Length > 0 && !args.All(StartupFlags.Contains);

    public static int Run(string[] args)
    {
        var tokens = args.ToList();
        GlobalOptions g;
        try
        {
            g = GlobalOptions.Extract(tokens);
        }
        catch (DismantleException ex)
        {
            CliOutput.Failure(null, ex.Error, new GlobalOptions());
            return ex.Error.ExitCode;
        }

        LogSettings.Synchronous = true;
        LogSettings.Console = g.Verbose || Dev.Enabled;
        LogSettings.ConsoleLevel = g.Verbose ? LogLevel.Debug : LogLevel.Warn;
        if (g.Log is not null && LogSettings.Configure(g.Log) is { } logProblem)
        {
            CliOutput.Failure(null, Fail.Error(ErrorCodes.InvalidArgument, $"Invalid --log: {logProblem}"), g);
            return ExitCodes.Usage;
        }

        if (tokens.Count == 0 || tokens[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            var topic = tokens.Skip(1).ToList();
            if (topic.Count == 0)
            {
                CliOutput.Out.WriteLine(Help.Overview());
                return ExitCodes.Ok;
            }
            return PrintHelp(topic, g);
        }

        ParsedArgs parsed;
        try
        {
            if (g.Help) return PrintHelp(tokens, g);
            parsed = CliParser.Parse(tokens);
        }
        catch (DismantleException ex)
        {
            CliOutput.Failure(string.Join(' ', tokens.TakeWhile(t => !t.StartsWith('-')).Take(2)), ex.Error, g);
            return ex.Error.ExitCode;
        }

        var def = parsed.Command;
        try
        {
            if (def.DevOnly && !Dev.Enabled)
                throw Fail.Because(ErrorCodes.DevOnly, $"`dismantle {def.Path}` works only in developer mode.",
                    data: new { command = def.Path });

            bool remote = def.Target == Target.Instance || (def.Target == Target.Hybrid && InstanceNames.IsRunning());
            Log.Debug(LogCat.Cli, $"dismantle {def.Path}", new { values = parsed.Values, remote });

            JsonElement? data;
            int exitCode;
            if (remote)
            {
                var response = IpcClient.Send(new IpcRequest
                {
                    Command = def.Path,
                    Values = parsed.Values,
                    Rest = parsed.Rest,
                    Verbose = g.Verbose,
                }, g.TimeoutMs);
                if (!response.Ok)
                {
                    var error = response.Error ?? Fail.Error(ErrorCodes.ProtocolError, "The app reported a failure without details.");
                    CliOutput.Failure(def.Path, error, g);
                    return error.ExitCode;
                }
                (data, exitCode) = SplitExitCode(response.Data);
            }
            else
            {
                var ctx = new CommandContext { Args = parsed, Verbose = g.Verbose, Timeout = g.TimeoutMs, TimeoutGiven = g.TimeoutGiven };
                var result = def.Run(ctx);
                data = result is JsonElement element ? element : IpcProtocol.ToElement(result);
                exitCode = ctx.ExitCode ?? ExitCodes.Ok;
            }

            CliOutput.Success(def, data, g, exitCode);
            return exitCode;
        }
        catch (DismantleException ex)
        {
            Log.Problem(LogLevel.Debug, LogCat.Cli, ex.Error);
            CliOutput.Failure(def.Path, ex.Error, g);
            return ex.Error.ExitCode;
        }
        catch (Exception ex)
        {
            var error = Fail.From(ex, $"running `dismantle {def.Path}`");
            Log.Error(LogCat.Cli, error.Message, ex, code: error.Code);
            CliOutput.Failure(def.Path, error, g);
            return ExitCodes.Internal;
        }
    }

    /// <summary>
    /// Strona aplikacji: wykonaj komendę z potoku w wątku UI. Błędy walidacji wracają do CLI; nieoczekiwany wyjątek
    /// (błąd w kodzie) też wraca do CLI z miejscem w kodzie, a w trybie ścisłym dodatkowo wywraca aplikację z raportem.
    /// </summary>
    public static IpcResponse HandleRemote(IpcRequest request, DismantleApp app)
    {
        var def = Commands.Find(request.Command);
        if (def is null)
        {
            return new IpcResponse
            {
                Ok = false,
                Error = Fail.Error(ErrorCodes.UnknownCommand,
                    $"The running Dismantle ({BuildInfo.Describe()}) does not know the command \"{request.Command}\".",
                    hint: $"The CLI ({request.ClientVersion}) and the running app are different versions. Restart the app: `dismantle quit`, then `dismantle start`."),
            };
        }

        var parsed = new ParsedArgs(def, new Dictionary<string, string?>(request.Values, StringComparer.OrdinalIgnoreCase), request.Rest);
        object? result = null;
        Exception? failure = null;
        int? exitCode = null;
        app.Ui.Send(_ =>
        {
            try
            {
                var ctx = new CommandContext { Args = parsed, App = app, Verbose = request.Verbose };
                result = def.Run(ctx);
                exitCode = ctx.ExitCode;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, null);

        if (failure is not null)
        {
            if (failure is DismantleException known) return new IpcResponse { Ok = false, Error = known.Error };
            var error = Fail.From(failure, $"running `dismantle {def.Path}` in the app");
            Log.Error(LogCat.Cli, error.Message, failure, new { command = def.Path, values = request.Values }, error.Code);
            if (Dev.Strict)
            {
                // Najpierw odpowiedź do CLI, potem awaria z raportem.
                _ = Task.Delay(500).ContinueWith(_ => Dev.CrashSoon(error, failure), TaskScheduler.Default);
            }
            return new IpcResponse { Ok = false, Error = error };
        }

        var data = IpcProtocol.ToElement(result);
        if (exitCode is { } code && code != ExitCodes.Ok)
        {
            // Kod wyjścia „wynik z problemem” (np. walidacja z błędami) przechodzi przez potok w polu _exitCode.
            var merged = new Dictionary<string, JsonElement>();
            if (data.ValueKind == JsonValueKind.Object)
                foreach (var p in data.EnumerateObject()) merged[p.Name] = p.Value;
            merged["_exitCode"] = JsonSerializer.SerializeToElement(code);
            data = JsonSerializer.SerializeToElement(merged, Json.Lines);
        }
        return new IpcResponse { Ok = true, Data = data };
    }

    /// <summary>Wyjmij pole _exitCode (kod „wynik z problemem” przesłany przez potok) z danych.</summary>
    private static (JsonElement? Data, int ExitCode) SplitExitCode(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("_exitCode", out var code)) return (data, ExitCodes.Ok);
        var rest = obj.EnumerateObject().Where(p => p.Name != "_exitCode").ToDictionary(p => p.Name, p => p.Value);
        return (JsonSerializer.SerializeToElement(rest, Json.Lines), code.GetInt32());
    }

    private static int PrintHelp(List<string> topic, GlobalOptions g)
    {
        var words = topic.Where(t => !t.StartsWith('-')).ToList();
        var path = string.Join(' ', words).ToLowerInvariant();
        var def = Commands.Find(path);
        if (def is not null)
        {
            if (g.Json) CliOutput.Out.WriteLine(JsonSerializer.Serialize(Help.Describe(def), Json.Indented));
            else CliOutput.Out.WriteLine(Help.ForCommand(def));
            return ExitCodes.Ok;
        }
        var group = Commands.All.Where(c => c.Path.StartsWith(path + " ", StringComparison.OrdinalIgnoreCase)).ToList();
        if (group.Count > 0)
        {
            CliOutput.Out.WriteLine(Help.ForGroup(path, group));
            return ExitCodes.Ok;
        }
        var guess = ConfigSchema.Closest(path, Commands.All.Select(c => c.Path));
        CliOutput.Failure("help", Fail.Error(ErrorCodes.UnknownCommand,
            $"No help for \"{path}\" - there is no such command.{(guess is null ? string.Empty : $" Did you mean \"{guess}\"?")}"), g);
        return ExitCodes.Usage;
    }

}

/// <summary>Teksty pomocy generowane z definicji komend.</summary>
internal static class Help
{
    public static string Overview()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Dismantle {BuildInfo.Describe()} - command line for the Dismantle screen dimmer.");
        sb.AppendLine();
        sb.AppendLine("Usage:  dismantle <command> [arguments] [options]");
        sb.AppendLine("        (Dismantle.com is the console version of Dismantle.exe; both accept commands.)");
        foreach (var group in Commands.Visible.GroupBy(c => c.Group))
        {
            sb.AppendLine();
            sb.AppendLine(group.Key);
            int width = Math.Max(20, group.Max(c => c.Path.Length) + 2);
            foreach (var c in group) sb.Append("  ").Append(c.Path.PadRight(width)).AppendLine(c.Summary);
        }
        sb.AppendLine();
        sb.AppendLine("Global options");
        foreach (var o in GlobalOptions.Definitions)
            sb.Append("  ").Append($"--{o.Name}{(o.IsFlag ? string.Empty : $" <{o.Value}>")}{(o.Short is null ? string.Empty : $", -{o.Short}")}".PadRight(22)).AppendLine(o.Help);
        sb.AppendLine();
        sb.AppendLine("Exit codes");
        foreach (var (code, text) in ExitCodes.Descriptions) sb.Append("  ").Append(code.ToString().PadLeft(2)).Append("  ").AppendLine(text);
        sb.AppendLine();
        sb.AppendLine("More: `dismantle help <command>`, `dismantle commands --json` (machine-readable), `dismantle errors` (error codes),");
        sb.AppendLine("      `dismantle logs tail` (log), `dismantle doctor` (environment check). Guide for AI agents: AGENTS.md.");
        return sb.ToString().TrimEnd();
    }

    public static string ForCommand(CommandDef c)
    {
        var sb = new StringBuilder();
        sb.AppendLine(c.Usage);
        sb.AppendLine();
        sb.AppendLine(c.Summary + (c.Summary.EndsWith('.') ? string.Empty : "."));
        if (c.Details is not null) sb.AppendLine().AppendLine(c.Details);
        if (c.Args.Length > 0)
        {
            sb.AppendLine().AppendLine("Arguments:");
            int w = c.Args.Max(a => a.Name.Length) + 4;
            foreach (var a in c.Args)
                sb.Append("  ").Append($"<{a.Name}>".PadRight(w)).Append(a.Help)
                  .Append(a.Required ? string.Empty : " (optional)")
                  .AppendLine(a.Choices is null ? string.Empty : $" One of: {string.Join(", ", a.Choices)}.");
        }
        if (c.Options.Length > 0)
        {
            sb.AppendLine().AppendLine("Options:");
            int w = c.Options.Max(o => o.Name.Length + (o.Value?.Length ?? 0)) + 8;
            foreach (var o in c.Options)
                sb.Append("  ").Append($"--{o.Name}{(o.IsFlag ? string.Empty : $" <{o.Value}>")}".PadRight(w)).Append(o.Help)
                  .AppendLine(o.Choices is null ? string.Empty : $" One of: {string.Join(", ", o.Choices)}.");
        }
        sb.AppendLine().Append("Runs: ").AppendLine(c.Target switch
        {
            Target.Instance => "in the running app (needs `dismantle start` first).",
            Target.Hybrid => "in the running app if it runs, otherwise directly on config.json.",
            _ => "in this process (the app does not have to run).",
        });
        if (c.DevOnly) sb.AppendLine("Developer mode only (DISMANTLE_DEV=1 or --dev).");
        if (c.Examples.Length > 0)
        {
            sb.AppendLine().AppendLine("Examples:");
            foreach (var e in c.Examples) sb.Append("  ").AppendLine(e);
        }
        return sb.ToString().TrimEnd();
    }

    public static string ForGroup(string group, List<CommandDef> commands)
    {
        var sb = new StringBuilder($"dismantle {group} - subcommands:").AppendLine().AppendLine();
        int width = commands.Max(c => c.Path.Length) + 2;
        foreach (var c in commands) sb.Append("  ").Append(c.Path.PadRight(width)).AppendLine(c.Summary);
        sb.AppendLine().Append($"Run `dismantle help {group} <subcommand>` for details.");
        return sb.ToString();
    }

    /// <summary>Opis komendy dla `commands --json` i `help --json`.</summary>
    public static object Describe(CommandDef c) => new
    {
        command = c.Path,
        group = c.Group,
        summary = c.Summary,
        details = c.Details,
        runs = c.Target.ToString().ToLowerInvariant(),
        devOnly = c.DevOnly ? true : (bool?)null,
        usage = c.Usage,
        arguments = c.Args.Select(a => new { name = a.Name, required = a.Required, variadic = a.Variadic ? true : (bool?)null, help = a.Help, choices = a.Choices }).ToArray(),
        options = c.Options.Select(o => new { name = "--" + o.Name, @short = o.Short is null ? null : "-" + o.Short, value = o.Value, help = o.Help, choices = o.Choices }).ToArray(),
        examples = c.Examples,
    };
}
