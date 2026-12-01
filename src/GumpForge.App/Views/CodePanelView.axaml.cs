using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GumpForge.App.Helpers;
using GumpForge.App.ViewModels;

namespace GumpForge.App.Views;

public partial class CodePanelView : UserControl
{
    public CodePanelView()
    {
        InitializeComponent();
    }

    private MainWindow? MainWindow => DockedViewHelper.FindMainWindow(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterCodePanelView(this));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel)
            DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterCodePanelView(this));
    }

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

    private void TemplateFilter_Changed(object? sender, SelectionChangedEventArgs e)
    {
        MainWindow?.ScriptTemplateFilter_Changed(sender, e);
    }

    private void BatchApplyTemplate_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.BatchApplyTemplate_Click(sender, e);
    }

    private void ApplyTemplate_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.ApplyTemplate_Click(sender, e);
    }
}
