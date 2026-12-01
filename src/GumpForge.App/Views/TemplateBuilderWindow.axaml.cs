using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GumpForge.App.Controls;
using GumpForge.App.ViewModels;
using GumpForge.Core.Commands;
using GumpForge.Core.Models;
using GumpForge.Core.Serialization;
using GumpForge.Core.Services;

namespace GumpForge.App.Views;

public partial class TemplateBuilderWindow : Window
{
    private readonly MainWindowViewModel _mainVm;
    private List<GumpStyleTemplate> _filteredTemplates = [];
    private GumpStyleTemplate? _editingTemplate;
    private TemplateAddedComponent? _selectedComponent;
    private bool _loadingUi;
    private CanvasViewModel? _previewCanvasVm;

    /// <summary>Set when the user clicks "Apply to Current Canvas..." directly from the builder.</summary>
    public GumpStyleTemplate? RequestedApplyTemplate { get; private set; }

    public TemplateBuilderWindow() : this(new MainWindowViewModel()) { }

    public TemplateBuilderWindow(MainWindowViewModel mainVm, GumpStyleTemplate? initialSelection = null)
    {
        InitializeComponent();
        _mainVm = mainVm;

        InitializeDropdownChoices();
        RefreshFolderLabel();
        RefreshTemplatesList(initialSelection?.Id);
    }

    private void InitializeDropdownChoices()
    {
        SetItems("AlphaPolicyCombo", ["(Inherit / Keep)", "Keep", "EnsurePresent", "Remove"]);
        SetItems("HtmlBgCombo", ["(Unchanged)", "True", "False"]);
        SetItems("ClosableCombo", ["(Unchanged)", "True", "False"]);
        SetItems("DraggableCombo", ["(Unchanged)", "True", "False"]);
        SetItems("DisposableCombo", ["(Unchanged)", "True", "False"]);
        SetItems("ResizableCombo", ["(Unchanged)", "True", "False"]);
        SetItems("SwapAlignCombo", ["PreserveCenter", "PreserveTopLeft"]);

        SetItems("RemapKindCombo", ["Any", "Background", "Image", "ImageTiled", "Button", "Check", "Radio"]);
        SetItems("CompKindCombo", Enum.GetNames<TemplateAddedElementKind>());
        SetItems("CompAnchorCombo", Enum.GetNames<TemplateAnchor>());
        SetItems("CompPageScopeCombo", Enum.GetNames<TemplateTargetPageScope>());
        SetItems("CompBtnTypeCombo", Enum.GetNames<GumpButtonType>());
    }

    private void SetItems(string controlName, IEnumerable<string> items)
    {
        var cb = this.FindControl<ComboBox>(controlName);
        if (cb is null) return;
        cb.ItemsSource = items.ToList();
        cb.SelectedIndex = 0;
    }

    private void RefreshFolderLabel()
    {
        var lbl = this.FindControl<TextBlock>("TemplatesFolderLabel");
        if (lbl is not null)
        {
            lbl.Text = _mainVm.TemplateLibrary.ActiveDirectory;
            ToolTip.SetTip(lbl, _mainVm.TemplateLibrary.ActiveDirectory);
        }
    }

    private void RefreshTemplatesList(string? selectId = null)
    {
        var query = this.FindControl<TextBox>("TemplateSearchBox")?.Text?.Trim() ?? string.Empty;
        var all = _mainVm.TemplateLibrary.Templates;

        _filteredTemplates = string.IsNullOrEmpty(query)
            ? all.ToList()
            : all.Where(t =>
                t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Category.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        var lb = this.FindControl<ListBox>("TemplatesList");
        if (lb is null) return;

        _loadingUi = true;
        lb.ItemsSource = _filteredTemplates;

        int targetIdx = -1;
        if (!string.IsNullOrEmpty(selectId))
            targetIdx = _filteredTemplates.FindIndex(t => string.Equals(t.Id, selectId, StringComparison.OrdinalIgnoreCase));
        if (targetIdx < 0 && _filteredTemplates.Count > 0)
            targetIdx = 0;

        lb.SelectedIndex = targetIdx;
        _loadingUi = false;

        if (targetIdx >= 0)
            LoadTemplateIntoEditor(_filteredTemplates[targetIdx]);
        else
            _editingTemplate = null;
    }

    private void TemplateSearch_TextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshTemplatesList(_editingTemplate?.Id);

    private void TemplatesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        var lb = this.FindControl<ListBox>("TemplatesList");
        if (lb?.SelectedItem is GumpStyleTemplate selected)
        {
            LoadTemplateIntoEditor(selected);
        }
    }

