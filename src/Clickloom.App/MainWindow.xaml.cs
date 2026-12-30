using System.IO;
using System.Net.Http;
using System.Windows;
using Clickloom.Core;

namespace Clickloom.App;

public partial class MainWindow : Window
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };
    readonly Settings _settings = Settings.Load();
    readonly BrowserHub _hub = new();
    readonly Bonsai _bonsai;
    LocalServer? _searx, _llama;
    string? _llamaSize;
    CancellationTokenSource? _running;

    public MainWindow()
    {
        InitializeComponent();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Clickloom/0.1");
        _bonsai = new Bonsai(Settings.DataDir, _http);
        BrowserBox.ItemsSource = new[] { "chrome", "firefox" };
        BrowserBox.SelectedItem = _settings.Browser;
        ModelBox.ItemsSource = Bonsai.Sizes.Select(s => "Bonsai " + s).Concat(Settings.Cloud).ToList();
        ModelBox.SelectedItem = _settings.Model;
        BrowserBox.SelectionChanged += (_, _) => { _settings.Browser = (string)BrowserBox.SelectedItem; _settings.Save(); ShowStatus(); };
        ModelBox.SelectionChanged += (_, _) => { _settings.Model = (string)ModelBox.SelectedItem; _settings.Save(); ShowStatus(); };
        _hub.Changed += () => Dispatcher.BeginInvoke(ShowStatus);
        _hub.Start();
        ShowStatus();
        Closing += (_, _) => { _running?.Cancel(); _searx?.Dispose(); _llama?.Dispose(); };
    }

    void ShowStatus()
    {
        var on = _hub.Browsers.Contains(_settings.Browser);
        Status.Text = on ? $"The {_settings.Browser} extension is connected." : $"The {_settings.Browser} extension is not connected. Open {_settings.Browser} and turn the extension on.";
        var cloud = Settings.Cloud.Contains(_settings.Model);
        CloudNote.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        CloudNote.Text = $"With {_settings.Model}, the text of the pages in your task is sent to that company, and it charges your API key.";
    }

    void Say(string text) => Dispatcher.Invoke(() => { Log.AppendText(text + Environment.NewLine); Log.ScrollToEnd(); });

    async void Run(object sender, RoutedEventArgs e)
    {
        var task = TaskBox.Text.Trim();
        if (task.Length == 0) { TaskBox.Focus(); return; }
        RunButton.IsEnabled = false; StopButton.IsEnabled = true;
        Log.Clear();
        _running = new();
        var ct = _running.Token;
        try
        {
            var model = await GetModel(ct);
            if (model is null) return;
            var agent = new Agent(model, _hub, _settings.Browser, await GetSearch(ct), Approve, Say);
            var result = await Task.Run(() => agent.Run(task, ct), ct);
            Say($"\n{(result.Ok ? "Finished" : "Not finished")}: {result.Answer}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Say("\nStopped."); }
        catch (Exception x) when (x is ModelException or BrowserException or HttpRequestException or IOException or InvalidOperationException or TimeoutException or OperationCanceledException) { Say("\nProblem: " + x.Message); }
        finally { RunButton.IsEnabled = true; StopButton.IsEnabled = false; Progress.Visibility = Visibility.Collapsed; }
    }

    void Stop(object sender, RoutedEventArgs e) => _running?.Cancel();

    Task<bool> Approve(string what) => Dispatcher.InvokeAsync(() =>
    {
        Activate();
        return MessageBox.Show(this, $"Allow this step?\n\n{what}", "Clickloom asks first", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }).Task;

    async Task<IModel?> GetModel(CancellationToken ct)
    {
        if (Settings.Cloud.Contains(_settings.Model))
        {
            if (_settings.GetKey(_settings.Model) is { } key) return Settings.CloudModel(_http, _settings.Model, _settings.ModelNames[_settings.Model], key);
            Say($"Add your {_settings.Model} API key first, under API keys.");
            return null;
        }
        var size = _settings.Model.Replace("Bonsai ", "");
        if (!_bonsai.IsReady(size))
        {
            var gb = size == "4B" ? "1.2" : "2.6";
            if (MessageBox.Show(this, $"Bonsai {size} needs a download of about {gb} GB the first time. Download it now?", "Clickloom", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return null;
            Progress.Visibility = Visibility.Visible;
            Say("Downloading the AI model…");
            await _bonsai.Download(size, new Progress<(string What, double Share)>(p => Progress.Value = p.Share), ct);
            Progress.Visibility = Visibility.Collapsed;
        }
        if (_llama is null || _llamaSize != size)
        {
            _llama?.Dispose(); _llama = null;
            Say("Starting the AI model…");
            _llama = await _bonsai.Start(size, ct);
            _llamaSize = size;
        }
        return Bonsai.Model(_http, _llama);
    }

    async Task<ISearch> GetSearch(CancellationToken ct)
    {
        if (_searx is null)
            try { _searx = await Searx.Start(Path.Combine(AppContext.BaseDirectory, "search"), Path.Combine(Settings.DataDir, "search"), _http, ct); }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or DirectoryNotFoundException)
            {
                Say("The built-in search did not start, so the browser will search instead.");
                return new NoSearch();
            }
        return new SearxSearch(_http, _searx.BaseUrl);
    }

    void OpenKeys(object sender, RoutedEventArgs e) => new KeysWindow(_settings) { Owner = this }.ShowDialog();

    sealed class NoSearch : ISearch { public Task<IReadOnlyList<SearchHit>> Find(string query, CancellationToken ct) => Task.FromResult<IReadOnlyList<SearchHit>>([]); }
}
