using System.Windows;
using Clickloom.Core;

namespace Clickloom.App;

public partial class SkillWindow : Window
{
    public Skill Result { get; private set; }

    public SkillWindow(Skill skill)
    {
        InitializeComponent();
        Result = skill;
        (NameBox.Text, When.Text, Advice.Text) = (skill.Name, skill.When, skill.Advice);
    }

    void Save(object sender, RoutedEventArgs e)
    {
        if (NameBox.Text.Trim() == "") { NameBox.Focus(); return; }
        Result = Result with { Name = NameBox.Text.Trim(), When = When.Text.Trim(), Advice = Advice.Text.Trim() };
        DialogResult = true;
    }
}
