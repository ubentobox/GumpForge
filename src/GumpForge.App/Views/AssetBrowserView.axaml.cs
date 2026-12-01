using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GumpForge.App.Helpers;
using GumpForge.App.ViewModels;
using GumpForge.Core.Models;

namespace GumpForge.App.Views;

public partial class AssetBrowserView : UserControl
{
    public AssetBrowserView()
    {
        InitializeComponent();
    }

    private MainWindow? MainWindow => DockedViewHelper.FindMainWindow(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterAssetBrowserView(this));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel)
            DockedViewHelper.EnsureMainViewModel(this, mw => mw.RegisterAssetBrowserView(this));
    }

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

    private void CollectionRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control ctrl && ctrl.DataContext is AssetCollection col && DataContext is MainWindowViewModel vm)
        {
            if (vm.AssetBrowser.FilterCollectionId == col.Id)
                vm.AssetBrowser.FilterCollectionId = null;
            else
                vm.AssetBrowser.FilterCollectionId = col.Id;
            e.Handled = true;
        }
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
