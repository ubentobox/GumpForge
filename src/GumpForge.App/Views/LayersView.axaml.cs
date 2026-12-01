using System;
using Avalonia;
using Avalonia.Controls;
using GumpForge.App.Helpers;
using GumpForge.App.ViewModels;

namespace GumpForge.App.Views;

public partial class LayersView : UserControl
{
    public LayersView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterLayersView(this));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel)
            DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterLayersView(this));
    }

    private void LayerElement_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        DockedViewHelper.FindMainWindow(this)?.LayerElement_SelectionChanged(sender, e);
    }
}
