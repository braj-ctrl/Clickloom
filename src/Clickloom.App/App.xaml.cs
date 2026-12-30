using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clickloom.Core;
using System.Windows;

namespace Clickloom.App;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Numbers and dates that the agents exchange look the same on every PC.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (e.Args is ["--check-windows", var folder]) { CheckWindows(folder); return; }
        _single = new Mutex(true, $"Clickloom-{Environment.UserName}", out var first);
        if (!first) { MessageBox.Show("Clickloom is already open.", "Clickloom"); Shutdown(); return; }
        DispatcherUnhandledException += (_, x) => { MessageBox.Show(x.Exception.Message, "Clickloom", MessageBoxButton.OK, MessageBoxImage.Error); x.Handled = true; };
        base.OnStartup(e);
        new MainWindow().Show();
    }

    /// <summary>For automatic tests: opens every window with example content, saves a picture of each, and ends.</summary>
    async void CheckWindows(string folder)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, x) => { x.Handled = true; Fail(x.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Fail((Exception)x.ExceptionObject);
        void Fail(Exception x) { File.AppendAllText(Path.Combine(folder, "window-error.txt"), x + "\n"); Shutdown(1); }
        try
        {
            await using var hub = new BrowserHub("clickloom-check");
            var button = new JsonObject { ["role"] = "button", ["name"] = "Place it" };
            var flow = new Flow { Name = "Order a lamp", Steps = [new() { Action = "open", Text = "https://example.com/" }, new() { Action = "type", Target = new JsonObject { ["role"] = "password", ["name"] = "Password" }, Secret = true }, new() { Action = "click", Target = button, Ask = true }] };
            var windows = new (string Name, Func<Window> Make)[]
            {
                ("steps", () => new FlowWindow(flow, hub, "chrome", () => true)),
                ("skill", () => new SkillWindow(new Skill { Name = "Order from a shop", When = "Ordering in the example shop", Advice = "Go straight to the order form." })),
                ("keys", () => new KeysWindow(new Settings())),
                ("main", () => new MainWindow()),
            };
            foreach (var (name, make) in windows)
            {
                var w = make();
                w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                w.Show();
                await Task.Delay(1000);
                var content = (FrameworkElement)w.Content;
                var picture = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var back = new DrawingVisual();
                using (var d = back.RenderOpen()) d.DrawRectangle(Brushes.White, null, new Rect(0, 0, w.ActualWidth, w.ActualHeight));
                picture.Render(back);
                picture.Render(content);
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
                using (var file = File.Create(Path.Combine(folder, $"window-{name}.png"))) png.Save(file);
                w.Close();
            }
            Shutdown(0);
        }
        catch (Exception x) { Fail(x); }
    }
}