    private void LoadTemplateIntoEditor(GumpStyleTemplate template)
    {
        _loadingUi = true;
        _editingTemplate = template.Clone();
        _selectedComponent = null;

        SetText("NameBox", _editingTemplate.Name);
        SetText("CategoryBox", _editingTemplate.Category);
        SetText("TemplateIdBox", _editingTemplate.Id);
        SetText("DescriptionBox", _editingTemplate.Description);

        // Parent template selector
        var parentCombo = this.FindControl<ComboBox>("ParentTemplateCombo");
        if (parentCombo is not null)
        {
            var choices = new List<string> { "(None)" };
            choices.AddRange(_mainVm.TemplateLibrary.Templates
                .Where(t => !string.Equals(t.Id, _editingTemplate.Id, StringComparison.OrdinalIgnoreCase))
                .Select(t => $"{t.Name} [{t.Id}]"));
            parentCombo.ItemsSource = choices;

            int parentIdx = 0;
            if (!string.IsNullOrWhiteSpace(_editingTemplate.ParentTemplateId))
            {
                int found = choices.FindIndex(c => c.EndsWith($"[{_editingTemplate.ParentTemplateId}]", StringComparison.OrdinalIgnoreCase));
                if (found > 0) parentIdx = found;
            }
            parentCombo.SelectedIndex = parentIdx;
        }

        // Style slots
        var s = _editingTemplate.Slots;
        SetIntOpt("PrimaryBgBox", s.PrimaryBackgroundId);
        SetIntOpt("SecondaryBgBox", s.SecondaryBackgroundId);
        SetIntOpt("InnerPanelBox", s.InnerPanelTiledId);
        SetIntOpt("BorderTiledBox", s.BorderTiledId);
        SetIntOpt("DividerImageBox", s.DividerImageId);

        SelectComboString("AlphaPolicyCombo", s.AlphaRegionPolicy?.ToString() ?? "(Inherit / Keep)");

        SetIntOpt("PrimaryBtnN", s.PrimaryActionButton?.NormalId);
        SetIntOpt("PrimaryBtnP", s.PrimaryActionButton?.PressedId);
        SetIntOpt("CloseBtnN", s.CloseButton?.NormalId);
        SetIntOpt("CloseBtnP", s.CloseButton?.PressedId);
        SetIntOpt("PrevBtnN", s.PrevPageButton?.NormalId);
        SetIntOpt("PrevBtnP", s.PrevPageButton?.PressedId);
        SetIntOpt("NextBtnN", s.NextPageButton?.NormalId);
        SetIntOpt("NextBtnP", s.NextPageButton?.PressedId);
        SetIntOpt("TabBtnN", s.TabButton?.NormalId);
        SetIntOpt("TabBtnP", s.TabButton?.PressedId);
        SetIntOpt("SmallBtnN", s.SmallActionButton?.NormalId);
        SetIntOpt("SmallBtnP", s.SmallActionButton?.PressedId);

        SetIntOpt("CheckOffBox", s.Checkbox?.InactiveId);
        SetIntOpt("CheckOnBox", s.Checkbox?.ActiveId);
        SetIntOpt("RadioOffBox", s.RadioButton?.InactiveId);
        SetIntOpt("RadioOnBox", s.RadioButton?.ActiveId);

        SetIntOpt("TitleHueBox", s.TitleLabelHue);
        SetIntOpt("BodyHueBox", s.BodyLabelHue);
        SetIntOpt("AccentHueBox", s.AccentLabelHue);
        SetIntOpt("TextEntryHueBox", s.TextEntryHue);
        SetText("HtmlColorBox", s.HtmlTextColorHex ?? string.Empty);

        SelectBoolCombo("HtmlBgCombo", s.HtmlHasBackground);
        SelectBoolCombo("ClosableCombo", s.IsClosable);
        SelectBoolCombo("DraggableCombo", s.IsDraggable);
        SelectBoolCombo("DisposableCombo", s.IsDisposable);
        SelectBoolCombo("ResizableCombo", s.IsResizable);

        // Layout options
        SelectComboString("SwapAlignCombo", _editingTemplate.Layout.EffectiveSwapAlignment.ToString());
        SetText("ExpLeftBox", _editingTemplate.Layout.ExpandLeft.ToString(CultureInfo.InvariantCulture));
        SetText("ExpTopBox", _editingTemplate.Layout.ExpandTop.ToString(CultureInfo.InvariantCulture));
        SetText("ExpRightBox", _editingTemplate.Layout.ExpandRight.ToString(CultureInfo.InvariantCulture));
        SetText("ExpBottomBox", _editingTemplate.Layout.ExpandBottom.ToString(CultureInfo.InvariantCulture));
        SetCheck("ShiftContentCheck", _editingTemplate.Layout.EffectiveShiftExistingContent);
        SetCheck("EmitMarkersCheck", _editingTemplate.Layout.EffectiveEmitCSharpMarkerComments);

        RefreshRemapsList();
        RefreshComponentsList();

        _loadingUi = false;
        UpdateLivePreview();
    }

