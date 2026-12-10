using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Dismantle.Diagnostics;

namespace Dismantle.Ipc;

/// <summary>
/// Żądanie CLI → aplikacja: jedna linia JSON. Wartości argumentów zostają tekstem - aplikacja sprawdza je
/// tymi samymi definicjami komend co CLI (te same komunikaty błędów niezależnie od strony).
/// </summary>
internal sealed class IpcRequest
{
    public int V { get; set; } = IpcProtocol.Version;
    public string Command { get; set; } = string.Empty;
    public Dictionary<string, string?> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Rest { get; set; } = new();
    public bool Verbose { get; set; }
    public string? ClientVersion { get; set; }
}

/// <summary>Odpowiedź aplikacja → CLI: wynik (dowolny JSON) albo błąd z katalogu.</summary>
internal sealed class IpcResponse
{
    public int V { get; set; } = IpcProtocol.Version;
    public bool Ok { get; set; }
    public JsonElement? Data { get; set; }
    public DismantleError? Error { get; set; }
    public double ElapsedMs { get; set; }
    public string? ServerVersion { get; set; }
    public int ServerPid { get; set; }
}

internal static class IpcProtocol
{
    public const int Version = 1;
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    public static JsonElement ToElement(object? data) =>
        JsonSerializer.SerializeToElement(data, data?.GetType() ?? typeof(object), Json.Lines);
}

/// <summary>
/// Serwer potoku w działającej aplikacji. Czeka asynchronicznie (0% CPU), każde połączenie to jedno żądanie
/// i jedna odpowiedź. Potok przyjmuje tylko procesy tego samego użytkownika (PipeOptions.CurrentUserOnly).
/// </summary>
internal sealed class IpcServer : IDisposable
{
    private readonly Func<IpcRequest, IpcResponse> _handler;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private long _requests;
    private long _failures;
    private DateTimeOffset? _lastRequest;

    public IpcServer(Func<IpcRequest, IpcResponse> handler)
    {
        _handler = handler;
    }

    public object Stats => new
    {
        pipe = $@"\\.\pipe\{InstanceNames.Pipe}",
        listening = _loop is { IsCompleted: false },
        requests = Interlocked.Read(ref _requests),
        failures = Interlocked.Read(ref _failures),
        lastRequest = _lastRequest,
    };

