using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clickloom.Core;

public enum TaskStatus { Running, Finished, NotFinished, Stopped }

/// <param name="Who">"You", an agent's name, "Answer", or empty for a line that only says what is happening.</param>
public sealed record ChatLine(string Who, string Text, DateTime Time);

/// <summary>One chat, from the first request to the last answer. This is also one entry in the history.</summary>
public sealed class TaskRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Goal { get; init; } = "";
    public DateTime Created { get; init; } = DateTime.Now;
    public TaskStatus Status { get; set; } = TaskStatus.Stopped;
    public List<ChatLine> Lines { get; init; } = [];
    /// <summary>The unfinished job, or null when there is nothing to continue.</summary>
    public Job? Job { get; set; }
}

/// <summary>Keeps the history on this PC, one file for each task. The app encrypts the files, because they hold text from the user's pages.</summary>
public sealed class TaskStore(string dir, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
{
    string PathOf(string id) => Path.Combine(dir, id + ".task");

    public void Save(TaskRecord task)
    {
        Directory.CreateDirectory(dir);
        var data = JsonSerializer.SerializeToUtf8Bytes(task);
        // Written to a new file first, so a power cut never leaves half a file.
        File.WriteAllBytes(PathOf(task.Id) + ".new", protect?.Invoke(data) ?? data);
        File.Move(PathOf(task.Id) + ".new", PathOf(task.Id), true);
    }

    public List<TaskRecord> Load()
    {
        var all = new List<TaskRecord>();
        if (!Directory.Exists(dir)) return all;
        foreach (var file in Directory.EnumerateFiles(dir, "*.task"))
            try
            {
                var data = File.ReadAllBytes(file);
                if (JsonSerializer.Deserialize<TaskRecord>(unprotect?.Invoke(data) ?? data) is not { } t || Path.GetFileNameWithoutExtension(file) != t.Id) continue;
                if (t.Status == TaskStatus.Running) t.Status = TaskStatus.Stopped; // the app was closed in the middle
                all.Add(t);
            }
            catch (Exception e) when (e is IOException or JsonException or CryptographicException or UnauthorizedAccessException) { }
        return [.. all.OrderByDescending(t => t.Created)];
    }

    public void Delete(string id) => File.Delete(PathOf(id));
}

public sealed record Question(string Id, string Text);
public sealed record HistoryItem(string Id, string Goal, DateTime Created, TaskStatus Status);
public sealed record ChatView(string Id, string Goal, TaskStatus Status, bool Running, bool CanContinue, IReadOnlyList<ChatLine> Lines, Question? Ask);

/// <summary>
/// The one chat that the app's window and the extensions share. Whatever happens in one place shows in the others.
/// One task runs at a time. All methods may be called from any thread.
/// </summary>
public sealed class ChatSession
{
    readonly BrowserHub _hub;
    readonly TaskStore _store;
    readonly Func<ChatSession, CancellationToken, Task<IModel?>> _model;
    readonly Func<ChatSession, CancellationToken, Task<ISearch>> _search;
    readonly TeamOptions _options;
    readonly Lock _lock = new();
    readonly List<TaskRecord> _tasks;
    TaskRecord? _now;
    CancellationTokenSource? _running;
    readonly ConcurrentQueue<string> _inbox = new();
    (Question Q, TaskCompletionSource<bool> Answer)? _ask;
    int _sending;

    public event Action? Changed;
    /// <summary>The browser that a task started from the app's window uses.</summary>
    public string Browser { get; set; } = "chrome";

    public ChatSession(BrowserHub hub, TaskStore store, Func<ChatSession, CancellationToken, Task<IModel?>> model, Func<ChatSession, CancellationToken, Task<ISearch>> search, TeamOptions? options = null)
    {
        (_hub, _store, _model, _search, _options) = (hub, store, model, search, options ?? new());
        _tasks = store.Load();
        hub.Chat += (browser, m) => FromExtension(browser, m);
        hub.Changed += ToExtensions;
        Changed += ToExtensions;
    }

    public ChatView View(string? id = null)
    {
        lock (_lock)
        {
            var t = id is null ? _now : _tasks.FirstOrDefault(x => x.Id == id);
            var mine = t == _now;
            return new(t?.Id ?? "", t?.Goal ?? "", t?.Status ?? TaskStatus.Finished, _running is not null && mine, _running is null && t?.Job is not null, t is null ? [] : [.. t.Lines], mine ? _ask?.Q : null);
        }
    }

    public IReadOnlyList<HistoryItem> History() { lock (_lock) return [.. _tasks.Select(t => new HistoryItem(t.Id, t.Goal, t.Created, t.Status))]; }

    /// <summary>Starts a task, answers in a finished chat, or steers the task that is running.</summary>
    public void Send(string text, string? browser = null)
    {
        text = text.Trim();
        if (text == "") return;
        lock (_lock)
        {
            if (_now is null) { _now = new TaskRecord { Goal = text }; _tasks.Insert(0, _now); }
            Add("You", text);
            if (_running is not null) _inbox.Enqueue(text);
            else if (_now.Job is not null) { _inbox.Enqueue(text); Begin(browser); }
            else
            {
                var earlier = string.Join("\n", _now.Lines.Where(l => l.Who is "You" or "Answer").SkipLast(1).TakeLast(6).Select(l => $"{(l.Who == "You" ? "User" : "Answer")}: {Page.Cut(l.Text, 1000)}"));
                _now.Job = new Job { Goal = text, Earlier = earlier };
                Begin(browser);
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Goes on with a task that was stopped.</summary>
    public void Continue(string? browser = null)
    {
        lock (_lock) { if (_running is not null || _now?.Job is null) return; Begin(browser); }
        Changed?.Invoke();
    }

    public void Stop() { lock (_lock) _running?.Cancel(); }

    /// <summary>Shows an empty chat. Does nothing while a task runs.</summary>
    public void New() => Open(null);

    public void Open(string? id)
    {
        lock (_lock) { if (_running is not null) return; _now = _tasks.FirstOrDefault(t => t.Id == id); }
        Changed?.Invoke();
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            if (_running is not null && _now?.Id == id) return;
            if (_now?.Id == id) _now = null;
            _tasks.RemoveAll(t => t.Id == id);
            _store.Delete(id);
        }
        Changed?.Invoke();
    }

    /// <summary>Asks the user a yes or no question, in the app and in the extensions. The first answer counts.</summary>
    public async Task<bool> Ask(string text, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _ask = (new(Guid.NewGuid().ToString("N"), text), answer);
        Changed?.Invoke();
        try
        {
            var yes = await answer.Task.WaitAsync(ct);
            Say(Team.Info, $"{(yes ? "You allowed" : "You did not allow")}: {text.ReplaceLineEndings(" ")}");
            return yes;
        }
        finally { lock (_lock) _ask = null; Changed?.Invoke(); }
    }

    public void Answer(string questionId, bool yes)
    {
        // The id makes sure that a late click never answers a newer question.
        lock (_lock) if (_ask is { } a && a.Q.Id == questionId) a.Answer.TrySetResult(yes);
    }

    public void Say(string who, string text) { lock (_lock) Add(who, text); Changed?.Invoke(); }

    void Add(string who, string text)
    {
        _now!.Lines.Add(new(who, text, DateTime.Now));
        _store.Save(_now);
    }

    void Begin(string? browser)
    {
        var stop = _running = new CancellationTokenSource();
        var task = _now!;
        task.Status = TaskStatus.Running;
        _store.Save(task);
        _ = Task.Run(() => Work(task, browser ?? Browser, stop));
    }

    async Task Work(TaskRecord task, string browser, CancellationTokenSource stop)
    {
        var ct = stop.Token;
        var (status, who, text) = (TaskStatus.Stopped, Team.Info, "Stopped. You can continue later.");
        var over = false;
        try
        {
            if (await _model(this, ct) is not { } model) text = "The task did not start.";
            else
            {
                var team = new Team(model, _hub, browser, await _search(this, ct), q => Ask(q, ct), Say, job => { var copy = JsonSerializer.Deserialize<Job>(JsonSerializer.SerializeToUtf8Bytes(job)); lock (_lock) { task.Job = copy; _store.Save(task); } }, _options) { Inbox = _inbox };
                var r = await team.Continue(task.Job!, ct);
                (over, status, who, text) = (true, r.Ok ? TaskStatus.Finished : TaskStatus.NotFinished, "Answer", r.Answer);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { text = $"Problem: {e.Message} You can continue later."; }
        lock (_lock)
        {
            if (over) task.Job = null;
            else while (_inbox.TryDequeue(out var unread)) task.Job!.Notes.Add(unread);
            task.Status = status;
            Add(who, text);
            _running = null;
            stop.Dispose();
            // Written at the moment the task ended: it becomes the next request in this chat.
            if (over && _inbox.TryDequeue(out var late)) { task.Job = new Job { Goal = late, Earlier = $"Answer: {text}" }; Begin(browser); }
        }
        Changed?.Invoke();
    }

    void FromExtension(string browser, JsonNode m)
    {
        var text = m["text"]?.GetValueKind() == JsonValueKind.String ? (string)m["text"]! : "";
        switch ((string?)m["do"])
        {
            case "send": Send(text, browser); break;
            case "continue": Continue(browser); break;
            case "stop": Stop(); break;
            case "new": New(); break;
            case "yes": Answer(text, true); break;
            case "no": Answer(text, false); break;
        }
    }

    // Many changes can come at once, so they are joined. The browser accepts at most 1 MB in one message.
    void ToExtensions()
    {
        if (Interlocked.Exchange(ref _sending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(100);
            Interlocked.Exchange(ref _sending, 0);
            var v = View();
            await _hub.ShowChat(new
            {
                goal = Page.Cut(v.Goal, 200), running = v.Running, canContinue = v.CanContinue, more = v.Lines.Count > 40,
                lines = v.Lines.TakeLast(40).Select(l => new { who = l.Who, text = Page.Cut(l.Text, 2500) }),
                ask = v.Ask is { } q ? new { id = q.Id, text = Page.Cut(q.Text, 2000) } : null,
            });
        });
    }
}