    private void SyncEditorToModel()
    {
        if (_editingTemplate is null || _loadingUi) return;

        _editingTemplate.Name = GetText("NameBox");
        _editingTemplate.Category = GetText("CategoryBox");
        _editingTemplate.Description = GetText("DescriptionBox");

        var parentSel = this.FindControl<ComboBox>("ParentTemplateCombo")?.SelectedItem?.ToString();
        if (!string.IsNullOrEmpty(parentSel) && parentSel != "(None)" && parentSel.Contains('[') && parentSel.EndsWith(']'))
        {
            int start = parentSel.LastIndexOf('[') + 1;
            _editingTemplate.ParentTemplateId = parentSel[start..^1];
        }
        else
        {
            _editingTemplate.ParentTemplateId = null;
        }

        var s = _editingTemplate.Slots;
        s.PrimaryBackgroundId = ParseOptionalInt("PrimaryBgBox");
        s.SecondaryBackgroundId = ParseOptionalInt("SecondaryBgBox");
        s.InnerPanelTiledId = ParseOptionalInt("InnerPanelBox");
        s.BorderTiledId = ParseOptionalInt("BorderTiledBox");
        s.DividerImageId = ParseOptionalInt("DividerImageBox");

        var alphaSel = this.FindControl<ComboBox>("AlphaPolicyCombo")?.SelectedItem?.ToString();
        s.AlphaRegionPolicy = Enum.TryParse<TemplateAlphaPolicy>(alphaSel, out var ap) ? ap : null;

        s.PrimaryActionButton = ParseButtonPair("PrimaryBtnN", "PrimaryBtnP");
        s.CloseButton = ParseButtonPair("CloseBtnN", "CloseBtnP");
        s.PrevPageButton = ParseButtonPair("PrevBtnN", "PrevBtnP");
        s.NextPageButton = ParseButtonPair("NextBtnN", "NextBtnP");
        s.TabButton = ParseButtonPair("TabBtnN", "TabBtnP");
        s.SmallActionButton = ParseButtonPair("SmallBtnN", "SmallBtnP");

        s.Checkbox = ParseTogglePair("CheckOffBox", "CheckOnBox");
        s.RadioButton = ParseTogglePair("RadioOffBox", "RadioOnBox");

        s.TitleLabelHue = ParseOptionalInt("TitleHueBox");
        s.BodyLabelHue = ParseOptionalInt("BodyHueBox");
        s.AccentLabelHue = ParseOptionalInt("AccentHueBox");
        s.TextEntryHue = ParseOptionalInt("TextEntryHueBox");

        var htmlHex = GetText("HtmlColorBox").Trim();
        s.HtmlTextColorHex = string.IsNullOrEmpty(htmlHex) ? null : htmlHex;

        s.HtmlHasBackground = ParseBoolCombo("HtmlBgCombo");
        s.IsClosable = ParseBoolCombo("ClosableCombo");
        s.IsDraggable = ParseBoolCombo("DraggableCombo");
        s.IsDisposable = ParseBoolCombo("DisposableCombo");
        s.IsResizable = ParseBoolCombo("ResizableCombo");

        var alignSel = this.FindControl<ComboBox>("SwapAlignCombo")?.SelectedItem?.ToString();
        _editingTemplate.Layout.SwapAlignment = Enum.TryParse<TemplateSwapAlignment>(alignSel, out var al) ? al : TemplateSwapAlignment.PreserveCenter;
        _editingTemplate.Layout.ExpandLeft = ParseOptionalInt("ExpLeftBox") ?? 0;
        _editingTemplate.Layout.ExpandTop = ParseOptionalInt("ExpTopBox") ?? 0;
        _editingTemplate.Layout.ExpandRight = ParseOptionalInt("ExpRightBox") ?? 0;
        _editingTemplate.Layout.ExpandBottom = ParseOptionalInt("ExpBottomBox") ?? 0;
        _editingTemplate.Layout.ShiftExistingContentForExpansion = this.FindControl<CheckBox>("ShiftContentCheck")?.IsChecked ?? true;
        _editingTemplate.Layout.EmitCSharpMarkerComments = this.FindControl<CheckBox>("EmitMarkersCheck")?.IsChecked ?? true;

        UpdateLivePreview();
    }

