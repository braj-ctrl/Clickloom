using System.Windows;

namespace Clickloom.App;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        _single = new Mutex(true, $"Clickloom-{Environment.UserName}", out var first);
        if (!first) { MessageBox.Show("Clickloom is already open.", "Clickloom"); Shutdown(); return; }
        DispatcherUnhandledException += (_, x) => { MessageBox.Show(x.Exception.Message, "Clickloom", MessageBoxButton.OK, MessageBoxImage.Error); x.Handled = true; };
        base.OnStartup(e);
    }
}
