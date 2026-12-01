using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GumpForge.App.ViewModels;
using GumpForge.Core.Models;
using GumpForge.Core.Serialization;

namespace GumpForge.App.Views;

public partial class ProfileManagerWindow : Window
{
    private readonly MainWindowViewModel _mainVm;
    private readonly List<ProfileEntry> _profiles = [];

    public ProfileManagerWindow() : this(new MainWindowViewModel()) { }

    public ProfileManagerWindow(MainWindowViewModel mainVm)
    {
        InitializeComponent();
        _mainVm = mainVm;

        LoadActiveProfileFields();
        RefreshProfilesList();
    }

    private void LoadActiveProfileFields()
    {
        var profile = _mainVm.ActiveProfile;
        var prefs = profile?.Preferences ?? new EditorPreferences();

        SetText("ProfileNameBox", profile?.ProfileName ?? "My Shard");
        SetText("ClientPathBox", !string.IsNullOrEmpty(profile?.ClientDataPath) ? profile.ClientDataPath : (_mainVm.ClientDataPath ?? string.Empty));
        SetText("ScriptsPathBox", !string.IsNullOrEmpty(profile?.ServerScriptsPath) ? profile.ServerScriptsPath : _mainVm.ServerScriptsPath);
        SetText("TemplatesPathBox", profile?.TemplatesDirectoryPath ?? string.Empty);

        SetText("GridSizeBox", prefs.GridSize.ToString(CultureInfo.InvariantCulture));
        SetText("SnapResBox", prefs.SnapResolution.ToString(CultureInfo.InvariantCulture));
        SetText("CanvasWBox", prefs.DefaultCanvasWidth.ToString(CultureInfo.InvariantCulture));
        SetText("CanvasHBox", prefs.DefaultCanvasHeight.ToString(CultureInfo.InvariantCulture));

        var gridChk = this.FindControl<CheckBox>("GridVisibleCheck");
        if (gridChk is not null) gridChk.IsChecked = prefs.GridVisible;
        var rulerChk = this.FindControl<CheckBox>("RulersVisibleCheck");
        if (rulerChk is not null) rulerChk.IsChecked = prefs.ShowRulers;

        var pathLbl = this.FindControl<TextBlock>("ProfileFilePathLabel");
        if (pathLbl is not null)
        {
            pathLbl.Text = !string.IsNullOrEmpty(profile?.ProfileFilePath)
                ? $"Profile file: {profile.ProfileFilePath}"
                : $"Will save to: {ProfileSerializer.DefaultProfilesDirectory}";
        }
    }

    private void RefreshProfilesList()
    {
        _profiles.Clear();
        foreach (var file in ProfileSerializer.DiscoverProfiles())
        {
            _profiles.Add(new ProfileEntry
            {
                Name = ProfileSerializer.GetProfileNameFromPath(file),
                Path = file
            });
        }

        var lb = this.FindControl<ListBox>("ProfilesList");
        if (lb is not null)
        {
            lb.ItemsSource = null;
            lb.ItemsSource = _profiles;

            if (_mainVm.ActiveProfile is not null)
            {
                int activeIdx = _profiles.FindIndex(p =>
                    p.Path.Equals(_mainVm.ActiveProfile.ProfileFilePath, StringComparison.OrdinalIgnoreCase));
                if (activeIdx >= 0) lb.SelectedIndex = activeIdx;
            }
        }
    }

