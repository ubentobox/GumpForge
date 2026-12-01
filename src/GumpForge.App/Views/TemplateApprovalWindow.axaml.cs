using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GumpForge.App.Controls;
using GumpForge.App.ViewModels;
using GumpForge.Core.Commands;
using GumpForge.Core.Models;
using GumpForge.Core.Services;
using GumpForge.Parsers;

namespace GumpForge.App.Views;

public enum TemplateApprovalDecision
{
    Cancelled,
    CommitCanvasOnly,
    CommitAndDeployScript,
    CommitAndScaffoldCompanion
}

public partial class TemplateApprovalWindow : Window
{
    private readonly MainWindowViewModel _mainVm;
    public TemplateApplicationPlan Plan { get; private set; }
    public TemplateApprovalDecision Decision { get; private set; } = TemplateApprovalDecision.Cancelled;
    public ScriptPatchResult? LatestPatchResult { get; private set; }
    public CompanionGumpScaffoldResult? LatestCompanionScaffold { get; private set; }
    public string? LinkedScriptPath { get; private set; }
    public string? SavedCompanionFilePath { get; private set; }

    private CanvasViewModel? _beforeVm;
    private CanvasViewModel? _afterVm;
    private int _activePage;
    private double _zoom = 1.0;
    private bool _syncingViewport;
    private string? _linkedOriginalSource;

    public TemplateApprovalWindow() : this(
        new MainWindowViewModel(),
        TemplateEngine.CreatePlan(new GumpDocument(), new GumpStyleTemplate())) { }

    public TemplateApprovalWindow(MainWindowViewModel mainVm, TemplateApplicationPlan plan)
    {
        InitializeComponent();
        _mainVm = mainVm;
        Plan = plan;
        LinkedScriptPath = plan.OriginalSnapshot.SourceScriptPath;

        if (!string.IsNullOrWhiteSpace(LinkedScriptPath) && File.Exists(LinkedScriptPath))
        {
            try { _linkedOriginalSource = File.ReadAllText(LinkedScriptPath); } catch { }
        }

        SetupHeader();
        SetupCanvases();
        BindChecklist();
        RefreshPreviewAndDiff();
    }

    private void SetupHeader()
    {
        var title = this.FindControl<TextBlock>("HeaderTitle");
        if (title is not null)
            title.Text = $"✨ Apply '{Plan.EffectiveTemplate.Name}' → {Plan.OriginalSnapshot.GumpClassName}";

        UpdateSourceBadge();
    }

    private void UpdateSourceBadge()
    {
        var badge = this.FindControl<TextBlock>("SourceBadgeText");
        if (badge is null) return;

        if (Plan.OriginalSnapshot.IsClientSynthesized)
            badge.Text = $"📦 Client-Rendered Item ({Path.GetFileName(LinkedScriptPath ?? Plan.OriginalSnapshot.GumpClassName)})";
        else if (!string.IsNullOrWhiteSpace(LinkedScriptPath))
            badge.Text = $"📄 Linked: {Path.GetFileName(LinkedScriptPath)}";
        else
            badge.Text = "📐 Canvas Only (no .cs linked)";
    }