    private void UpdateLivePreview()
    {
        if (_editingTemplate is null) return;
        var lookup = new Dictionary<string, GumpStyleTemplate>(_mainVm.TemplateLibrary.BuildLookup(), StringComparer.OrdinalIgnoreCase)
        {
            [_editingTemplate.Id] = _editingTemplate
        };

        var sampleDoc = TemplateExtractor.CreateSampleDocument(_editingTemplate, lookup, _mainVm.GetAssetDimensionsDelegate());
        _mainVm.ResolveElementDimensions(sampleDoc);

        var canvas = this.FindControl<GumpCanvasControl>("LivePreviewCanvas");
        if (canvas is not null)
        {
            if (_previewCanvasVm is null)
            {
                _previewCanvasVm = new CanvasViewModel(sampleDoc, new SelectionManager(), new UndoStack())
                {
                    IsPreviewReadOnly = true,
                    ShowGrid = false,
                    ShowRulers = false,
                    Zoom = 0.85
                };
                canvas.DataContext = _previewCanvasVm;
            }
            else
            {
                _previewCanvasVm.Document = sampleDoc;
            }
            canvas.InvalidateVisual();
        }

        var meta = this.FindControl<TextBlock>("PreviewMetaLabel");
        if (meta is not null)
        {
            var eff = _editingTemplate.ResolveEffective(lookup);
            string inheritInfo = string.IsNullOrEmpty(_editingTemplate.ParentTemplateId)
                ? "Standalone template"
                : $"Inherits from '{_editingTemplate.ParentTemplateId}'";
            meta.Text = $"{inheritInfo} · {eff.IdRemaps.Count} remap(s) · {eff.AddedComponents.Count} added part(s)";
        }
    }

    // ── Event Handlers ─────────────────────────────────────────

