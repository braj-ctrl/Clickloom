using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clickloom.Core;

namespace Clickloom.App;

public partial class MainWindow : Window
{
    public sealed record Entry(string Id, string Goal, string Info) { public string Spoken => $"{Goal}, {Info}"; }

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };
    readonly Settings _settings = Settings.Load();
    readonly BrowserHub _hub = new();
    readonly Bonsai _bonsai;
    readonly ChatSession _chat;
    readonly Stores _stores;
    List<FlowStep>? _recording;
    CancellationTokenSource? _learning;
    readonly ObservableCollection<ChatLine> _lines = [];
    LocalServer? _searx, _llama;
    string? _llamaSize;
    // The task on screen. While one task runs, an older one can be read without disturbing it.
    string? _shown;
    bool _drawing, _awake;
    int _pending;

    // Keeps the PC awake while a task runs. The screen may still turn off.
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    const uint Continuous = 0x80000000, SystemRequired = 1;

    public MainWindow()
    {
        InitializeComponent();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Clickloom/0.1");
        _bonsai = new Bonsai(Settings.DataDir, _http);
        _stores = Stores.In(Settings.DataDir,
            d => ProtectedData.Protect(d, null, DataProtectionScope.CurrentUser), d => ProtectedData.Unprotect(d, null, DataProtectionScope.CurrentUser));
        _chat = new ChatSession(_hub, _stores, GetModel, GetSearch) { Browser = _settings.Browser };
        Lines.ItemsSource = _lines;
        BrowserBox.ItemsSource = new[] { "chrome", "firefox" };
        BrowserBox.SelectedItem = _settings.Browser;
        ModelBox.ItemsSource = Bonsai.Sizes.Select(s => "Bonsai " + s).Concat(Settings.Cloud).ToList();
        ModelBox.SelectedItem = _settings.Model;
        BrowserBox.SelectionChanged += (_, _) => { _chat.Browser = _settings.Browser = (string)BrowserBox.SelectedItem; _settings.Save(); ShowStatus(); };
        ModelBox.SelectionChanged += (_, _) => { _settings.Model = (string)ModelBox.SelectedItem; _settings.Save(); ShowStatus(); };
        _hub.Changed += () => Dispatcher.BeginInvoke(ShowStatus);
        _chat.Changed += () => { if (Interlocked.Exchange(ref _pending, 1) == 0) Dispatcher.BeginInvoke(() => { _pending = 0; Draw(); }); };
        _hub.Recorded += s => Dispatcher.BeginInvoke(() => { _recording?.Add(Recording.Step(s)); DrawSaved(); });
        _hub.Caused += k => Dispatcher.BeginInvoke(() => { if (_recording is { } r) Recording.Caused(r, k); });
        _hub.Start();
        ShowStatus();
        Draw();
        LoadSaved();
        Input.Focus();
        Closing += (_, _) => { _chat.Stop(); _searx?.Dispose(); _llama?.Dispose(); };
    }

    void ShowStatus()
    {
        var on = _hub.Browsers.Contains(_settings.Browser);
        Status.Text = on ? $"The {_settings.Browser} extension is connected." : $"The {_settings.Browser} extension is not connected. Open {_settings.Browser} and turn the extension on.";
        CloudNote.Visibility = Settings.Cloud.Contains(_settings.Model) ? Visibility.Visible : Visibility.Collapsed;
        CloudNote.Text = $"With {_settings.Model}, the text of the pages in your task is sent to that company, and it charges your API key.";
    }

    void Draw()
    {
        var now = _chat.View();
        if (!now.Running || _shown is null) _shown = now.Id;
        var here = _shown == now.Id;
        var v = here ? now : _chat.View(_shown);

        _drawing = true;
        var items = _chat.History().Select(h => new Entry(h.Id, h.Goal.ReplaceLineEndings(" "), $"{h.Created:g} · {Label(h.Status)}")).ToList();
        if (Tasks.ItemsSource is not List<Entry> old || !old.SequenceEqual(items)) Tasks.ItemsSource = items;
        Tasks.SelectedItem = items.FirstOrDefault(i => i.Id == _shown);
        _drawing = false;

        var atEnd = Scroll.VerticalOffset >= Scroll.ScrollableHeight - 20;
        if (_lines.Count > v.Lines.Count || !_lines.SequenceEqual(v.Lines.Take(_lines.Count))) { _lines.Clear(); atEnd = true; }
        foreach (var l in v.Lines.Skip(_lines.Count).ToList()) _lines.Add(l);
        if (atEnd) Scroll.ScrollToEnd();

        if (now.Ask is { } q)
        {
            if (!q.Id.Equals(AskBar.Tag) || AskBar.Visibility != Visibility.Visible)
            {
                AskBar.Tag = q.Id;
                AskText.Text = q.Text;
                AskTitle.Text = q.Secret ? "Password needed. The AI does not see it." : "Allow this?";
                AllowButton.Content = q.Secret ? "Fill in" : "Allow";
                Secret.Clear();
                Secret.Visibility = q.Secret ? Visibility.Visible : Visibility.Collapsed;
                AskBar.Visibility = Visibility.Visible;
                (q.Secret ? Secret : (Control)DenyButton).Focus();
            }
        }
        else { AskBar.Visibility = Visibility.Collapsed; Secret.Clear(); }

        Input.IsEnabled = SendButton.IsEnabled = here && _recording is null;
        NewButton.IsEnabled = !now.Running;
        StopButton.IsEnabled = now.Running;
        ContinueButton.Visibility = v.CanContinue && !now.Running ? Visibility.Visible : Visibility.Collapsed;
        AgainButton.IsEnabled = v.Id != "" && !now.Running;
        SaveStepsButton.IsEnabled = LearnButton.IsEnabled = v.CanSave && _learning is null;
        DrawSaved();
        DeleteButton.IsEnabled = v.Id != "" && !(now.Running && here);
        if (now.Running != _awake) SetThreadExecutionState((_awake = now.Running) ? Continuous | SystemRequired : Continuous);
    }

    static string Label(Clickloom.Core.TaskStatus s) => s switch
    {
        Clickloom.Core.TaskStatus.Running => "running", Clickloom.Core.TaskStatus.Finished => "done", Clickloom.Core.TaskStatus.NotFinished => "not done", _ => "stopped",
    };

    void Send(object sender, RoutedEventArgs e) { if (Input.Text.Trim() == "") return; _chat.Send(Input.Text); Input.Clear(); Input.Focus(); }
    void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        Send(sender, e);
    }
    void Stop(object sender, RoutedEventArgs e) => _chat.Stop();
    void Continue(object sender, RoutedEventArgs e) => _chat.Continue();
    void NewChat(object sender, RoutedEventArgs e) { _chat.New(); Input.Focus(); }
    void Allow(object sender, RoutedEventArgs e) => _chat.Answer((string)AskBar.Tag, true, Secret.Password);
    void Deny(object sender, RoutedEventArgs e) => _chat.Answer((string)AskBar.Tag, false);

    void PickTask(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (_drawing || Tasks.SelectedItem is not Entry t) return;
        _shown = t.Id;
        if (_chat.View().Running) Draw(); else _chat.Open(t.Id);
    }

    void RunAgain(object sender, RoutedEventArgs e)
    {
        if (Tasks.SelectedItem is not Entry t) return;
        var goal = _chat.View(t.Id).Goal;
        _chat.New();
        _chat.Send(goal);
    }

    void Delete(object sender, RoutedEventArgs e)
    {
        if (Tasks.SelectedItem is not Entry t) return;
        if (!Sure("task and its chat", t.Goal)) return;
        _shown = null;
        _chat.Delete(t.Id);
    }

    // ---------- saved tasks, recording and skills ----------

    List<Flow> _flows = [];
    List<Skill> _skills = [];

    void LoadSaved(string? select = null)
    {
        (_flows, _skills) = (_stores.Flows.Load(), _stores.Skills.Load());
        Flows.ItemsSource = _flows.Select(f => new Entry(f.Id, f.Name, $"{f.Steps.Count} steps · {f.Created:d}")).ToList();
        SkillList.ItemsSource = _skills.Select(k => new Entry(k.Id, k.Name, k.When)).ToList();
        foreach (var list in new[] { Flows, SkillList }) list.SelectedItem = list.Items.Cast<Entry>().FirstOrDefault(x => x.Id == select);
        DrawSaved();
    }

    void DrawSaved()
    {
        var busy = _chat.View().Running || _recording is not null;
        PlayButton.IsEnabled = Flows.SelectedItem is not null && !busy;
        EditFlowButton.IsEnabled = DeleteFlowButton.IsEnabled = Flows.SelectedItem is not null && _recording is null;
        EditSkillButton.IsEnabled = DeleteSkillButton.IsEnabled = SkillList.SelectedItem is not null;
        RecordButton.IsEnabled = _recording is not null || !busy;
        RecordButton.Content = _recording is null ? "Record a task" : $"Stop recording ({_recording.Count} steps)";
    }

    Flow? PickedFlow => Flows.SelectedItem is Entry e ? _flows.FirstOrDefault(f => f.Id == e.Id) : null;
    Skill? PickedSkill => SkillList.SelectedItem is Entry e ? _skills.FirstOrDefault(k => k.Id == e.Id) : null;

    void PickSaved(object sender, SelectionChangedEventArgs e) { e.Handled = true; DrawSaved(); }
    void Play(object sender, RoutedEventArgs e) { if (PickedFlow is { } f) _chat.Play(f); }
    void EditFlow(object sender, RoutedEventArgs e) { if (PickedFlow is { } f) Edit(f); }

    void Edit(Flow flow)
    {
        var w = new FlowWindow(flow, _hub, _settings.Browser, () => !_chat.View().Running) { Owner = this };
        if (w.ShowDialog() != true) return;
        _stores.Flows.Save(w.Result);
        Tabs.SelectedIndex = 1;
        LoadSaved(w.Result.Id);
    }

    void SaveSteps(object sender, RoutedEventArgs e) { if (_shown is not null && _chat.ToFlow(_shown) is { } f) Edit(f); }

    async void Record(object sender, RoutedEventArgs e)
    {
        RecordButton.IsEnabled = false;
        try
        {
            if (_recording is null)
            {
                _recording = [];
                try { await _hub.Send(_settings.Browser, new { name = "record_start" }); }
                catch { _recording = null; throw; }
                return;
            }
            try { await _hub.Send(_settings.Browser, new { name = "record_stop" }); }
            finally
            {
                var steps = _recording;
                _recording = null;
                if (steps.Count > 0) Edit(new Flow { Name = $"Recorded {DateTime.Now:g}", Steps = Clickloom.Core.Flow.Tidy(steps) });
            }
        }
        catch (BrowserException x) { MessageBox.Show(this, x.Message, "Clickloom"); }
        finally { DrawSaved(); }
    }

    async void Learn(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } id || _learning is not null) return;
        _learning = new();
        LearnButton.Content = "Writing…";
        Draw();
        try { if (await _chat.ToSkill(id, _learning.Token) is { } draft) Edit(draft); }
        catch (Exception x) when (x is ModelException or HttpRequestException or IOException or InvalidOperationException or TimeoutException) { MessageBox.Show(this, x.Message, "Clickloom"); }
        finally { _learning = null; LearnButton.Content = "Learn a skill…"; Draw(); }
    }

    void EditSkill(object sender, RoutedEventArgs e) { if (PickedSkill is { } k) Edit(k); }

    void Edit(Skill skill)
    {
        var w = new SkillWindow(skill) { Owner = this };
        if (w.ShowDialog() != true) return;
        _stores.Skills.Save(w.Result);
        Tabs.SelectedIndex = 2;
        LoadSaved(w.Result.Id);
    }

    bool Sure(string what, string name) => MessageBox.Show(this, $"Delete this {what}? This cannot be undone.\n\n{name}", "Clickloom", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    void DeleteFlow(object sender, RoutedEventArgs e) { if (PickedFlow is { } f && Sure("saved task", f.Name)) { _stores.Flows.Delete(f.Id); LoadSaved(); } }
    void DeleteSkill(object sender, RoutedEventArgs e) { if (PickedSkill is { } k && Sure("skill", k.Name)) { _stores.Skills.Delete(k.Id); LoadSaved(); } }

    // Both run on another thread, because a task can also be started from the browser.
    async Task<IModel?> GetModel(ChatSession chat, CancellationToken ct)
    {
        var name = _settings.Model;
        if (Settings.Cloud.Contains(name))
        {
            if (_settings.GetKey(name) is { } key) return Settings.CloudModel(_http, name, _settings.ModelNames[name], key);
            chat.Say(Team.Info, $"Add your {name} API key first. The button is at the top of the Clickloom app.");
            return null;
        }
        var size = name.Replace("Bonsai ", "");
        if (!_bonsai.IsReady(size))
        {
            if (!await chat.Ask($"Download the AI model Bonsai {size}? It is about {(size == "4B" ? "1.2" : "2.6")} GB and is needed only once.", ct)) return null;
            chat.Say(Team.Info, "Downloading the AI model…");
            void Show(double? share) => Dispatcher.BeginInvoke(() => { Progress.Visibility = share is null ? Visibility.Collapsed : Visibility.Visible; Progress.Value = share ?? 0; });
            try { await _bonsai.Download(size, new Progress<(string What, double Share)>(p => Show(p.Share)), ct); }
            finally { Show(null); }
        }
        if (_llama is null || _llamaSize != size)
        {
            _llama?.Dispose(); _llama = null;
            chat.Say(Team.Info, "Starting the AI model…");
            _llama = await _bonsai.Start(size, ct);
            _llamaSize = size;
        }
        return Bonsai.Model(_http, _llama.BaseUrl + "/v1");
    }

    async Task<ISearch> GetSearch(ChatSession chat, CancellationToken ct)
    {
        if (_searx is null)
            try { _searx = await Searx.Start(Path.Combine(AppContext.BaseDirectory, "search"), Path.Combine(Settings.DataDir, "search"), _http, ct); }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or DirectoryNotFoundException)
            {
                chat.Say(Team.Info, "The built-in search did not start, so the browser will search instead.");
                return new NoSearch();
            }
        return new SearxSearch(_http, _searx.BaseUrl);
    }

    void OpenKeys(object sender, RoutedEventArgs e) => new KeysWindow(_settings) { Owner = this }.ShowDialog();

    sealed class NoSearch : ISearch { public Task<IReadOnlyList<SearchHit>> Find(string query, CancellationToken ct) => Task.FromResult<IReadOnlyList<SearchHit>>([]); }
}