    private void SetupCanvases()
    {
        var beforeCanvas = this.FindControl<GumpCanvasControl>("BeforeCanvas");
        var afterCanvas = this.FindControl<GumpCanvasControl>("AfterCanvas");

        _beforeVm = new CanvasViewModel(Plan.OriginalSnapshot, new SelectionManager(), new UndoStack())
        {
            IsPreviewReadOnly = true,
            ShowGrid = false,
            ShowRulers = false,
            Zoom = _zoom,
            ActivePage = _activePage
        };

        _afterVm = new CanvasViewModel(Plan.OriginalSnapshot.CloneDocument(), new SelectionManager(), new UndoStack())
        {
            IsPreviewReadOnly = true,
            ShowGrid = false,
            ShowRulers = false,
            Zoom = _zoom,
            ActivePage = _activePage
        };

        // Sync Pan/Zoom between Before and After canvases
        _beforeVm.PropertyChanged += (_, args) =>
        {
            if (_syncingViewport || _afterVm is null) return;
            if (args.PropertyName is nameof(CanvasViewModel.PanX) or nameof(CanvasViewModel.PanY) or nameof(CanvasViewModel.Zoom))
            {
                _syncingViewport = true;
                _afterVm.PanX = _beforeVm.PanX;
                _afterVm.PanY = _beforeVm.PanY;
                _afterVm.Zoom = _beforeVm.Zoom;
                _zoom = _beforeVm.Zoom;
                UpdateZoomLabel();
                _syncingViewport = false;
            }
        };

        _afterVm.PropertyChanged += (_, args) =>
        {
            if (_syncingViewport || _beforeVm is null) return;
            if (args.PropertyName is nameof(CanvasViewModel.PanX) or nameof(CanvasViewModel.PanY) or nameof(CanvasViewModel.Zoom))
            {
                _syncingViewport = true;
                _beforeVm.PanX = _afterVm.PanX;
                _beforeVm.PanY = _afterVm.PanY;
                _beforeVm.Zoom = _afterVm.Zoom;
                _zoom = _afterVm.Zoom;
                UpdateZoomLabel();
                _syncingViewport = false;
            }
        };

        // Direct Click-to-Opt-Out on After canvas!
        _afterVm.ElementClickedInPreview += clickedElement =>
        {
            bool syncLoop = this.FindControl<CheckBox>("SyncLoopClickCheck")?.IsChecked ?? true;
            if (Plan.ToggleElementOptOut(clickedElement.Id, toggleLoopTogether: syncLoop))
            {
                RefreshPreviewAndDiff();
            }
        };

        if (beforeCanvas is not null) beforeCanvas.DataContext = _beforeVm;
        if (afterCanvas is not null) afterCanvas.DataContext = _afterVm;

        UpdatePageLabel();
        UpdateZoomLabel();
    }

    private void BindChecklist()
    {
        foreach (var cat in Plan.Categories)
        {
            cat.SelectionChanged += RefreshPreviewAndDiff;
        }

        var ic = this.FindControl<ItemsControl>("CategoriesItemsControl");
        if (ic is not null)
            ic.ItemsSource = Plan.Categories;
    }

    private void RefreshPreviewAndDiff()
    {
        var preview = TemplateEngine.BuildPreview(Plan);
        _mainVm.ResolveElementDimensions(preview.PreviewDocument);

        if (_afterVm is not null)
        {
            _afterVm.Document = preview.PreviewDocument;
            _afterVm.HighlightModifiedIds = preview.ModifiedElementIds;
            _afterVm.HighlightAddedIds = preview.AddedElementIds;
            _afterVm.HighlightOptedOutIds = preview.OptedOutElementIds;
            _afterVm.ActivePage = _activePage;
        }
        if (_beforeVm is not null)
        {
            _beforeVm.ActivePage = _activePage;
        }

        this.FindControl<GumpCanvasControl>("BeforeCanvas")?.InvalidateVisual();
        this.FindControl<GumpCanvasControl>("AfterCanvas")?.InvalidateVisual();

        // Update Commit Summary
        var summary = this.FindControl<TextBlock>("CommitSummaryLabel");
        if (summary is not null)
        {
            summary.Text = $"Applying {Plan.EnabledChangeCount} of {Plan.TotalChangeCount} proposed change(s)";
        }

        // Update C# Patch Diff OR Companion Scaffold
        var warnings = new List<string>(preview.Warnings);
        UpdateCSharpDiffTab(preview.PreviewDocument, warnings);

        // Update Warnings Panel
        var warnBorder = this.FindControl<Border>("WarningsBorder");
        var warnHeader = this.FindControl<TextBlock>("WarningsHeader");
        var warnList = this.FindControl<ItemsControl>("WarningsList");
        if (warnBorder is not null && warnList is not null)
        {
            warnBorder.IsVisible = warnings.Count > 0;
            if (warnHeader is not null) warnHeader.Text = $"⚠ Warnings ({warnings.Count})";
            warnList.ItemsSource = warnings;
        }
    }