    public void Start()
    {
        _loop = Task.Run(AcceptLoop);
        Log.Info(LogCat.Ipc, "Command pipe listening", new { pipe = $@"\\.\pipe\{InstanceNames.Pipe}" });
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(InstanceNames.Pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var connection = server;
                server = null;
                _ = Task.Run(() => ServeAsync(connection));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error(LogCat.Ipc, "Command pipe listener failed; retrying in 1 s", ex, new { pipe = InstanceNames.Pipe });
                try { await Task.Delay(1000, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream stream)
    {
        var sw = Stopwatch.StartNew();
        IpcRequest? request = null;
        IpcResponse response;
        using (stream)
        {
            try
            {
                var line = await ReadLineAsync(stream, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                request = JsonSerializer.Deserialize<IpcRequest>(line, Json.Lines)
                          ?? throw Fail.Because(ErrorCodes.ProtocolError, "The CLI request was empty.");
                if (request.V != IpcProtocol.Version)
                    throw Fail.Because(ErrorCodes.ProtocolError,
                        $"The CLI speaks protocol v{request.V}, this Dismantle speaks v{IpcProtocol.Version}.",
                        data: new { clientVersion = request.ClientVersion, serverVersion = BuildInfo.Version });
                response = _handler(request);
            }
            catch (Exception ex)
            {
                response = new IpcResponse { Ok = false, Error = Fail.From(ex, "handling a CLI request") };
            }

            response.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            response.ServerVersion = BuildInfo.Describe();
            response.ServerPid = Environment.ProcessId;
            Interlocked.Increment(ref _requests);
            _lastRequest = DateTimeOffset.Now;
            if (!response.Ok) Interlocked.Increment(ref _failures);

            try
            {
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, Json.Lines) + "\n");
                await stream.WriteAsync(bytes).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.WaitForPipeDrain();
            }
            catch (IOException ex)
            {
                Diag.Expected(ex, LogCat.Ipc, "the CLI disconnected before reading the answer");
            }
        }

        var level = response.Ok ? LogLevel.Debug : LogLevel.Warn;
        if (Log.IsEnabled(level, LogCat.Ipc))
            Log.Write(level, LogCat.Ipc, response.Ok ? $"CLI: {request?.Command}" : $"CLI: {request?.Command} failed: {response.Error?.Message}",
                new { command = request?.Command, values = request?.Values, ms = response.ElapsedMs }, null, response.Error?.Code,
                "src/Dismantle/Ipc/IpcProtocol.cs", 0, nameof(ServeAsync));
    }

    internal static async Task<string> ReadLineAsync(Stream stream, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buffer = new MemoryStream();
        var one = new byte[4096];
        while (true)
        {
            int read = await stream.ReadAsync(one, cts.Token).ConfigureAwait(false);
            if (read == 0) break;
            int newline = Array.IndexOf(one, (byte)'\n', 0, read);
            if (newline >= 0)
            {
                buffer.Write(one, 0, newline);
                break;
            }
            buffer.Write(one, 0, read);
            if (buffer.Length > IpcProtocol.MaxMessageBytes)
                throw Fail.Because(ErrorCodes.ProtocolError, $"Message larger than {IpcProtocol.MaxMessageBytes / 1048576} MB.");
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(1000); }
        catch (AggregateException) { /* anulowanie */ }
        _cts.Dispose();
    }
}

/// <summary>Klient potoku (strona CLI).</summary>
internal static class IpcClient
{
    /// <summary>Wyślij żądanie do działającej aplikacji. Błędy: NotRunning, NotResponding, ProtocolError - z opisem.</summary>
    public static IpcResponse Send(IpcRequest request, int timeoutMs)
    {
        request.ClientVersion = BuildInfo.Describe();
        var pipe = $@"\\.\pipe\{InstanceNames.Pipe}";
        if (!InstanceNames.IsRunning())
        {
            throw Fail.Because(ErrorCodes.NotRunning,
                Util.AppPaths.IsDefault
                    ? "Dismantle is not running."
                    : $"No Dismantle instance is running for the settings folder \"{Util.AppPaths.Directory}\".",
                data: new { pipe, settingsFolder = Util.AppPaths.Directory, command = request.Command });
        }

        using var client = new NamedPipeClientStream(".", InstanceNames.Pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        try
        {
            client.Connect(Math.Clamp(timeoutMs, 200, 5000));
        }
        catch (TimeoutException)
        {
            throw Fail.Because(ErrorCodes.NotResponding,
                $"Dismantle is running (its mutex exists) but the command pipe {pipe} did not accept a connection within {timeoutMs} ms.",
                hint: "The running copy may be a version without CLI support, or it is still starting. Restart it: `dismantle quit`, then `dismantle start`.",
                data: new { pipe, timeoutMs });
        }
        catch (UnauthorizedAccessException ex)
        {
            throw Fail.Because(ErrorCodes.NotResponding, $"Access to the command pipe {pipe} was denied.",
                hint: "The running Dismantle belongs to another user or runs elevated; run the CLI as the same user.", data: new { pipe }, cause: ex);
        }

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, Json.Lines) + "\n");
        client.Write(bytes, 0, bytes.Length);
        client.Flush();

        string line;
        try
        {
            line = IpcServer.ReadLineAsync(client, TimeSpan.FromMilliseconds(timeoutMs)).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw Fail.Because(ErrorCodes.NotResponding,
                $"Dismantle accepted the command \"{request.Command}\" but did not answer within {timeoutMs} ms.",
                data: new { pipe, timeoutMs, command = request.Command });
        }

        if (string.IsNullOrWhiteSpace(line))
            throw Fail.Because(ErrorCodes.ProtocolError, $"Dismantle closed the pipe without answering \"{request.Command}\".",
                hint: "It may have crashed while handling the command - see `dismantle crashes` and `dismantle logs tail`.", data: new { pipe });
        try
        {
            return JsonSerializer.Deserialize<IpcResponse>(line, Json.Lines)
                   ?? throw new JsonException("null response");
        }
        catch (JsonException ex)
        {
            throw Fail.Because(ErrorCodes.ProtocolError, $"Unreadable answer from Dismantle: {ex.Message}",
                data: new { pipe, answer = line.Length > 300 ? line[..300] + "…" : line }, cause: ex);
        }
    }
}
