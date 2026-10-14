using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GumpForge.App.Views;

public partial class AssetBrowserView : UserControl
{
    public AssetBrowserView()
    {
        InitializeComponent();
    }

    private MainWindow? MainWindow => this.VisualRoot as MainWindow;

    private void AssetDisplayName_LostFocus(object? sender, RoutedEventArgs e)
    {
        MainWindow?.AssetDisplayName_LostFocus(sender, e);
    }

    private void AddTag_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.AddTag_Click(sender, e);
    }

    private void BulkAddTag_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.BulkAddTag_Click(sender, e);
    }

    private void CreateCollection_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow?.CreateCollection_Click(sender, e);
    }

    private void AssetBrowser_DoubleTapped(object? sender, TappedEventArgs e)
    {
        MainWindow?.AssetBrowser_DoubleTapped(sender, e);
    }

    private void AssetBrowser_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        MainWindow?.AssetBrowser_SelectionChanged(sender, e);
    }

    private void AssetThumbnail_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        MainWindow?.AssetThumbnail_PointerPressed(sender, e);
    }
}