    private void UpdateCSharpDiffTab(GumpDocument previewDoc, List<string> combinedWarnings)
    {
        var diffTitle = this.FindControl<TextBlock>("DiffStatusTitle");
        var diffSub = this.FindControl<TextBlock>("DiffStatusSubtitle");
        var diffBox = this.FindControl<TextBox>("DiffTextBox");
        var hookPanel = this.FindControl<Border>("CompanionHookPanel");
        var hookBox = this.FindControl<TextBox>("HookSnippetBox");
        var copyHookBtn = this.FindControl<Button>("CopyHookSnippetBtn");
        var deployBtn = this.FindControl<Button>("DeployScriptBtn");
        var scaffoldBtn = this.FindControl<Button>("ScaffoldCompanionBtn");

        LatestPatchResult = null;
        LatestCompanionScaffold = null;

        // Case 1: Client-rendered item (Spellbook, Container, BaseBook) → offer Companion Gump Scaffold
        if (Plan.OriginalSnapshot.IsClientSynthesized)
        {
            LatestCompanionScaffold = CompanionGumpScaffolder.Generate(previewDoc, Plan);
            if (diffTitle is not null)
                diffTitle.Text = $"📦 Client-Rendered Item — Companion Server Gump ({LatestCompanionScaffold.SuggestedFileName})";
            if (diffSub is not null)
                diffSub.Text = "Stock UO items like Spellbook.cs are rendered natively by the UO client and have no Add* layout code to patch. " +
                               "GumpForge generated a drop-in server Gump class below plus an optional OnDoubleClick() hook snippet.";
            if (diffBox is not null) diffBox.Text = LatestCompanionScaffold.GumpSourceCode;
            if (hookPanel is not null) hookPanel.IsVisible = true;
            if (hookBox is not null) hookBox.Text = LatestCompanionScaffold.OnDoubleClickHookSnippet;
            if (copyHookBtn is not null) copyHookBtn.IsVisible = true;
            if (deployBtn is not null) deployBtn.IsVisible = false;
            if (scaffoldBtn is not null) scaffoldBtn.IsVisible = true;
            return;
        }

        // Case 2: Linked server Gump .cs file → run RoslynScriptPatcher
        if (!string.IsNullOrWhiteSpace(LinkedScriptPath) && !string.IsNullOrEmpty(_linkedOriginalSource))
        {
            LatestPatchResult = RoslynScriptPatcher.PatchSource(_linkedOriginalSource, Plan, LinkedScriptPath);

            if (LatestPatchResult.RequiresCompanionScaffold)
            {
                LatestCompanionScaffold = CompanionGumpScaffolder.Generate(previewDoc, Plan);
                if (diffTitle is not null) diffTitle.Text = $"📦 Companion Gump Recommended ({LatestCompanionScaffold.SuggestedFileName})";
                if (diffSub is not null) diffSub.Text = LatestPatchResult.CompanionReason ?? string.Empty;
                if (diffBox is not null) diffBox.Text = LatestCompanionScaffold.GumpSourceCode;
                if (hookPanel is not null) hookPanel.IsVisible = true;
                if (hookBox is not null) hookBox.Text = LatestCompanionScaffold.OnDoubleClickHookSnippet;
                if (copyHookBtn is not null) copyHookBtn.IsVisible = true;
                if (deployBtn is not null) deployBtn.IsVisible = false;
                if (scaffoldBtn is not null) scaffoldBtn.IsVisible = true;
                return;
            }

            foreach (var w in LatestPatchResult.Warnings)
            {
                if (!combinedWarnings.Contains(w))
                    combinedWarnings.Add(w);
            }

            if (diffTitle is not null)
                diffTitle.Text = $"📄 {Path.GetFileName(LinkedScriptPath)} — {LatestPatchResult.PatchedSiteCount} patched · {LatestPatchResult.InjectedLineCount} injected · {LatestPatchResult.SkippedSiteCount} skipped";
            if (diffSub is not null)
                diffSub.Text = LatestPatchResult.Notes.Count > 0
                    ? string.Join(" | ", LatestPatchResult.Notes.Take(4))
                    : "Ready for safe in-place deployment (a .bak backup will be created before writing).";
            if (diffBox is not null) diffBox.Text = LatestPatchResult.UnifiedDiff;
            if (hookPanel is not null) hookPanel.IsVisible = false;
            if (copyHookBtn is not null) copyHookBtn.IsVisible = false;
            if (scaffoldBtn is not null) scaffoldBtn.IsVisible = false;
            if (deployBtn is not null)
            {
                deployBtn.IsVisible = true;
                deployBtn.IsEnabled = LatestPatchResult.HasChanges;
            }
            return;
        }

        // Case 3: Unlinked canvas document
        if (diffTitle is not null) diffTitle.Text = "No server .cs script linked";
        if (diffSub is not null) diffSub.Text = "Link a server .cs file to preview Roslyn in-place patches, or commit to canvas and copy code from the Code Panel.";
        if (diffBox is not null) diffBox.Text = "// Link a .cs script file above to preview the exact C# patch diff.";
        if (hookPanel is not null) hookPanel.IsVisible = false;
        if (copyHookBtn is not null) copyHookBtn.IsVisible = false;
        if (deployBtn is not null) deployBtn.IsVisible = false;
        if (scaffoldBtn is not null) scaffoldBtn.IsVisible = false;
    }