    private async void BrowseClient_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select UO Client Data Folder",
            AllowMultiple = false
        });
        if (folders.Count > 0)
            SetText("ClientPathBox", folders[0].Path.LocalPath);
    }

    private async void BrowseScripts_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Server Scripts Folder",
            AllowMultiple = false
        });
        if (folders.Count > 0)
            SetText("ScriptsPathBox", folders[0].Path.LocalPath);
    }

    private async void BrowseTemplates_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Templates Directory",
            AllowMultiple = false
        });
        if (folders.Count > 0)
            SetText("TemplatesPathBox", folders[0].Path.LocalPath);
    }

    private void ResetTemplatesPath_Click(object? sender, RoutedEventArgs e)
    {
        SetText("TemplatesPathBox", string.Empty);
    }

    private async void SaveAndApply_Click(object? sender, RoutedEventArgs e)
    {
        var profile = _mainVm.ActiveProfile ?? new ShardProfile();
        string name = GetText("ProfileNameBox").Trim();
        profile.ProfileName = string.IsNullOrEmpty(name) ? "Default" : name;
        profile.ClientDataPath = GetText("ClientPathBox").Trim();
        profile.ServerScriptsPath = GetText("ScriptsPathBox").Trim();
        profile.TemplatesDirectoryPath = GetText("TemplatesPathBox").Trim();

        profile.Preferences.GridSize = ParsePositiveInt("GridSizeBox", 10);
        profile.Preferences.SnapResolution = ParsePositiveInt("SnapResBox", 5);
        profile.Preferences.DefaultCanvasWidth = ParsePositiveInt("CanvasWBox", 600);
        profile.Preferences.DefaultCanvasHeight = ParsePositiveInt("CanvasHBox", 400);
        profile.Preferences.GridVisible = this.FindControl<CheckBox>("GridVisibleCheck")?.IsChecked ?? true;
        profile.Preferences.ShowRulers = this.FindControl<CheckBox>("RulersVisibleCheck")?.IsChecked ?? true;

        await ProfileSerializer.SaveAsync(profile);
        _mainVm.ApplyProfile(profile);
        RefreshProfilesList();
        SetStatus($"✅ Saved & applied profile '{profile.ProfileName}'.");
        Close(true);
    }

    private async void SwitchSelected_Click(object? sender, RoutedEventArgs e)
    {
        var lb = this.FindControl<ListBox>("ProfilesList");
        if (lb?.SelectedItem is not ProfileEntry entry) return;

        var loaded = await ProfileSerializer.LoadAsync(entry.Path);
        if (loaded is not null)
        {
            _mainVm.ApplyProfile(loaded);
            LoadActiveProfileFields();
            SetStatus($"✅ Switched to profile '{loaded.ProfileName}'.");
            var tabs = this.FindControl<TabControl>("ManagerTabs");
            if (tabs is not null) tabs.SelectedIndex = 0;
        }
    }

    private async void NewProfile_Click(object? sender, RoutedEventArgs e)
    {
        var created = new ShardProfile
        {
            ProfileName = $"Shard Profile {_profiles.Count + 1}",
            ClientDataPath = _mainVm.ClientDataPath ?? string.Empty,
            ServerScriptsPath = _mainVm.ServerScriptsPath
        };
        await ProfileSerializer.SaveAsync(created);
        _mainVm.ApplyProfile(created);
        LoadActiveProfileFields();
        RefreshProfilesList();
        SetStatus($"✨ Created profile '{created.ProfileName}'.");
        var tabs = this.FindControl<TabControl>("ManagerTabs");
        if (tabs is not null) tabs.SelectedIndex = 0;
    }

    private async void BrowseProfileFile_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Shard Profile (.gfprofile)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("GumpForge Profile") { Patterns = ["*.gfprofile"] }]
        });
        if (files.Count == 0) return;

        var loaded = await ProfileSerializer.LoadAsync(files[0].Path.LocalPath);
        if (loaded is not null)
        {
            _mainVm.ApplyProfile(loaded);
            LoadActiveProfileFields();
            RefreshProfilesList();
            SetStatus($"📂 Loaded profile '{loaded.ProfileName}'.");
        }
    }

    private void DeleteSelectedProfile_Click(object? sender, RoutedEventArgs e)
    {
        var lb = this.FindControl<ListBox>("ProfilesList");
        if (lb?.SelectedItem is not ProfileEntry entry) return;

        try
        {
            if (File.Exists(entry.Path))
                File.Delete(entry.Path);
            RefreshProfilesList();
            SetStatus($"🗑 Deleted profile '{entry.Name}'.");
        }
        catch (Exception ex)
        {
            SetStatus($"⛔ Delete failed: {ex.Message}");
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void SetStatus(string msg)
    {
        var lbl = this.FindControl<TextBlock>("StatusLabel");
        if (lbl is not null) lbl.Text = msg;
    }

    private string GetText(string name) => this.FindControl<TextBox>(name)?.Text ?? string.Empty;
    private void SetText(string name, string value)
    {
        var tb = this.FindControl<TextBox>(name);
        if (tb is not null) tb.Text = value;
    }

    private int ParsePositiveInt(string name, int fallback) =>
        int.TryParse(GetText(name).Trim(), out int v) && v > 0 ? v : fallback;
}