    private void FieldChanged(object? sender, TextChangedEventArgs e) => SyncEditorToModel();
    private void ComboFieldChanged(object? sender, SelectionChangedEventArgs e) => SyncEditorToModel();
    private void ParentCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) => SyncEditorToModel();
    private void CheckFieldChanged(object? sender, RoutedEventArgs e) => SyncEditorToModel();

    private async void PickSingleAsset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string targetBoxName) return;
        var initialId = ParseOptionalInt(targetBoxName);
        var picker = new AssetPickerWindow(_mainVm.AssetBrowser.AllThumbnails, null, initialId);
        var ok = await picker.ShowDialog<bool>(this);
        if (ok && picker.SelectedGumpId.HasValue)
        {
            SetText(targetBoxName, picker.SelectedGumpId.Value.ToString(CultureInfo.InvariantCulture));
            SyncEditorToModel();
        }
    }

    private async void PickPairAsset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tagStr) return;
        var parts = tagStr.Split('|');
        if (parts.Length != 2) return;

        var initialId = ParseOptionalInt(parts[0]);
        var picker = new AssetPickerWindow(_mainVm.AssetBrowser.AllThumbnails, null, initialId);
        var ok = await picker.ShowDialog<bool>(this);
        if (ok && picker.SelectedGumpId.HasValue)
        {
            int id = picker.SelectedGumpId.Value;
            SetText(parts[0], id.ToString(CultureInfo.InvariantCulture));
            SetText(parts[1], (id + 1).ToString(CultureInfo.InvariantCulture));
            SyncEditorToModel();
        }
    }

    private async void PickComponentArt_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedComponent is null) return;
        var initialId = ParseOptionalInt("CompArtIdBox");
        var picker = new AssetPickerWindow(_mainVm.AssetBrowser.AllThumbnails, null, initialId);
        var ok = await picker.ShowDialog<bool>(this);
        if (ok && picker.SelectedGumpId.HasValue)
        {
            int id = picker.SelectedGumpId.Value;
            SetText("CompArtIdBox", id.ToString(CultureInfo.InvariantCulture));
            if (_selectedComponent.Kind == TemplateAddedElementKind.Button)
                SetText("CompPressedIdBox", (id + 1).ToString(CultureInfo.InvariantCulture));
            SyncComponentToModel();
        }
    }

    // ── Remap Rules Tab ────────────────────────────────────────

    private void RefreshRemapsList()
    {
        var lb = this.FindControl<ListBox>("RemapsList");
        if (lb is null || _editingTemplate is null) return;
        lb.ItemsSource = _editingTemplate.IdRemaps.Select(r =>
        {
            string src = r.SourceSecondaryId.HasValue ? $"{r.SourceId}/{r.SourceSecondaryId}" : $"{r.SourceId}";
            string dst = r.TargetSecondaryId.HasValue ? $"{r.TargetId}/{r.TargetSecondaryId}" : $"{r.TargetId}";
            return $"[{r.ElementKind}] {src} → {dst}   {r.Name}";
        }).ToList();
    }

    private void AddRemapRule_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        if (!AssetPickerWindow.TryParseId(GetText("RemapSrcBox"), out int srcId) ||
            !AssetPickerWindow.TryParseId(GetText("RemapDstBox"), out int dstId))
        {
            SetStatus("⚠ Enter valid Source ID and Target ID (decimal or 0x hex).");
            return;
        }

        AssetPickerWindow.TryParseId(GetText("RemapSrc2Box"), out int src2);
        AssetPickerWindow.TryParseId(GetText("RemapDst2Box"), out int dst2);

        _editingTemplate.IdRemaps.Add(new GumpIdRemapRule
        {
            ElementKind = this.FindControl<ComboBox>("RemapKindCombo")?.SelectedItem?.ToString() ?? "Any",
            SourceId = srcId,
            SourceSecondaryId = string.IsNullOrWhiteSpace(GetText("RemapSrc2Box")) ? null : src2,
            TargetId = dstId,
            TargetSecondaryId = string.IsNullOrWhiteSpace(GetText("RemapDst2Box")) ? null : dst2,
            Name = GetText("RemapNameBox")
        });

        SetText("RemapSrcBox", "");
        SetText("RemapSrc2Box", "");
        SetText("RemapDstBox", "");
        SetText("RemapDst2Box", "");
        SetText("RemapNameBox", "");
        RefreshRemapsList();
        UpdateLivePreview();
    }

    private void RemoveRemapRule_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        var lb = this.FindControl<ListBox>("RemapsList");
        if (lb is null || lb.SelectedIndex < 0 || lb.SelectedIndex >= _editingTemplate.IdRemaps.Count) return;

        _editingTemplate.IdRemaps.RemoveAt(lb.SelectedIndex);
        RefreshRemapsList();
        UpdateLivePreview();
    }

    // ── Added Components Tab ───────────────────────────────────

    private void RefreshComponentsList(int selectIndex = -1)
    {
        var lb = this.FindControl<ListBox>("ComponentsList");
        var editor = this.FindControl<StackPanel>("ComponentEditorPanel");
        if (lb is null || _editingTemplate is null) return;

        lb.ItemsSource = _editingTemplate.AddedComponents
            .Select(c => $"{c.Name} ({c.Kind} @ {c.Anchor})")
            .ToList();

        if (selectIndex >= 0 && selectIndex < _editingTemplate.AddedComponents.Count)
            lb.SelectedIndex = selectIndex;
        else if (_editingTemplate.AddedComponents.Count > 0 && lb.SelectedIndex < 0)
            lb.SelectedIndex = 0;

        if (editor is not null)
            editor.IsEnabled = lb.SelectedIndex >= 0 && lb.SelectedIndex < _editingTemplate.AddedComponents.Count;
    }

    private void ComponentsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_editingTemplate is null) return;
        var lb = this.FindControl<ListBox>("ComponentsList");
        var editor = this.FindControl<StackPanel>("ComponentEditorPanel");
        if (lb is null || lb.SelectedIndex < 0 || lb.SelectedIndex >= _editingTemplate.AddedComponents.Count)
        {
            _selectedComponent = null;
            if (editor is not null) editor.IsEnabled = false;
            return;
        }

        _loadingUi = true;
        _selectedComponent = _editingTemplate.AddedComponents[lb.SelectedIndex];
        if (editor is not null) editor.IsEnabled = true;

        SetText("CompNameBox", _selectedComponent.Name);
        SetText("CompCatBox", _selectedComponent.Category);
        SelectComboString("CompKindCombo", _selectedComponent.Kind.ToString());
        SelectComboString("CompAnchorCombo", _selectedComponent.Anchor.ToString());
        SelectComboString("CompPageScopeCombo", _selectedComponent.PageScope.ToString());
        SetText("CompSpecPageBox", _selectedComponent.SpecificPageNumber.ToString(CultureInfo.InvariantCulture));
        SetText("CompOffXBox", _selectedComponent.OffsetX.ToString(CultureInfo.InvariantCulture));
        SetText("CompOffYBox", _selectedComponent.OffsetY.ToString(CultureInfo.InvariantCulture));
        SetText("CompWBox", _selectedComponent.Width.ToString(CultureInfo.InvariantCulture));
        SetText("CompHBox", _selectedComponent.Height.ToString(CultureInfo.InvariantCulture));
        SetText("CompArtIdBox", (_selectedComponent.Kind == TemplateAddedElementKind.Button ? _selectedComponent.NormalId : _selectedComponent.GumpId).ToString(CultureInfo.InvariantCulture));
        SetText("CompPressedIdBox", _selectedComponent.PressedId.ToString(CultureInfo.InvariantCulture));
        SetText("CompBtnIdBox", _selectedComponent.PreferredButtonId.ToString(CultureInfo.InvariantCulture));
        SelectComboString("CompBtnTypeCombo", _selectedComponent.ButtonType.ToString());
        SetText("CompHueBox", _selectedComponent.Hue.ToString(CultureInfo.InvariantCulture));
        SetText("CompParamBox", _selectedComponent.Param.ToString(CultureInfo.InvariantCulture));
        SetText("CompTextBox", _selectedComponent.Text);
        SetCheck("CompBehindCheck", _selectedComponent.InsertBehindExisting);
        SetText("CompSnippetBox", _selectedComponent.OnResponseSnippet);

        _loadingUi = false;
    }

    private void CompFieldChanged(object? sender, TextChangedEventArgs e) => SyncComponentToModel();
    private void CompComboChanged(object? sender, SelectionChangedEventArgs e) => SyncComponentToModel();
    private void CompCheckChanged(object? sender, RoutedEventArgs e) => SyncComponentToModel();

    private void SyncComponentToModel()
    {
        if (_selectedComponent is null || _loadingUi) return;

        _selectedComponent.Name = GetText("CompNameBox");
        _selectedComponent.Category = GetText("CompCatBox");
        if (Enum.TryParse<TemplateAddedElementKind>(this.FindControl<ComboBox>("CompKindCombo")?.SelectedItem?.ToString(), out var k))
            _selectedComponent.Kind = k;
        if (Enum.TryParse<TemplateAnchor>(this.FindControl<ComboBox>("CompAnchorCombo")?.SelectedItem?.ToString(), out var anc))
            _selectedComponent.Anchor = anc;
        if (Enum.TryParse<TemplateTargetPageScope>(this.FindControl<ComboBox>("CompPageScopeCombo")?.SelectedItem?.ToString(), out var ps))
            _selectedComponent.PageScope = ps;

        _selectedComponent.SpecificPageNumber = ParseOptionalInt("CompSpecPageBox") ?? 1;
        _selectedComponent.OffsetX = ParseOptionalInt("CompOffXBox") ?? 0;
        _selectedComponent.OffsetY = ParseOptionalInt("CompOffYBox") ?? 0;
        _selectedComponent.Width = ParseOptionalInt("CompWBox") ?? 0;
        _selectedComponent.Height = ParseOptionalInt("CompHBox") ?? 0;

        int artId = ParseOptionalInt("CompArtIdBox") ?? 0;
        if (_selectedComponent.Kind == TemplateAddedElementKind.Button)
            _selectedComponent.NormalId = artId;
        else
            _selectedComponent.GumpId = artId;

        _selectedComponent.PressedId = ParseOptionalInt("CompPressedIdBox") ?? 0;
        _selectedComponent.PreferredButtonId = ParseOptionalInt("CompBtnIdBox") ?? 0;
        if (Enum.TryParse<GumpButtonType>(this.FindControl<ComboBox>("CompBtnTypeCombo")?.SelectedItem?.ToString(), out var bt))
            _selectedComponent.ButtonType = bt;

        _selectedComponent.Hue = ParseOptionalInt("CompHueBox") ?? 0;
        _selectedComponent.Param = ParseOptionalInt("CompParamBox") ?? 0;
        _selectedComponent.Text = GetText("CompTextBox");
        _selectedComponent.InsertBehindExisting = this.FindControl<CheckBox>("CompBehindCheck")?.IsChecked ?? false;
        _selectedComponent.OnResponseSnippet = GetText("CompSnippetBox");

        UpdateLivePreview();
    }

    private void AddComponent_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        _editingTemplate.AddedComponents.Add(new TemplateAddedComponent
        {
            Name = "Custom Button",
            Category = "Added Buttons",
            Kind = TemplateAddedElementKind.Button,
            Anchor = TemplateAnchor.BottomRight,
            OffsetX = -46,
            OffsetY = -34,
            NormalId = 4005,
            PressedId = 4007,
            PreferredButtonId = 500,
            ButtonType = GumpButtonType.Reply,
            OnResponseSnippet = "// TODO: Handle custom button"
        });
        RefreshComponentsList(_editingTemplate.AddedComponents.Count - 1);
        UpdateLivePreview();
    }

    private void RemoveComponent_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        var lb = this.FindControl<ListBox>("ComponentsList");
        if (lb is null || lb.SelectedIndex < 0 || lb.SelectedIndex >= _editingTemplate.AddedComponents.Count) return;

        _editingTemplate.AddedComponents.RemoveAt(lb.SelectedIndex);
        _selectedComponent = null;
        RefreshComponentsList();
        UpdateLivePreview();
    }

    // ── CRUD, Import/Export, Folder, Extract, Actions ──────────

    private async void NewTemplate_Click(object? sender, RoutedEventArgs e)
    {
        var tpl = new GumpStyleTemplate
        {
            Name = $"New Template {_mainVm.TemplateLibrary.Templates.Count + 1}",
            Category = "Custom"
        };
        await _mainVm.TemplateLibrary.SaveTemplateAsync(tpl);
        RefreshTemplatesList(tpl.Id);
        SetStatus($"✅ Created template '{tpl.Name}'.");
    }

    private async void DuplicateTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        SyncEditorToModel();
        var copy = _editingTemplate.Clone();
        copy.Id = $"{TemplateSerializer.SanitizeFileName(copy.Name).ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..4]}";
        copy.Name += " (Copy)";
        copy.FilePath = null;
        await _mainVm.TemplateLibrary.SaveTemplateAsync(copy);
        RefreshTemplatesList(copy.Id);
        SetStatus($"✅ Duplicated as '{copy.Name}'.");
    }

    private void DeleteTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        var original = _mainVm.TemplateLibrary.FindById(_editingTemplate.Id);
        if (original is not null)
        {
            _mainVm.TemplateLibrary.DeleteTemplate(original);
            SetStatus($"🗑 Deleted template '{original.Name}'.");
            RefreshTemplatesList();
        }
    }

    private async void ExtractFromCanvas_Click(object? sender, RoutedEventArgs e)
    {
        if (!_mainVm.Document.GetAllElements().Any())
        {
            SetStatus("⚠ Current canvas is empty — load or design a gump first.");
            return;
        }

        var extracted = TemplateExtractor.ExtractFromDocument(
            _mainVm.Document,
            $"{_mainVm.Document.GumpClassName} Theme",
            "Extracted");

        await _mainVm.TemplateLibrary.SaveTemplateAsync(extracted);
        RefreshTemplatesList(extracted.Id);
        SetStatus($"🧪 Extracted template '{extracted.Name}' from current canvas.");
    }

    private async void ChooseTemplatesFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Templates Directory (e.g., shared Git folder)",
            AllowMultiple = false
        });
        if (folders.Count == 0) return;

        var path = folders[0].Path.LocalPath;
        if (_mainVm.ActiveProfile is not null)
        {
            _mainVm.ActiveProfile.TemplatesDirectoryPath = path;
            try { await ProfileSerializer.SaveAsync(_mainVm.ActiveProfile); } catch { }
            _mainVm.TemplateLibrary.LoadForProfile(_mainVm.ActiveProfile, seedStartersIfEmpty: false);
        }
        else
        {
            var temp = new ShardProfile { TemplatesDirectoryPath = path };
            _mainVm.TemplateLibrary.LoadForProfile(temp, seedStartersIfEmpty: false);
        }

        RefreshFolderLabel();
        RefreshTemplatesList();
        SetStatus($"📁 Loaded {_mainVm.TemplateLibrary.Templates.Count} templates from {path}");
    }

    private async void ImportTemplate_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import GumpForge Template",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("GumpForge Template") { Patterns = ["*.gftemplate"] }]
        });
        if (files.Count == 0) return;

        var imported = await _mainVm.TemplateLibrary.ImportTemplateAsync(files[0].Path.LocalPath);
        if (imported is not null)
        {
            RefreshTemplatesList(imported.Id);
            SetStatus($"📥 Imported '{imported.Name}'.");
        }
    }

    private async void ExportTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        SyncEditorToModel();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export GumpForge Template",
            DefaultExtension = "gftemplate",
            SuggestedFileName = TemplateSerializer.SanitizeFileName(_editingTemplate.Name),
            FileTypeChoices = [new FilePickerFileType("GumpForge Template") { Patterns = ["*.gftemplate"] }]
        });
        if (file is null) return;

        await _mainVm.TemplateLibrary.ExportTemplateAsync(_editingTemplate, file.Path.LocalPath);
        SetStatus($"📤 Exported '{_editingTemplate.Name}'.");
    }

    private async void SaveTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        SyncEditorToModel();
        await _mainVm.TemplateLibrary.SaveTemplateAsync(_editingTemplate.Clone());
        _mainVm.SelectedCustomTemplate = _mainVm.TemplateLibrary.FindById(_editingTemplate.Id);
        RefreshTemplatesList(_editingTemplate.Id);
        SetStatus($"✅ Saved '{_editingTemplate.Name}' → {Path.GetFileName(_editingTemplate.FilePath ?? "")}");
    }

    private async void NewGumpFromTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        SyncEditorToModel();
        await _mainVm.TemplateLibrary.SaveTemplateAsync(_editingTemplate.Clone());
        _mainVm.NewFromCustomTemplateCommand.Execute(_editingTemplate);
        Close(true);
    }

    private async void ApplyToCanvas_Click(object? sender, RoutedEventArgs e)
    {
        if (_editingTemplate is null) return;
        SyncEditorToModel();
        var saved = await _mainVm.TemplateLibrary.SaveTemplateAsync(_editingTemplate.Clone());
        _mainVm.SelectedCustomTemplate = saved;
        RequestedApplyTemplate = saved;
        Close(true);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(false);

    // ── Control Access Helpers ─────────────────────────────────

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

    private void SetIntOpt(string name, int? value) =>
        SetText(name, value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);

    private int? ParseOptionalInt(string name) =>
        AssetPickerWindow.TryParseId(GetText(name), out int val) ? val : null;

    private ButtonArtPair? ParseButtonPair(string nBox, string pBox)
    {
        var n = ParseOptionalInt(nBox);
        if (!n.HasValue) return null;
        var p = ParseOptionalInt(pBox) ?? (n.Value + 1);
        return new ButtonArtPair(n.Value, p);
    }

    private ToggleArtPair? ParseTogglePair(string offBox, string onBox)
    {
        var off = ParseOptionalInt(offBox);
        if (!off.HasValue) return null;
        var on = ParseOptionalInt(onBox) ?? (off.Value + 1);
        return new ToggleArtPair(off.Value, on);
    }

    private void SelectComboString(string name, string value)
    {
        var cb = this.FindControl<ComboBox>(name);
        if (cb?.ItemsSource is IList<string> list)
        {
            int idx = list.IndexOf(value);
            cb.SelectedIndex = idx >= 0 ? idx : 0;
        }
    }

    private void SelectBoolCombo(string name, bool? val) =>
        SelectComboString(name, val.HasValue ? (val.Value ? "True" : "False") : "(Unchanged)");

    private bool? ParseBoolCombo(string name)
    {
        var sel = this.FindControl<ComboBox>(name)?.SelectedItem?.ToString();
        return sel switch { "True" => true, "False" => false, _ => null };
    }

    private void SetCheck(string name, bool val)
    {
        var cb = this.FindControl<CheckBox>(name);
        if (cb is not null) cb.IsChecked = val;
    }
}