    // ── Toolbar / Checklist / Action Handlers ──────────────────

    private void EnableAll_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var ch in Plan.Changes) ch.IsEnabled = true;
        RefreshPreviewAndDiff();
    }

    private void OptOutAll_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var ch in Plan.Changes) ch.IsEnabled = false;
        RefreshPreviewAndDiff();
    }

    private void ResetDefaults_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var ch in Plan.Changes) ch.IsEnabled = !ch.HasDynamicWarning;
        RefreshPreviewAndDiff();
    }

    private void PrevPage_Click(object? sender, RoutedEventArgs e)
    {
        var pages = Plan.OriginalSnapshot.Pages.OrderBy(p => p.PageNumber).Select(p => p.PageNumber).ToList();
        int idx = pages.IndexOf(_activePage);
        if (idx > 0)
        {
            _activePage = pages[idx - 1];
            UpdatePageLabel();
            RefreshPreviewAndDiff();
        }
    }

    private void NextPage_Click(object? sender, RoutedEventArgs e)
    {
        var pages = Plan.OriginalSnapshot.Pages.OrderBy(p => p.PageNumber).Select(p => p.PageNumber).ToList();
        int idx = pages.IndexOf(_activePage);
        if (idx >= 0 && idx < pages.Count - 1)
        {
            _activePage = pages[idx + 1];
            UpdatePageLabel();
            RefreshPreviewAndDiff();
        }
    }

    private void UpdatePageLabel()
    {
        var lbl = this.FindControl<TextBlock>("PageLabel");
        if (lbl is not null)
        {
            int maxPage = Plan.OriginalSnapshot.Pages.Max(p => p.PageNumber);
            lbl.Text = maxPage > 0 ? $"Page {_activePage} / {maxPage}" : "Page 0";
        }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => SetZoom(Math.Min(3.0, _zoom + 0.25));
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => SetZoom(Math.Max(0.25, _zoom - 0.25));
    private void ZoomFit_Click(object? sender, RoutedEventArgs e) => SetZoom(1.0);

    private void SetZoom(double zoom)
    {
        _zoom = zoom;
        if (_beforeVm is not null) _beforeVm.Zoom = zoom;
        if (_afterVm is not null) _afterVm.Zoom = zoom;
        UpdateZoomLabel();
    }

    private void UpdateZoomLabel()
    {
        var lbl = this.FindControl<TextBlock>("ZoomLabel");
        if (lbl is not null) lbl.Text = $"{_zoom:P0}";
    }

    private async void LinkScript_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Link Target Server Gump Script (.cs)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("C# Script") { Patterns = ["*.cs"] }]
        });
        if (files.Count == 0) return;

        LinkedScriptPath = files[0].Path.LocalPath;
        _linkedOriginalSource = await File.ReadAllTextAsync(LinkedScriptPath);
        Plan.OriginalSnapshot.SourceScriptPath = LinkedScriptPath;

        // Parse & attach Roslyn spans to plan items so the patcher can locate exact invocations
        var parser = new ServUoParser { SourceFilePath = LinkedScriptPath };
        if (_mainVm.SelectedPlayerContext is not null)
        {
            foreach (var v in _mainVm.SelectedPlayerContext.Variables)
                parser.EvaluationContext[v.Name] = v.Value;
        }
        var parsed = parser.Parse(_linkedOriginalSource);
        if (parsed.Document is not null)
        {
            Plan.OriginalSnapshot.IsClientSynthesized = parsed.Document.IsClientSynthesized;
            var parsedElements = parsed.Document.GetAllElements().Where(el => el.SourceInfo is not null).ToList();
            foreach (var el in Plan.OriginalSnapshot.GetAllElements())
            {
                if (el.SourceInfo is not null) continue;
                var m = parsedElements.FirstOrDefault(p => p.ElementType == el.ElementType && p.Page == el.Page && p.X == el.X && p.Y == el.Y);
                if (m?.SourceInfo is not null)
                    el.SourceInfo = m.SourceInfo.Clone();
            }
            // Re-build plan with provenance attached
            Plan = TemplateEngine.CreatePlan(Plan.OriginalSnapshot, Plan.SourceTemplate, _mainVm.TemplateLibrary.BuildLookup(), _mainVm.GetAssetDimensionsDelegate());
            BindChecklist();
        }

        UpdateSourceBadge();
        RefreshPreviewAndDiff();
    }

    private async void CopyHookSnippet_Click(object? sender, RoutedEventArgs e)
    {
        if (LatestCompanionScaffold is null) return;
        if (Clipboard is not null)
            await Clipboard.SetTextAsync(LatestCompanionScaffold.OnDoubleClickHookSnippet);

        var summary = this.FindControl<TextBlock>("CommitSummaryLabel");
        if (summary is not null) summary.Text = "📋 Copied OnDoubleClick() hook snippet to clipboard!";
    }

    private void CommitCanvas_Click(object? sender, RoutedEventArgs e)
    {
        Decision = TemplateApprovalDecision.CommitCanvasOnly;
        Close(true);
    }

    private async void CommitAndDeploy_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LinkedScriptPath) || LatestPatchResult is null || !LatestPatchResult.HasChanges)
            return;

        try
        {
            var backupPath = await RoslynScriptPatcher.DeployWithBackupAsync(LinkedScriptPath, LatestPatchResult.PatchedSource);
            _mainVm.StatusMessage = $"🚀 Patched {Path.GetFileName(LinkedScriptPath)} (backup: {Path.GetFileName(backupPath)})";
            Decision = TemplateApprovalDecision.CommitAndDeployScript;
            Close(true);
        }
        catch (Exception ex)
        {
            var summary = this.FindControl<TextBlock>("CommitSummaryLabel");
            if (summary is not null) summary.Text = $"⛔ Deploy failed: {ex.Message}";
        }
    }

    private async void CommitAndScaffold_Click(object? sender, RoutedEventArgs e)
    {
        if (LatestCompanionScaffold is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Companion Server Gump Script",
            DefaultExtension = "cs",
            SuggestedFileName = LatestCompanionScaffold.SuggestedFileName,
            FileTypeChoices = [new FilePickerFileType("C# Script") { Patterns = ["*.cs"] }]
        });
        if (file is null) return;

        SavedCompanionFilePath = file.Path.LocalPath;
        await File.WriteAllTextAsync(SavedCompanionFilePath, LatestCompanionScaffold.GumpSourceCode);
        _mainVm.StatusMessage = $"✨ Saved companion gump: {Path.GetFileName(SavedCompanionFilePath)}";
        Decision = TemplateApprovalDecision.CommitAndScaffoldCompanion;
        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        Decision = TemplateApprovalDecision.Cancelled;
        Close(false);
    }
}
