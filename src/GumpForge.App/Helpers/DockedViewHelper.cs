using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using GumpForge.App.ViewModels;
using GumpForge.App.Views;

namespace GumpForge.App.Helpers;

/// <summary>
/// Resolves MainWindow and keeps Dock.Avalonia Tool/Document view DataContexts synchronized
/// with MainWindowViewModel (both when docked and when floated into detached HostWindows).
/// </summary>
public static class DockedViewHelper
{
    public static MainWindow? FindMainWindow(Control control)
    {
        if (TopLevel.GetTopLevel(control) is MainWindow mw)
            return mw;

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow is MainWindow appMain)
            return appMain;

        return null;
    }

    public static void EnsureMainViewModel(Control control, Action<MainWindow>? onRegister = null)
    {
        var mainWin = FindMainWindow(control);
        if (mainWin is null) return;

        if (mainWin.DataContext is MainWindowViewModel vm && !ReferenceEquals(control.DataContext, vm))
        {
            control.DataContext = vm;
        }

        onRegister?.Invoke(mainWin);
    }
}
