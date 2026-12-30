using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clickloom.Core;

/// <summary>A command the browser could not carry out. The code says why; the message is safe to show.</summary>
public sealed class BrowserException(string code, string message) : Exception(message) { public string Code => code; }

/// <summary>Waits for the browser extensions to connect, and sends them commands.</summary>
public sealed class BrowserHub(string? pipeName = null) : IAsyncDisposable
{
    readonly string _pipe = pipeName ?? $"clickloom-{Environment.UserName}";
    readonly ConcurrentDictionary<string, Connection> _browsers = new();
    readonly CancellationTokenSource _stop = new();

    /// <summary>Raised when a browser connects or leaves.</summary>
    public event Action? Changed;

    /// <summary>Raised when the user does something in the extension's chat. Gives the browser and the message.</summary>
    public event Action<string, JsonNode>? Chat;

    /// <summary>Raised for every step the user does while recording.</summary>
    public event Action<JsonNode>? Recorded;
    /// <summary>Raised when the step before made something happen while recording, such as a new tab.</summary>
    public event Action<string>? Caused;
    /// <summary>Raised when the browser needs the user, for example to answer a message box.</summary>
    public event Action<string>? Notice;

    public IReadOnlyCollection<string> Browsers => [.. _browsers.Keys];

    public void Start() => _ = Task.Run(Accept);

    async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(_pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await pipe.WaitForConnectionAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or IOException) { await pipe.DisposeAsync(); continue; }
            _ = Task.Run(() => Serve(pipe));
        }
    }

    async Task Serve(NamedPipeServerStream pipe)
    {
        var c = new Connection(pipe);
        string? name = null;
        try
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false));
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                var m = JsonNode.Parse(line)!;
                switch ((string?)m["type"])
                {
                    case "hello" when (string?)m["browser"] is "chrome" or "firefox":
                        name = (string)m["browser"]!;
                        _browsers[name] = c;
                        Changed?.Invoke();
                        break;
                    case "result": c.Complete(m); break;
                    case "recorded" when (string?)m["caused"] is { } caused: Caused?.Invoke(caused); break;
                    case "notice" when Team.Text(m["text"]) is { Length: > 0 } text: Notice?.Invoke(text); break;
                    case "recorded" when m["step"] is { } step: Recorded?.Invoke(step); break;
                    case "chat" when name is not null: Chat?.Invoke(name, m); break;
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException) { }
        catch (Exception e) { Console.Error.WriteLine(e); throw; }
        finally
        {
            c.Close();
            if (name is not null && _browsers.TryRemove(new(name, c))) Changed?.Invoke();
        }
    }

    /// <param name="browser">"chrome" or "firefox".</param>
    public async Task<JsonNode?> Send(string browser, object command, CancellationToken ct = default)
    {
        if (!_browsers.TryGetValue(browser, out var c))
            throw new BrowserException("not_connected", $"The {browser} extension is not connected. Open {browser} and check that the extension is installed and turned on.");
        // Longer than the two minutes the user has to answer the "allow this site" page.
        return await c.Send(command, TimeSpan.FromSeconds(190), ct);
    }

    /// <summary>Shows the chat in every connected browser. A browser that has just closed is skipped.</summary>
    public async Task ShowChat(object state)
    {
        foreach (var c in _browsers.Values)
            try { await c.Write(new { type = "chat", state }, default); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        foreach (var c in _browsers.Values) c.Close();
    }

    sealed class Connection(NamedPipeServerStream pipe)
    {
        readonly StreamWriter _writer = new(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        readonly SemaphoreSlim _lock = new(1);
        readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _waiting = new();
        int _id;

        public async Task<JsonNode?> Send(object command, TimeSpan timeout, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _id);
            var done = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await Write(new { type = "command", id, command }, ct);
                return await done.Task.WaitAsync(timeout, ct);
            }
            catch (TimeoutException) { throw new BrowserException("timeout", "The browser did not answer in time."); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { throw Gone(); }
            finally { _waiting.TryRemove(id, out _); }
        }

        public async Task Write(object message, CancellationToken ct)
        {
            await _lock.WaitAsync(ct);
            try { await _writer.WriteLineAsync(JsonSerializer.Serialize(message)); }
            finally { _lock.Release(); }
        }

        public void Complete(JsonNode m)
        {
            if (!_waiting.TryGetValue((int)m["id"]!, out var done)) return;
            if ((bool)m["ok"]!) done.TrySetResult(m["result"]?.DeepClone());
            else done.TrySetException(new BrowserException((string?)m["code"] ?? "failed", (string?)m["error"] ?? "The browser reported a problem."));
        }

        public void Close()
        {
            foreach (var w in _waiting.Values) w.TrySetException(Gone());
            pipe.Dispose();
        }

        static BrowserException Gone() => new("not_connected", "The browser closed the connection.");
    }
}
