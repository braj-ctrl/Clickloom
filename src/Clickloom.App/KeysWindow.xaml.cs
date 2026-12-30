using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Clickloom.Core;

namespace Clickloom.App;

public partial class KeysWindow : Window
{
    readonly Settings _settings;
    readonly List<(string Service, PasswordBox Key, TextBox Model)> _rows = [];

    public KeysWindow(Settings settings)
    {
        InitializeComponent();
        _settings = settings;
        foreach (var s in Settings.Cloud)
        {
            var key = new PasswordBox { Password = settings.GetKey(s) ?? "" };
            var model = new TextBox { Text = settings.ModelNames[s], Margin = new Thickness(0, 4, 0, 12) };
            AutomationProperties.SetName(key, s + " API key");
            AutomationProperties.SetName(model, s + " model name");
            Rows.Children.Add(new TextBlock { Text = s + ": key, then model name", Margin = new Thickness(0, 0, 0, 4) });
            Rows.Children.Add(key);
            Rows.Children.Add(model);
            _rows.Add((s, key, model));
        }
    }

    void Save(object sender, RoutedEventArgs e)
    {
        foreach (var (s, key, model) in _rows)
        {
            _settings.SetKey(s, key.Password.Trim());
            if (model.Text.Trim() is { Length: > 0 } m) _settings.ModelNames[s] = m;
        }
        _settings.Save();
        DialogResult = true;
    }
}
