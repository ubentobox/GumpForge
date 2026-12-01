using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GumpForge.App.ViewModels;

namespace GumpForge.App.Views;

public partial class AssetPickerWindow : Window
{
    private readonly List<AssetThumbnail> _allThumbnails;
    public int? SelectedGumpId { get; private set; }

    public AssetPickerWindow() : this([], null) { }

    public AssetPickerWindow(IEnumerable<AssetThumbnail> thumbnails, string? initialFilter = null, int? initialId = null)
    {
        InitializeComponent();
        _allThumbnails = thumbnails.ToList();

        var search = this.FindControl<TextBox>("SearchBox");
        var manual = this.FindControl<TextBox>("ManualIdBox");
        if (manual is not null && initialId.HasValue && initialId.Value > 0)
            manual.Text = initialId.Value.ToString(CultureInfo.InvariantCulture);

        if (search is not null && !string.IsNullOrWhiteSpace(initialFilter))
            search.Text = initialFilter;

        ApplyFilter();
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var search = this.FindControl<TextBox>("SearchBox")?.Text?.Trim() ?? string.Empty;
        var list = this.FindControl<ListBox>("AssetList");
        var countLabel = this.FindControl<TextBlock>("CountLabel");
        if (list is null) return;

        IEnumerable<AssetThumbnail> filtered = _allThumbnails;
        if (!string.IsNullOrEmpty(search))
        {
            filtered = filtered.Where(t =>
                t.GumpId.ToString(CultureInfo.InvariantCulture).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                t.Label.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(t.DisplayName) && t.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                t.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase)));
        }

        var items = filtered.Take(400).ToList();
        list.ItemsSource = items;
        if (countLabel is not null)
        {
            countLabel.Text = _allThumbnails.Count == 0
                ? "No client art loaded — enter a manual Gump ID above or open a UO Client Folder first."
                : $"Showing {items.Count} of {_allThumbnails.Count} assets";
        }
    }

    private void AssetList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var list = this.FindControl<ListBox>("AssetList");
        var info = this.FindControl<TextBlock>("SelectedInfoLabel");
        var selectBtn = this.FindControl<Button>("SelectBtn");
        var manual = this.FindControl<TextBox>("ManualIdBox");

        if (list?.SelectedItem is AssetThumbnail thumb)
        {
            SelectedGumpId = thumb.GumpId;
            if (info is not null)
                info.Text = $"Selected: {thumb.DisplayLabel} ({thumb.GumpId} / 0x{thumb.GumpId:X4}) — {thumb.SizeLabel}";
            if (manual is not null)
                manual.Text = thumb.GumpId.ToString(CultureInfo.InvariantCulture);
            if (selectBtn is not null)
                selectBtn.IsEnabled = true;
        }
    }

    private void AssetList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (SelectedGumpId.HasValue)
            Close(true);
    }

    private void UseManualId_Click(object? sender, RoutedEventArgs e)
    {
        var raw = this.FindControl<TextBox>("ManualIdBox")?.Text?.Trim() ?? string.Empty;
        if (TryParseId(raw, out int id))
        {
            SelectedGumpId = id;
            Close(true);
        }
    }

    private void Select_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedGumpId.HasValue)
            Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        SelectedGumpId = null;
        Close(false);
    }

    public static bool TryParseId(string? raw, out int id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
    }
}
