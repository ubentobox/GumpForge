using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GumpForge.App.Views;

public partial class CodePanelView : UserControl
{
    public CodePanelView()
    {
        InitializeComponent();
    }

    private MainWindow? MainWindow => this.VisualRoot as MainWindow;

    private void CopyCode_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.CopyCode_Click(sender, e);
    }

    private void OpenScriptsFolder_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.OpenScriptsFolder_Click(sender, e);
    }

    private void ScriptSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        MainWindow?.ScriptSearch_TextChanged(sender, e);
    }

    private void SearchOption_Changed(object? sender, RoutedEventArgs e)
    {
        MainWindow?.SearchOption_Changed(sender, e);
    }

    private void ScriptFile_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        MainWindow?.ScriptFile_SelectionChanged(sender, e);
    }
}
