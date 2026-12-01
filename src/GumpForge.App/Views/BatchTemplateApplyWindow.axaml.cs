using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using GumpForge.App.ViewModels;
using GumpForge.Core.Models;
using GumpForge.Core.Services;
using GumpForge.Parsers;
using GumpForge.ScriptAnalysis;

namespace GumpForge.App.Views;

public partial class BatchQueueEntry : ObservableObject
{
    public required IndexedScript Script { get; init; }
    public string FileName => Script.FileName;
    public string RelativePath => Script.RelativePath;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isApproved;
    [ObservableProperty] private bool _canApprove;
    [ObservableProperty] private string _statusText = "Pending";
    [ObservableProperty] private string _statusColor = "#888888";

    public GumpDocument? ParsedDocument { get; set; }
    public TemplateApplicationPlan? Plan { get; set; }
    public ScriptPatchResult? PatchResult { get; set; }
    public bool IsCleanMatch { get; set; }
}

public partial class BatchTemplateApplyWindow : Window
{
    private readonly MainWindowViewModel _mainVm;
    private readonly List<BatchQueueEntry> _allEntries = [];
    private List<BatchQueueEntry> _visibleEntries = [];

    public int DeployedFileCount { get; private set; }

    public BatchTemplateApplyWindow() : this(new MainWindowViewModel()) { }

    public BatchTemplateApplyWindow(MainWindowViewModel mainVm, GumpStyleTemplate? initialTemplate = null)
    {
        InitializeComponent();
        _mainVm = mainVm;

        var tplCombo = this.FindControl<ComboBox>("TemplateCombo");
        if (tplCombo is not null)
        {
            tplCombo.ItemsSource = _mainVm.CustomTemplates;
            tplCombo.SelectedItem = initialTemplate ?? _mainVm.SelectedCustomTemplate ?? _mainVm.CustomTemplates.FirstOrDefault();
        }

        // Build script filter choices (including filter by applied template!)
        var filterCombo = this.FindControl<ComboBox>("ScriptFilterCombo");
        if (filterCombo is not null)
        {
            var filters = new List<string> { "All Gump Scripts", "Server Gump Classes Only", "Scripts with Any Template" };
            foreach (var t in _mainVm.CustomTemplates)
                filters.Add($"Using Template: {t.Id}");
            filterCombo.ItemsSource = filters;
            filterCombo.SelectedIndex = 1; // Default to Server Gump Classes Only
        }

        foreach (var s in _mainVm.IndexedScripts)
        {
            _allEntries.Add(new BatchQueueEntry { Script = s, IsSelected = false });
        }

        ApplyFilter();
    }

    private GumpStyleTemplate? ActiveTemplate =>
        this.FindControl<ComboBox>("TemplateCombo")?.SelectedItem as GumpStyleTemplate;

