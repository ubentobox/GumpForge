using System;
using Avalonia;
using Avalonia.Controls;
using GumpForge.App.Helpers;
using GumpForge.App.ViewModels;

namespace GumpForge.App.Views;

public partial class CanvasView : UserControl
{
    public CanvasView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterCanvasView(this));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel)
            DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterCanvasView(this));
    }
}
