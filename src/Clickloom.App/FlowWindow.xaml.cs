using System.Windows;
using System.Windows.Controls;
using Clickloom.Core;

namespace Clickloom.App;

/// <summary>The step list of a saved task.</summary>
public partial class FlowWindow : Window
{
    // Steps that need no element. The others come from recording or from the AI.
    static readonly (string Label, string Action, string Text)[] New =
        [("Open a page", "open", "https://"), ("Wait", "wait", "2"), ("Go back", "back", ""), ("Close this tab", "close_tab", ""), ("Read the page", "read", ""), ("Read the tables", "read_table", "")];

    readonly List<FlowStep> _steps;
    readonly BrowserHub _hub;
    readonly string _browser;
    readonly Func<bool> _free;
    readonly CancellationTokenSource _closed = new();
    bool _drawing;
    public Flow Result { get; private set; }

    public FlowWindow(Flow flow, BrowserHub hub, string browser, Func<bool> free)
    {
        InitializeComponent();
        (Result, _steps, _hub, _browser, _free) = (flow, [.. flow.Steps], hub, browser, free);
        NameBox.Text = flow.Name;
        AddBox.ItemsSource = New.Select(n => n.Label).ToList();
        Draw(0);
        Closed += (_, _) => _closed.Cancel();
    }

    int At => List.SelectedIndex;

    void Draw(int select)
    {
        _drawing = true;
        List.ItemsSource = _steps.Select((s, i) => $"{i + 1}. {s.Label}{(s.Ask ? "  (asks first)" : "")}").ToList();
        List.SelectedIndex = Math.Min(select, _steps.Count - 1);
        _drawing = false;
        ShowStep();
    }

    void Pick(object sender, SelectionChangedEventArgs e) { if (!_drawing) ShowStep(); }

    void ShowStep()
    {
        var s = At >= 0 ? _steps[At] : null;
        UpButton.IsEnabled = At > 0;
        DownButton.IsEnabled = At >= 0 && At < _steps.Count - 1;
        RemoveButton.IsEnabled = TestButton.IsEnabled = s is not null;
        _drawing = true;
        var label = s?.Action switch
        {
            "open" => "Web address", "type" when s.Secret => "Password. Leave it empty to be asked each time.", "type" => "Text to type",
            "select" => "Option to choose", "wait" => "Seconds, or words to wait for on the page", _ => null,
        };
        TextLabel.Text = label ?? "";
        TextLabel.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        StepText.Visibility = label is null || s!.Secret ? Visibility.Collapsed : Visibility.Visible;
        StepSecret.Visibility = s?.Secret == true ? Visibility.Visible : Visibility.Collapsed;
        StepText.Text = s is { Secret: false } ? s.Text : "";
        StepSecret.Password = s is { Secret: true } ? s.Text : "";
        AskBox.Visibility = s?.Target is null ? Visibility.Collapsed : Visibility.Visible;
        AskBox.IsChecked = s?.Ask;
        _drawing = false;
    }

    void Change(Func<FlowStep, FlowStep> change)
    {
        if (_drawing || At < 0) return;
        var at = At;
        _steps[at] = change(_steps[at]);
        // Only the list is drawn again, so the cursor stays where the user types.
        _drawing = true;
        List.ItemsSource = _steps.Select((s, i) => $"{i + 1}. {s.Label}{(s.Ask ? "  (asks first)" : "")}").ToList();
        List.SelectedIndex = at;
        _drawing = false;
    }

    void TextEdited(object sender, TextChangedEventArgs e) => Change(s => s with { Text = StepText.Text });
    void SecretEdited(object sender, RoutedEventArgs e) => Change(s => s with { Text = StepSecret.Password });
    void AskEdited(object sender, RoutedEventArgs e) => Change(s => s with { Ask = AskBox.IsChecked == true });

    void Up(object sender, RoutedEventArgs e) => Move(-1);
    void Down(object sender, RoutedEventArgs e) => Move(1);
    void Move(int by)
    {
        var at = At;
        (_steps[at], _steps[at + by]) = (_steps[at + by], _steps[at]);
        Draw(at + by);
    }
    void Remove(object sender, RoutedEventArgs e) { var at = At; _steps.RemoveAt(at); Draw(at); }

    void Add(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (AddBox.SelectedIndex < 0) return;
        var n = New[AddBox.SelectedIndex];
        var at = At + 1;
        _steps.Insert(at, new FlowStep { Action = n.Action, Text = n.Text });
        AddBox.SelectedIndex = -1;
        Draw(at);
    }

    async void Test(object sender, RoutedEventArgs e)
    {
        if (!_free()) { Note.Text = "Another task is running."; return; }
        var step = _steps[At];
        TestButton.IsEnabled = false;
        Note.Text = "Testing…";
        try
        {
            var user = new AskUser(
                q => Dispatcher.InvokeAsync(() => MessageBox.Show(this, $"Allow this step?\n\n{q}", "Clickloom", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes).Task,
                _ => Dispatcher.InvokeAsync(() => { MessageBox.Show(this, "Type the password in this window first. You can empty it again after the test.", "Clickloom"); return (string?)null; }).Task);
            var changed = "";
            var ct = _closed.Token;
            var r = await Task.Run(() => new Player(_hub, _browser, user, t => { if (t.StartsWith(' ')) changed = t.Trim() + " "; }).Run([step], ct), ct);
            Note.Text = r.Ok ? $"{changed}It worked." : r.Answer;
        }
        catch (BrowserException x) { Note.Text = x.Message; }
        catch (OperationCanceledException) { }
        finally { TestButton.IsEnabled = At >= 0; }
    }

    void Save(object sender, RoutedEventArgs e)
    {
        if (NameBox.Text.Trim() == "") { Note.Text = "Give it a name first."; NameBox.Focus(); return; }
        if (_steps.Count == 0) { Note.Text = "Add at least one step first."; return; }
        Result = Result with { Name = NameBox.Text.Trim(), Steps = _steps };
        DialogResult = true;
    }
}