    private void TemplateCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        foreach (var entry in _allEntries)
        {
            entry.Plan = null;
            entry.PatchResult = null;
            entry.IsApproved = false;
            entry.CanApprove = false;
            entry.IsCleanMatch = false;
            entry.StatusText = "Pending";
            entry.StatusColor = "#888888";
        }
    }

    private void FilterChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilter();
    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var filterStr = this.FindControl<ComboBox>("ScriptFilterCombo")?.SelectedItem?.ToString() ?? "All Gump Scripts";
        var query = this.FindControl<TextBox>("SearchBox")?.Text?.Trim() ?? string.Empty;

        IEnumerable<BatchQueueEntry> q = _allEntries;

        if (filterStr == "Server Gump Classes Only")
        {
            q = q.Where(e => e.Script.HasGumpClass &&
                (e.Script.MatchedMarkers.Contains(": Gump") || e.Script.MatchedMarkers.Contains(":Gump") ||
                 e.Script.MatchedMarkers.Contains(": BaseGump") || e.Script.MatchedMarkers.Contains(":BaseGump")));
        }
        else if (filterStr == "Scripts with Any Template")
        {
            q = q.Where(e => e.Script.AppliedTemplateIds.Count > 0);
        }
        else if (filterStr.StartsWith("Using Template: ", StringComparison.Ordinal))
        {
            string tid = filterStr["Using Template: ".Length..];
            q = q.Where(e => e.Script.AppliedTemplateIds.Any(id => id.Equals(tid, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrEmpty(query))
        {
            q = q.Where(e => e.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             e.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        _visibleEntries = q.ToList();
        var lb = this.FindControl<ListBox>("QueueList");
        if (lb is not null) lb.ItemsSource = _visibleEntries;
    }

    private void SelectAll_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _visibleEntries) item.IsSelected = true;
    }

    private void DeselectAll_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _visibleEntries) item.IsSelected = false;
    }

    private async void AnalyzeSelected_Click(object? sender, RoutedEventArgs e)
    {
        var template = ActiveTemplate;
        if (template is null)
        {
            SetStatus("⚠ Select a template first.");
            return;
        }

        var selected = _visibleEntries.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            SetStatus("⚠ Check one or more scripts to analyze.");
            return;
        }

        var lookup = _mainVm.TemplateLibrary.BuildLookup();
        var getDims = _mainVm.GetAssetDimensionsDelegate();
        int cleanCount = 0;
        int warnCount = 0;

        SetStatus($"⏳ Analyzing {selected.Count} script(s)...");

        await Task.Run(() =>
        {
            foreach (var entry in selected)
            {
                try
                {
                    var source = File.ReadAllText(entry.Script.FilePath);
                    var parser = new ServUoParser { SourceFilePath = entry.Script.FilePath };
                    if (_mainVm.SelectedPlayerContext is not null)
                    {
                        foreach (var v in _mainVm.SelectedPlayerContext.Variables)
                            parser.EvaluationContext[v.Name] = v.Value;
                    }

                    var parsed = parser.Parse(source);
                    if (parsed.Document is null)
                    {
                        entry.StatusText = "Parse Failed";
                        entry.StatusColor = "#ef4444";
                        entry.CanApprove = false;
                        continue;
                    }

                    _mainVm.ResolveElementDimensions(parsed.Document);
                    entry.ParsedDocument = parsed.Document;
                    entry.Plan = TemplateEngine.CreatePlan(parsed.Document, template, lookup, getDims);
                    entry.PatchResult = RoslynScriptPatcher.PatchSource(source, entry.Plan, entry.Script.FilePath);

                    if (entry.PatchResult.RequiresCompanionScaffold)
                    {
                        entry.StatusText = "Client-Rendered (Scaffold)";
                        entry.StatusColor = "#a5c8d6";
                        entry.CanApprove = false;
                        entry.IsCleanMatch = false;
                    }
                    else if (!entry.PatchResult.HasChanges)
                    {
                        entry.StatusText = "No Changes";
                        entry.StatusColor = "#777777";
                        entry.CanApprove = false;
                        entry.IsCleanMatch = false;
                    }
                    else
                    {
                        var preview = TemplateEngine.BuildPreview(entry.Plan);
                        int totalWarnings = preview.Warnings.Count + entry.PatchResult.Warnings.Count;
                        entry.CanApprove = true;

                        if (totalWarnings == 0)
                        {
                            entry.IsCleanMatch = true;
                            entry.StatusText = $"Clean ({entry.Plan.EnabledChangeCount} chg)";
                            entry.StatusColor = "#2ed573";
                            cleanCount++;
                        }
                        else
                        {
                            entry.IsCleanMatch = false;
                            entry.StatusText = $"⚠ {entry.Plan.EnabledChangeCount} chg · {totalWarnings} warn";
                            entry.StatusColor = "#ffd27d";
                            warnCount++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    entry.StatusText = $"Error: {ex.Message}";
                    entry.StatusColor = "#ef4444";
                    entry.CanApprove = false;
                }
            }
        });

        UpdateSelectedDiffPreview();
        SetStatus($"✅ Analyzed {selected.Count} script(s): {cleanCount} clean, {warnCount} with warnings. Review individually or Bulk-Approve Clean.");
    }

    private void BulkApproveClean_Click(object? sender, RoutedEventArgs e)
    {
        int approved = 0;
        foreach (var entry in _visibleEntries.Where(x => x.IsCleanMatch && x.CanApprove))
        {
            entry.IsApproved = true;
            approved++;
        }
        SetStatus($"✓ Bulk-approved {approved} clean script(s).");
    }

    private async void ReviewSelected_Click(object? sender, RoutedEventArgs e)
    {
        var lb = this.FindControl<ListBox>("QueueList");
        if (lb?.SelectedItem is not BatchQueueEntry entry)
        {
            SetStatus("⚠ Select a script row first.");
            return;
        }

        if (entry.Plan is null)
        {
            entry.IsSelected = true;
            AnalyzeSelected_Click(sender, e);
            return;
        }

        var dlg = new TemplateApprovalWindow(_mainVm, entry.Plan);
        var ok = await dlg.ShowDialog<bool>(this);
        if (ok && dlg.Decision != TemplateApprovalDecision.Cancelled)
        {
            entry.PatchResult = dlg.LatestPatchResult;
            if (dlg.Decision == TemplateApprovalDecision.CommitAndDeployScript)
            {
                entry.IsApproved = false;
                entry.CanApprove = false;
                entry.StatusText = "🚀 Deployed";
                entry.StatusColor = "#2ed573";
                DeployedFileCount++;
            }
            else if (dlg.Decision == TemplateApprovalDecision.CommitAndScaffoldCompanion)
            {
                entry.StatusText = "✨ Scaffold Saved";
                entry.StatusColor = "#2ed573";
            }
            else if (entry.PatchResult is { HasChanges: true })
            {
                entry.IsApproved = true;
                entry.CanApprove = true;
                entry.StatusText = $"Reviewed ({entry.Plan.EnabledChangeCount} chg)";
                entry.StatusColor = "#2ed573";
            }
            UpdateSelectedDiffPreview();
        }
    }

    private async void DeployApproved_Click(object? sender, RoutedEventArgs e)
    {
        var toDeploy = _allEntries.Where(x => x.IsApproved && x.PatchResult is { HasChanges: true }).ToList();
        if (toDeploy.Count == 0)
        {
            SetStatus("⚠ No approved scripts with pending C# changes.");
            return;
        }

        int okCount = 0;
        int failCount = 0;
        foreach (var entry in toDeploy)
        {
            try
            {
                // Re-run patch with latest opt-out checklist state before writing
                var source = await File.ReadAllTextAsync(entry.Script.FilePath);
                var freshPatch = RoslynScriptPatcher.PatchSource(source, entry.Plan!, entry.Script.FilePath);
                if (freshPatch.HasChanges)
                {
                    await RoslynScriptPatcher.DeployWithBackupAsync(entry.Script.FilePath, freshPatch.PatchedSource);
                    entry.PatchResult = freshPatch;
                    entry.StatusText = "🚀 Deployed (.bak)";
                    entry.StatusColor = "#2ed573";
                    entry.IsApproved = false;
                    entry.CanApprove = false;
                    okCount++;
                    DeployedFileCount++;
                }
            }
            catch (Exception ex)
            {
                entry.StatusText = $"⛔ {ex.Message}";
                entry.StatusColor = "#ef4444";
                failCount++;
            }
        }

        if (!string.IsNullOrEmpty(_mainVm.ServerScriptsPath))
            await _mainVm.IndexServerScriptsAsync(_mainVm.ServerScriptsPath);

        SetStatus($"🚀 Batch deploy complete: {okCount} patched (with .bak backups), {failCount} failed.");
    }

    private void QueueList_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdateSelectedDiffPreview();

    private void UpdateSelectedDiffPreview()
    {
        var lb = this.FindControl<ListBox>("QueueList");
        var hdr = this.FindControl<TextBlock>("SelectedDiffHeader");
        var box = this.FindControl<TextBox>("SelectedDiffBox");
        if (hdr is null || box is null) return;

        if (lb?.SelectedItem is not BatchQueueEntry entry)
        {
            hdr.Text = "Select an analyzed script to inspect its C# diff";
            box.Text = string.Empty;
            return;
        }

        if (entry.PatchResult is null)
        {
            hdr.Text = $"{entry.FileName} — not analyzed yet";
            box.Text = "// Check this script and click 'Analyze Selected' to preview its patch diff.";
            return;
        }

        if (entry.PatchResult.RequiresCompanionScaffold)
        {
            hdr.Text = $"{entry.FileName} — Client-Rendered Item";
            box.Text = entry.PatchResult.CompanionReason ?? "Click 'Review & Opt Out...' to scaffold a companion server Gump class.";
            return;
        }

        hdr.Text = $"{entry.FileName} — {entry.PatchResult.PatchedSiteCount} patched · {entry.PatchResult.InjectedLineCount} injected";
        box.Text = entry.PatchResult.UnifiedDiff;
    }

    private void SetStatus(string msg)
    {
        var lbl = this.FindControl<TextBlock>("QueueStatusLabel");
        if (lbl is not null) lbl.Text = msg;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(DeployedFileCount > 0);
}
