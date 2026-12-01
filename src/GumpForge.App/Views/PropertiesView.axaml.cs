using System;
using Avalonia;
using Avalonia.Controls;
using GumpForge.App.Helpers;
using GumpForge.App.ViewModels;

namespace GumpForge.App.Views;

public partial class PropertiesView : UserControl
{
    public PropertiesView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterPropertiesView(this));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel)
            DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterPropertiesView(this));
    }

    private void ColorTag_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox cb && cb.SelectedItem is ComboBoxItem item &&
            DataContext is MainWindowViewModel vm && vm.Selection.PrimarySelection is not null)
        {
            vm.Selection.PrimarySelection.ColorTag = item.Tag?.ToString() ?? string.Empty;
        }
    }
}
