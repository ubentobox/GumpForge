using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using GumpForge.Core.Commands;
using GumpForge.Core.Models;

namespace GumpForge.Core.Services;

public enum TemplateChangeKind
{
    ModifyElement,
    AddElement,
    RemoveElement,
    UpdateInjectedElement,
    DocumentFlag,
    FrameExpansion
}

public class TemplateOverlapWarning
{
    public Guid ElementAId { get; init; }
    public string ElementAName { get; init; } = string.Empty;
    public Guid ElementBId { get; init; }
    public string ElementBName { get; init; } = string.Empty;
    public int PageNumber { get; init; }
    public string Message => $"Page {PageNumber}: '{ElementAName}' overlaps '{ElementBName}'";
}

/// <summary>
/// A single opt-outable change proposed by applying a template to a gump.
/// </summary>
public partial class TemplateChangeItem : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Category { get; init; } = "General";
    public TemplateChangeKind Kind { get; init; }
    public Guid? TargetElementId { get; init; }
    public int PageNumber { get; init; }
    public string DisplayTitle { get; init; } = string.Empty;
    public string DetailSummary { get; init; } = string.Empty;
    public string? MatchedRole { get; init; }

    public string? LoopCallSiteId { get; init; }
    public int LoopInstanceCount { get; set; }
    public bool HasDynamicWarning { get; init; }
    public string? WarningMessage { get; set; }

    [ObservableProperty] private bool _isEnabled = true;

    public Dictionary<string, object?> PropertyChanges { get; } = [];
    public Dictionary<string, object?> OriginalValues { get; } = [];
    public GumpElement? AddedElementPrototype { get; init; }
    public TemplateAddedComponent? SourceComponent { get; init; }
    public ElementSourceProvenance? SourceProvenance { get; init; }
    public bool InsertBehindExisting { get; init; }

    public string LoopBadge => !string.IsNullOrEmpty(LoopCallSiteId) && LoopInstanceCount > 1
        ? $"Loop (×{LoopInstanceCount})"
        : string.Empty;

    public bool HasLoopBadge => !string.IsNullOrEmpty(LoopBadge);
    public bool HasWarning => !string.IsNullOrEmpty(WarningMessage);
    public string PageBadge => $"P{PageNumber}";
}

/// <summary>
/// Category grouping in the two-level Approval Opt-Out Checklist.
/// </summary>
public partial class TemplateChangeCategory : ObservableObject
{
    public string Name { get; init; } = string.Empty;
    public ObservableCollection<TemplateChangeItem> Items { get; } = [];

    private bool _syncing;

    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _isExpanded = true;

    public int EnabledCount => Items.Count(i => i.IsEnabled);
    public int TotalCount => Items.Count;
    public string HeaderText => $"{Name} ({EnabledCount}/{TotalCount})";

    public event Action? SelectionChanged;

    public void AttachItemListeners()
    {
        foreach (var item in Items)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(TemplateChangeItem.IsEnabled))
                    SyncFromChildren();
            };
        }
        SyncFromChildren(notify: false);
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (_syncing) return;
        _syncing = true;
        foreach (var item in Items)
            item.IsEnabled = value;
        _syncing = false;
        OnPropertyChanged(nameof(EnabledCount));
        OnPropertyChanged(nameof(HeaderText));
        SelectionChanged?.Invoke();
    }

    private void SyncFromChildren(bool notify = true)
    {
        if (_syncing) return;
        _syncing = true;
        bool anyEnabled = Items.Any(i => i.IsEnabled);
        if (IsEnabled != anyEnabled)
            IsEnabled = anyEnabled;
        _syncing = false;
        OnPropertyChanged(nameof(EnabledCount));
        OnPropertyChanged(nameof(HeaderText));
        if (notify)
            SelectionChanged?.Invoke();
    }
}

public class TemplateApplicationPlan
{
    public required GumpStyleTemplate SourceTemplate { get; init; }
    public required GumpStyleTemplate EffectiveTemplate { get; init; }
    public required GumpDocument OriginalSnapshot { get; init; }
    public List<TemplateChangeItem> Changes { get; } = [];
    public ObservableCollection<TemplateChangeCategory> Categories { get; } = [];

    /// <summary>Original bounding box of the target gump before expansion.</summary>
    public (int MinX, int MinY, int MaxX, int MaxY) HostBounds { get; init; }

    public int EnabledChangeCount => Changes.Count(c => c.IsEnabled);
    public int TotalChangeCount => Changes.Count;
    public bool HasDynamicOrLoopWarnings => Changes.Any(c => c.HasWarning);

    /// <summary>
    /// Toggles all changes associated with a specific element Id (used for Click-to-Opt-Out on preview canvas).
    /// Also syncs sibling loop instances if toggleLoopTogether is true.
    /// </summary>
    public bool ToggleElementOptOut(Guid elementId, bool toggleLoopTogether = false)
    {
        var matching = Changes.Where(c => c.TargetElementId == elementId).ToList();
        if (matching.Count == 0) return false;

        bool nextState = !matching.Any(c => c.IsEnabled);
        var callSites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in matching)
        {
            item.IsEnabled = nextState;
            if (toggleLoopTogether && !string.IsNullOrEmpty(item.LoopCallSiteId))
                callSites.Add(item.LoopCallSiteId);
        }

        if (callSites.Count > 0)
        {
            foreach (var item in Changes)
            {
                if (!string.IsNullOrEmpty(item.LoopCallSiteId) && callSites.Contains(item.LoopCallSiteId))
                    item.IsEnabled = nextState;
            }
        }

        return true;
    }

    /// <summary>
    /// Detects loop call sites where some iterations are enabled and others are opted out.
    /// </summary>
    public List<string> GetPartialLoopOptOutWarnings()
    {
        var warnings = new List<string>();
        var loopGroups = Changes
            .Where(c => !string.IsNullOrEmpty(c.LoopCallSiteId) && c.LoopInstanceCount > 1)
            .GroupBy(c => c.LoopCallSiteId!, StringComparer.Ordinal);

        foreach (var grp in loopGroups)
        {
            int enabled = grp.Count(c => c.IsEnabled);
            int total = grp.Count();
            if (enabled > 0 && enabled < total)
            {
                var first = grp.First();
                warnings.Add(
                    $"Partial loop opt-out at line {first.SourceProvenance?.LineNumber ?? 0} ({enabled}/{total} selected): " +
                    $"C# loop call cannot be partially patched in-place — enable all or opt out all to patch cleanly.");
            }
        }

        return warnings;
    }
}

public class TemplatePreviewResult
{
    public required GumpDocument PreviewDocument { get; init; }
    public HashSet<Guid> ModifiedElementIds { get; } = [];
    public HashSet<Guid> AddedElementIds { get; } = [];
    public HashSet<Guid> OptedOutElementIds { get; } = [];
    public List<TemplateOverlapWarning> Overlaps { get; } = [];
    public List<string> Warnings { get; } = [];
}

/// <summary>
/// Two-tier template matching, diff planning, live preview generation, and undoable commit engine.
/// </summary>
public static partial class TemplateEngine
{
    private static readonly int[] KnownPrevArrowIds = [2235, 4014, 4015, 4016, 250, 251, 5603, 5607, 9909, 9910];
    private static readonly int[] KnownNextArrowIds = [2236, 4005, 4006, 4007, 252, 253, 5601, 5605, 9903, 9904];
    private static readonly int[] KnownCloseButtonIds = [4017, 4018, 4019, 241, 242, 243, 2119, 2120, 2121, 1150, 1151, 1152, 0xFB1, 0xFB2, 0xFB3];

    /// <summary>
    /// Builds an opt-outable application plan for applying a template to a document.
    /// </summary>
    public static TemplateApplicationPlan CreatePlan(
        GumpDocument targetDocument,
        GumpStyleTemplate template,
        IReadOnlyDictionary<string, GumpStyleTemplate>? templateLookup = null,
        Func<int, (int Width, int Height)?>? getAssetDimensions = null)
    {
        var effective = templateLookup is not null
            ? template.ResolveEffective(templateLookup)
            : template.Clone();

        var snapshot = targetDocument.CloneDocument();
        var allElements = snapshot.GetAllElements().ToList();
        var hostBounds = ComputeBounds(allElements, snapshot);

        var plan = new TemplateApplicationPlan
        {
            SourceTemplate = template,
            EffectiveTemplate = effective,
            OriginalSnapshot = snapshot,
            HostBounds = hostBounds
        };

        var slots = effective.Slots;
        var layout = effective.Layout;

        // 1. Frame Expansion (if template requests extra padding for headers/footers/borders)
        int expTop = Math.Max(0, layout.ExpandTop);
        int expBottom = Math.Max(0, layout.ExpandBottom);
        int expLeft = Math.Max(0, layout.ExpandLeft);
        int expRight = Math.Max(0, layout.ExpandRight);

        var primaryBg = FindPrimaryBackground(snapshot);

        if (expTop > 0 || expBottom > 0 || expLeft > 0 || expRight > 0)
        {
            var expChange = new TemplateChangeItem
            {
                Category = "Frame & Layout Expansion",
                Kind = TemplateChangeKind.FrameExpansion,
                TargetElementId = primaryBg?.Id,
                PageNumber = primaryBg?.Page ?? 0,
                DisplayTitle = $"Expand frame (+L:{expLeft}, +T:{expTop}, +R:{expRight}, +B:{expBottom})",
                DetailSummary = layout.EffectiveShiftExistingContent && (expLeft > 0 || expTop > 0)
                    ? $"Expand outer frame and shift interior elements by ({expLeft}, {expTop})"
                    : "Expand outer frame bounds to accommodate injected template components",
                MatchedRole = "FrameExpansion"
            };
            expChange.PropertyChanges["ExpandTop"] = expTop;
            expChange.PropertyChanges["ExpandBottom"] = expBottom;
            expChange.PropertyChanges["ExpandLeft"] = expLeft;
            expChange.PropertyChanges["ExpandRight"] = expRight;
            expChange.PropertyChanges["ShiftExisting"] = layout.EffectiveShiftExistingContent;
            plan.Changes.Add(expChange);
        }

        // 2. Document Behavior Flags
        PlanDocumentFlag(plan, snapshot, "IsClosable", snapshot.IsClosable, slots.IsClosable, "Closable");
        PlanDocumentFlag(plan, snapshot, "IsDisposable", snapshot.IsDisposable, slots.IsDisposable, "Disposable");
        PlanDocumentFlag(plan, snapshot, "IsDraggable", snapshot.IsDraggable, slots.IsDraggable, "Draggable");
        PlanDocumentFlag(plan, snapshot, "IsResizable", snapshot.IsResizable, slots.IsResizable, "Resizable");

        // 3. Per-Element Restyling (Tier 1: Exact ID Remap → Tier 2: Semantic Role Heuristics)
        var alphaRegions = allElements.OfType<GumpAlphaRegion>().ToList();
        var titleThresholdY = hostBounds.MinY + Math.Max(36, (hostBounds.MaxY - hostBounds.MinY) / 7);

        foreach (var page in snapshot.Pages)
        {
            var pageElements = page.Elements.SelectMany(GumpDocument.FlattenElement).ToList();
            var pageLabels = pageElements.OfType<GumpLabel>().ToList();

            foreach (var element in pageElements)
            {
                // Skip elements previously injected by THIS template's AddedComponents — handled in step 5
                if (element.TemplateInfo is not null &&
                    string.Equals(element.TemplateInfo.TemplateId, effective.Id, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(element.TemplateInfo.ComponentId))
                {
                    continue;
                }

                // Tier 1: Exact GumpID Remap Rules
                var remap = FindMatchingRemap(effective.IdRemaps, element);
                if (remap is not null)
                {
                    var remapItem = CreateRemapChange(element, remap, layout, getAssetDimensions);
                    if (remapItem is not null)
                    {
                        plan.Changes.Add(remapItem);
                        continue;
                    }
                }

                // Tier 2: Semantic Role Heuristics
                var roleItem = CreateSemanticStyleChange(
                    element, primaryBg, pageElements, pageLabels,
                    hostBounds, titleThresholdY, slots, layout, getAssetDimensions);
                if (roleItem is not null)
                {
                    plan.Changes.Add(roleItem);
                }
            }
        }

        // 4. Alpha Region Policy
        if (slots.AlphaRegionPolicy == TemplateAlphaPolicy.Remove)
        {
            foreach (var alpha in alphaRegions)
            {
                plan.Changes.Add(new TemplateChangeItem
                {
                    Category = "Alpha Overlays",
                    Kind = TemplateChangeKind.RemoveElement,
                    TargetElementId = alpha.Id,
                    PageNumber = alpha.Page,
                    DisplayTitle = $"Remove {SafeName(alpha)} ({alpha.X},{alpha.Y} {alpha.Width}×{alpha.Height})",
                    DetailSummary = "Template policy removes translucent alpha regions",
                    MatchedRole = "AlphaRegionRemove",
                    LoopCallSiteId = alpha.SourceInfo?.IsLoopGenerated == true ? alpha.SourceInfo.CallSiteId : null,
                    SourceProvenance = alpha.SourceInfo?.Clone()
                });
            }
        }
        else if (slots.AlphaRegionPolicy == TemplateAlphaPolicy.EnsurePresent && alphaRegions.Count == 0 && primaryBg is not null)
        {
            int inset = 10;
            int ax = primaryBg.X + inset;
            int ay = primaryBg.Y + inset;
            int aw = Math.Max(40, primaryBg.Width - inset * 2);
            int ah = Math.Max(40, primaryBg.Height - inset * 2);

            var alphaProto = new GumpAlphaRegion
            {
                Name = "Template_AlphaRegion",
                X = ax,
                Y = ay,
                Width = aw,
                Height = ah,
                Page = primaryBg.Page,
                TemplateInfo = new ElementTemplateProvenance
                {
                    TemplateId = effective.Id,
                    ComponentId = "__auto-alpha",
                    MatchedRole = "AlphaRegionEnsure"
                }
            };

            plan.Changes.Add(new TemplateChangeItem
            {
                Category = "Alpha Overlays",
                Kind = TemplateChangeKind.AddElement,
                TargetElementId = alphaProto.Id,
                PageNumber = primaryBg.Page,
                DisplayTitle = $"+ AlphaRegion ({ax},{ay} {aw}×{ah})",
                DetailSummary = "Add translucent alpha overlay inset inside primary background",
                MatchedRole = "AlphaRegionEnsure",
                AddedElementPrototype = alphaProto,
                InsertBehindExisting = false
            });
        }

        // 5. Anchored Structural Additions (with idempotent update for previously injected components)
        var usedButtonIds = new HashSet<int>(
            allElements.OfType<GumpButton>().Select(b => b.ButtonId));

        // Expanded bounding box used to anchor newly added components
        var expandedBounds = (
            MinX: hostBounds.MinX,
            MinY: hostBounds.MinY,
            MaxX: hostBounds.MaxX + expLeft + expRight,
            MaxY: hostBounds.MaxY + expTop + expBottom
        );

        foreach (var comp in effective.AddedComponents)
        {
            var targetPages = ResolveTargetPages(snapshot, comp);
            foreach (var pageNum in targetPages)
            {
                // Check if this template component was already injected on this page
                var existingInjected = FindExistingInjectedElement(snapshot, pageNum, effective.Id, comp.ComponentId);
                var proto = BuildInjectedElement(
                    comp, snapshot, pageNum, expandedBounds, effective.Id,
                    usedButtonIds, existingInjected, getAssetDimensions);

                if (existingInjected is not null)
                {
                    var updateItem = CreateUpdateInjectedChange(existingInjected, proto, comp);
                    if (updateItem is not null)
                        plan.Changes.Add(updateItem);
                }
                else
                {
                    plan.Changes.Add(new TemplateChangeItem
                    {
                        Category = string.IsNullOrWhiteSpace(comp.Category) ? "Added Components" : comp.Category,
                        Kind = TemplateChangeKind.AddElement,
                        TargetElementId = proto.Id,
                        PageNumber = pageNum,
                        DisplayTitle = $"+ {comp.Name} ({proto.ElementType} @ {proto.X},{proto.Y})",
                        DetailSummary = DescribeInjectedElement(proto, comp),
                        MatchedRole = $"Added:{comp.ComponentId}",
                        AddedElementPrototype = proto,
                        SourceComponent = comp.Clone(),
                        InsertBehindExisting = comp.InsertBehindExisting
                    });
                }
            }
        }

        // 6. Count shared loop call sites so UI shows "Loop (×N)" badges cleanly
        var loopCounts = plan.Changes
            .Where(c => !string.IsNullOrEmpty(c.LoopCallSiteId))
            .GroupBy(c => c.LoopCallSiteId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        foreach (var change in plan.Changes)
        {
            if (!string.IsNullOrEmpty(change.LoopCallSiteId) &&
                loopCounts.TryGetValue(change.LoopCallSiteId, out int count))
            {
                change.LoopInstanceCount = count;
            }
        }

        // 7. Build hierarchical Categories collection
        foreach (var group in plan.Changes.GroupBy(c => c.Category))
        {
            var cat = new TemplateChangeCategory { Name = group.Key };
            foreach (var item in group)
                cat.Items.Add(item);
            cat.AttachItemListeners();
            plan.Categories.Add(cat);
        }

        return plan;
    }

    /// <summary>
    /// Applies all currently enabled changes in the plan to a fresh clone of OriginalSnapshot
    /// for live "After" preview rendering and diff/overlap analysis.
    /// </summary>
    public static TemplatePreviewResult BuildPreview(TemplateApplicationPlan plan)
    {
        var previewDoc = plan.OriginalSnapshot.CloneDocument();
        var result = new TemplatePreviewResult { PreviewDocument = previewDoc };

        // Map of elements by Id for fast lookup
        var elementLookup = previewDoc.GetAllElements().ToDictionary(e => e.Id);

        // Apply Frame Expansion first if enabled
        var expansion = plan.Changes.FirstOrDefault(c => c.Kind == TemplateChangeKind.FrameExpansion && c.IsEnabled);
        if (expansion is not null)
        {
            ApplyFrameExpansionToDocument(previewDoc, expansion);
            if (expansion.TargetElementId.HasValue)
                result.ModifiedElementIds.Add(expansion.TargetElementId.Value);
        }

        // Track opted-out element IDs
        foreach (var change in plan.Changes.Where(c => !c.IsEnabled))
        {
            if (change.TargetElementId.HasValue)
                result.OptedOutElementIds.Add(change.TargetElementId.Value);
        }

        // Apply enabled changes
        foreach (var change in plan.Changes.Where(c => c.IsEnabled))
        {
            switch (change.Kind)
            {
                case TemplateChangeKind.DocumentFlag:
                    ApplyDocumentFlagChange(previewDoc, change);
                    break;

                case TemplateChangeKind.ModifyElement:
                    if (change.TargetElementId.HasValue && elementLookup.TryGetValue(change.TargetElementId.Value, out var el))
                    {
                        ApplyPropertyChangesToElement(el, change.PropertyChanges);
                        el.TemplateInfo = new ElementTemplateProvenance
                        {
                            TemplateId = plan.EffectiveTemplate.Id,
                            ComponentId = el.TemplateInfo?.ComponentId,
                            MatchedRole = change.MatchedRole
                        };
                        result.ModifiedElementIds.Add(el.Id);
                    }
                    break;

                case TemplateChangeKind.UpdateInjectedElement:
                    if (change.TargetElementId.HasValue && elementLookup.TryGetValue(change.TargetElementId.Value, out var existing))
                    {
                        ApplyPropertyChangesToElement(existing, change.PropertyChanges);
                        result.ModifiedElementIds.Add(existing.Id);
                    }
                    break;

                case TemplateChangeKind.RemoveElement:
                    if (change.TargetElementId.HasValue && elementLookup.TryGetValue(change.TargetElementId.Value, out var toRemove))
                    {
                        RemoveElementFromDocument(previewDoc, toRemove);
                    }
                    break;

                case TemplateChangeKind.AddElement:
                    if (change.AddedElementPrototype is not null)
                    {
                        var clone = change.AddedElementPrototype.ClonePreservingIdentity();
                        var page = previewDoc.GetOrCreatePage(change.PageNumber);
                        if (change.InsertBehindExisting)
                            page.Elements.Insert(0, clone);
                        else
                            page.Elements.Add(clone);
                        result.AddedElementIds.Add(clone.Id);
                    }
                    break;
            }
        }

        // Fit canvas bounds so nothing is clipped in preview
        FitCanvasToElements(previewDoc);
        previewDoc.AppliedTemplateId = plan.EffectiveTemplate.Id;
        previewDoc.AppliedTemplateName = plan.EffectiveTemplate.Name;

        // Overlap detection & partial loop warnings
        result.Overlaps.AddRange(DetectOverlaps(previewDoc, result.ModifiedElementIds, result.AddedElementIds));
        result.Warnings.AddRange(plan.GetPartialLoopOptOutWarnings());
        foreach (var ov in result.Overlaps.Take(10))
            result.Warnings.Add($"Overlap warning — {ov.Message}");

        return result;
    }

    /// <summary>
    /// Creates a single atomic UndoStack command that commits all enabled changes to the live document.
    /// </summary>
    public static BatchCommand CreateCommitCommand(GumpDocument liveDocument, TemplateApplicationPlan plan)
    {
        var commands = new List<IEditCommand>();
        var liveLookup = liveDocument.GetAllElements().ToDictionary(e => e.Id);

        // 1. Frame expansion
        var expansion = plan.Changes.FirstOrDefault(c => c.Kind == TemplateChangeKind.FrameExpansion && c.IsEnabled);
        if (expansion is not null)
        {
            int expTop = GetIntObj(expansion.PropertyChanges, "ExpandTop");
            int expBottom = GetIntObj(expansion.PropertyChanges, "ExpandBottom");
            int expLeft = GetIntObj(expansion.PropertyChanges, "ExpandLeft");
            int expRight = GetIntObj(expansion.PropertyChanges, "ExpandRight");
            bool shift = GetBoolObj(expansion.PropertyChanges, "ShiftExisting");

            var primaryBg = expansion.TargetElementId.HasValue && liveLookup.TryGetValue(expansion.TargetElementId.Value, out var foundBg)
                ? foundBg
                : FindPrimaryBackground(liveDocument);

            if (primaryBg is not null)
            {
                commands.Add(new ResizeElementCommand(
                    primaryBg,
                    primaryBg.X,
                    primaryBg.Y,
                    primaryBg.Width + expLeft + expRight,
                    primaryBg.Height + expTop + expBottom));
            }

            if (shift && (expLeft > 0 || expTop > 0))
            {
                foreach (var el in liveDocument.GetAllElements())
                {
                    if (el == primaryBg) continue;
                    commands.Add(new MoveElementCommand(el, el.X + expLeft, el.Y + expTop));
                }
            }
        }

        // 2. Document flags & element changes
        foreach (var change in plan.Changes.Where(c => c.IsEnabled))
        {
            switch (change.Kind)
            {
                case TemplateChangeKind.DocumentFlag:
                    AddDocumentFlagCommand(commands, liveDocument, change);
                    break;

                case TemplateChangeKind.ModifyElement:
                case TemplateChangeKind.UpdateInjectedElement:
                    if (change.TargetElementId.HasValue && liveLookup.TryGetValue(change.TargetElementId.Value, out var targetEl))
                    {
                        AddElementPropertyCommands(commands, targetEl, change.PropertyChanges, plan.EffectiveTemplate.Id, change.MatchedRole);
                    }
                    break;

                case TemplateChangeKind.RemoveElement:
                    if (change.TargetElementId.HasValue && liveLookup.TryGetValue(change.TargetElementId.Value, out var remEl))
                    {
                        var page = liveDocument.Pages.FirstOrDefault(p => p.Elements.Contains(remEl));
                        if (page is not null)
                            commands.Add(new RemoveElementCommand(page, remEl));
                    }
                    break;

                case TemplateChangeKind.AddElement:
                    if (change.AddedElementPrototype is not null)
                    {
                        var clone = change.AddedElementPrototype.ClonePreservingIdentity();
                        var page = liveDocument.GetOrCreatePage(change.PageNumber);
                        commands.Add(new AddElementCommand(page, clone));
                        if (change.InsertBehindExisting)
                            commands.Add(new ReorderElementCommand(page, clone, 0));
                    }
                    break;
            }
        }

        // 3. Record template metadata on document undoably
        string? oldTplId = liveDocument.AppliedTemplateId;
        string? oldTplName = liveDocument.AppliedTemplateName;
        commands.Add(new ChangePropertyCommand<string?>(
            v => liveDocument.AppliedTemplateId = v, oldTplId, plan.EffectiveTemplate.Id, "Set AppliedTemplateId"));
        commands.Add(new ChangePropertyCommand<string?>(
            v => liveDocument.AppliedTemplateName = v, oldTplName, plan.EffectiveTemplate.Name, "Set AppliedTemplateName"));

        // 4. Expand canvas if needed so new components aren't clipped
        var preview = BuildPreview(plan);
        if (preview.PreviewDocument.CanvasWidth > liveDocument.CanvasWidth)
        {
            commands.Add(new ChangePropertyCommand<int>(
                v => liveDocument.CanvasWidth = v, liveDocument.CanvasWidth, preview.PreviewDocument.CanvasWidth, "Expand CanvasWidth"));
        }
        if (preview.PreviewDocument.CanvasHeight > liveDocument.CanvasHeight)
        {
            commands.Add(new ChangePropertyCommand<int>(
                v => liveDocument.CanvasHeight = v, liveDocument.CanvasHeight, preview.PreviewDocument.CanvasHeight, "Expand CanvasHeight"));
        }

        return new BatchCommand(commands, $"Apply Template '{plan.EffectiveTemplate.Name}'");
    }

    // ── Semantic Role Classification ────────────────────────────

    public static GumpElement? FindPrimaryBackground(GumpDocument doc)
    {
        var page0 = doc.Pages.FirstOrDefault(p => p.PageNumber == 0);
        if (page0 is null) return null;

        var flat = page0.Elements.SelectMany(GumpDocument.FlattenElement).ToList();
        var largestBg = flat.OfType<GumpBackground>()
            .OrderByDescending(b => b.Width * b.Height)
            .FirstOrDefault();
        if (largestBg is not null) return largestBg;

        // Fallback: full-size cover image (e.g., Spellbook cover 0x8AC or Book 500)
        return flat.OfType<GumpImage>()
            .Where(img => img.Width >= 200 && img.Height >= 150)
            .OrderByDescending(img => img.Width * img.Height)
            .FirstOrDefault();
    }

    public static TemplateButtonRole ClassifyButtonRole(
        GumpButton btn,
        List<GumpLabel> pageLabels,
        (int MinX, int MinY, int MaxX, int MaxY) hostBounds)
    {
        string name = btn.Name ?? string.Empty;
        int hostW = Math.Max(1, hostBounds.MaxX - hostBounds.MinX);
        int midX = hostBounds.MinX + hostW / 2;

        // 1. Page-switching buttons: Prev, Next, or Tab
        if (btn.ButtonType == GumpButtonType.Page)
        {
            if (name.Contains("Prev", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Back", StringComparison.OrdinalIgnoreCase) ||
                KnownPrevArrowIds.Contains(btn.NormalId))
                return TemplateButtonRole.PrevPage;

            if (name.Contains("Next", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Forward", StringComparison.OrdinalIgnoreCase) ||
                KnownNextArrowIds.Contains(btn.NormalId))
                return TemplateButtonRole.NextPage;

            if (btn.Page == 0 || name.Contains("Tab", StringComparison.OrdinalIgnoreCase))
                return TemplateButtonRole.Tab;

            // Heuristic fallback by horizontal position on content pages
            return btn.X < midX ? TemplateButtonRole.PrevPage : TemplateButtonRole.NextPage;
        }

        // 2. Close / Cancel buttons
        if (btn.ButtonId == 0 ||
            name.Contains("Close", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Cancel", StringComparison.OrdinalIgnoreCase) ||
            KnownCloseButtonIds.Contains(btn.NormalId))
        {
            return TemplateButtonRole.Close;
        }

        // Check nearby label text for "Close" / "Cancel" / "No"
        var nearbyLabel = pageLabels
            .Where(l => Math.Abs(l.Y - btn.Y) <= 16 && l.X >= btn.X - 20 && l.X <= btn.X + 80)
            .OrderBy(l => Math.Abs(l.X - btn.X) + Math.Abs(l.Y - btn.Y))
            .FirstOrDefault();
        if (nearbyLabel is not null &&
            (nearbyLabel.Text.Contains("Cancel", StringComparison.OrdinalIgnoreCase) ||
             nearbyLabel.Text.Contains("Close", StringComparison.OrdinalIgnoreCase)))
        {
            return TemplateButtonRole.Close;
        }

        // 3. Small / Cast / Pip buttons (e.g. spell cast diamond 2103/2104 <= 18×18)
        if ((btn.Width > 0 && btn.Width <= 18 && btn.Height > 0 && btn.Height <= 18) ||
            name.Contains("Cast", StringComparison.OrdinalIgnoreCase) ||
            btn.NormalId is 2103 or 2104 or 2117 or 2118 or 2360 or 2361 or 2362)
        {
            return TemplateButtonRole.SmallAction;
        }

        return TemplateButtonRole.PrimaryAction;
    }

    // ── Private Helpers ─────────────────────────────────────────

    private static GumpIdRemapRule? FindMatchingRemap(List<GumpIdRemapRule> rules, GumpElement element)
    {
        foreach (var rule in rules)
        {
            if (!string.Equals(rule.ElementKind, "Any", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(rule.ElementKind, element.ElementType, StringComparison.OrdinalIgnoreCase))
                continue;

            bool matches = element switch
            {
                GumpBackground bg => bg.GumpId == rule.SourceId,
                GumpImage img => img.GumpId == rule.SourceId,
                GumpImageTiled tiled => tiled.GumpId == rule.SourceId,
                GumpButton btn => btn.NormalId == rule.SourceId &&
                                  (!rule.SourceSecondaryId.HasValue || btn.PressedId == rule.SourceSecondaryId.Value),
                GumpCheck chk => chk.InactiveId == rule.SourceId &&
                                 (!rule.SourceSecondaryId.HasValue || chk.ActiveId == rule.SourceSecondaryId.Value),
                GumpRadio rad => rad.InactiveId == rule.SourceId &&
                                 (!rule.SourceSecondaryId.HasValue || rad.ActiveId == rule.SourceSecondaryId.Value),
                _ => false
            };

            if (matches) return rule;
        }
        return null;
    }

    private static TemplateChangeItem? CreateRemapChange(
        GumpElement element,
        GumpIdRemapRule rule,
        TemplateLayoutOptions layout,
        Func<int, (int Width, int Height)?>? getAssetDimensions)
    {
        var item = new TemplateChangeItem
        {
            Category = "ID Remap Rules",
            Kind = TemplateChangeKind.ModifyElement,
            TargetElementId = element.Id,
            PageNumber = element.Page,
            MatchedRole = $"IdRemap:{rule.Id}",
            LoopCallSiteId = element.SourceInfo?.IsLoopGenerated == true ? element.SourceInfo.CallSiteId : null,
            HasDynamicWarning = element.SourceInfo?.HasDynamicArtId == true,
            SourceProvenance = element.SourceInfo?.Clone()
        };

        switch (element)
        {
            case GumpBackground bg when bg.GumpId != rule.TargetId:
                item.OriginalValues["GumpId"] = bg.GumpId;
                item.PropertyChanges["GumpId"] = rule.TargetId;
                break;

            case GumpImage img when img.GumpId != rule.TargetId || (rule.TargetHue.HasValue && img.Hue != rule.TargetHue.Value):
                if (img.GumpId != rule.TargetId)
                {
                    item.OriginalValues["GumpId"] = img.GumpId;
                    item.PropertyChanges["GumpId"] = rule.TargetId;
                    AddSwapDimensionAdjustments(item, img, rule.TargetId, layout, getAssetDimensions);
                }
                if (rule.TargetHue.HasValue && img.Hue != rule.TargetHue.Value)
                {
                    item.OriginalValues["Hue"] = img.Hue;
                    item.PropertyChanges["Hue"] = rule.TargetHue.Value;
                }
                break;

            case GumpImageTiled tiled when tiled.GumpId != rule.TargetId:
                item.OriginalValues["GumpId"] = tiled.GumpId;
                item.PropertyChanges["GumpId"] = rule.TargetId;
                break;

            case GumpButton btn:
                int newPressed = rule.TargetSecondaryId ?? (rule.TargetId + 1);
                if (btn.NormalId == rule.TargetId && btn.PressedId == newPressed) return null;
                item.OriginalValues["NormalId"] = btn.NormalId;
                item.OriginalValues["PressedId"] = btn.PressedId;
                item.PropertyChanges["NormalId"] = rule.TargetId;
                item.PropertyChanges["PressedId"] = newPressed;
                AddSwapDimensionAdjustments(item, btn, rule.TargetId, layout, getAssetDimensions);
                break;

            case GumpCheck chk:
                int newChkActive = rule.TargetSecondaryId ?? (rule.TargetId + 1);
                if (chk.InactiveId == rule.TargetId && chk.ActiveId == newChkActive) return null;
                item.OriginalValues["InactiveId"] = chk.InactiveId;
                item.OriginalValues["ActiveId"] = chk.ActiveId;
                item.PropertyChanges["InactiveId"] = rule.TargetId;
                item.PropertyChanges["ActiveId"] = newChkActive;
                AddSwapDimensionAdjustments(item, chk, rule.TargetId, layout, getAssetDimensions);
                break;

            case GumpRadio rad:
                int newRadActive = rule.TargetSecondaryId ?? (rule.TargetId + 1);
                if (rad.InactiveId == rule.TargetId && rad.ActiveId == newRadActive) return null;
                item.OriginalValues["InactiveId"] = rad.InactiveId;
                item.OriginalValues["ActiveId"] = rad.ActiveId;
                item.PropertyChanges["InactiveId"] = rule.TargetId;
                item.PropertyChanges["ActiveId"] = newRadActive;
                AddSwapDimensionAdjustments(item, rad, rule.TargetId, layout, getAssetDimensions);
                break;

            default:
                return null;
        }

        if (item.PropertyChanges.Count == 0) return null;

        if (item.HasDynamicWarning)
        {
            item.IsEnabled = false;
            item.WarningMessage = "Dynamic art ID expression in C# — opted out by default";
        }

        string label = string.IsNullOrWhiteSpace(rule.Name)
            ? $"Remap 0x{rule.SourceId:X} → 0x{rule.TargetId:X}"
            : rule.Name;
        return FinalizeDisplay(item, $"{SafeName(element)} ({label})", FormatPropertyChanges(item));
    }

    private static TemplateChangeItem? CreateSemanticStyleChange(
        GumpElement element,
        GumpElement? primaryBg,
        List<GumpElement> pageElements,
        List<GumpLabel> pageLabels,
        (int MinX, int MinY, int MaxX, int MaxY) hostBounds,
        int titleThresholdY,
        TemplateStyleSlots slots,
        TemplateLayoutOptions layout,
        Func<int, (int Width, int Height)?>? getAssetDimensions)
    {
        switch (element)
        {
            case GumpBackground bg:
            {
                bool isPrimary = bg == primaryBg;
                int? targetId = isPrimary ? slots.PrimaryBackgroundId : (slots.SecondaryBackgroundId ?? slots.PrimaryBackgroundId);
                if (!targetId.HasValue || bg.GumpId == targetId.Value) return null;

                var item = CreateModifyItem(bg, "Backgrounds", isPrimary ? "PrimaryBackground" : "SecondaryBackground", checkDynamicArt: true);
                item.OriginalValues["GumpId"] = bg.GumpId;
                item.PropertyChanges["GumpId"] = targetId.Value;
                return FinalizeDisplay(item, $"{SafeName(bg)} (0x{bg.GumpId:X} → 0x{targetId.Value:X})",
                    $"Background GumpID {bg.GumpId} → {targetId.Value}");
            }

            case GumpImageTiled tiled:
            {
                bool isThinBorder = tiled.Width <= 12 || tiled.Height <= 12;
                int? targetId = isThinBorder
                    ? (slots.BorderTiledId ?? slots.InnerPanelTiledId)
                    : slots.InnerPanelTiledId;
                if (!targetId.HasValue || tiled.GumpId == targetId.Value) return null;

                var item = CreateModifyItem(tiled, "Borders & Panels", isThinBorder ? "BorderTiled" : "InnerPanelTiled", checkDynamicArt: true);
                item.OriginalValues["GumpId"] = tiled.GumpId;
                item.PropertyChanges["GumpId"] = targetId.Value;
                return FinalizeDisplay(item, $"{SafeName(tiled)} (0x{tiled.GumpId:X} → 0x{targetId.Value:X})",
                    $"Tiled GumpID {tiled.GumpId} → {targetId.Value}");
            }

            case GumpImage img:
            {
                // Thin decorative horizontal/vertical divider image
                bool isDivider = img != primaryBg && ((img.Width >= 80 && img.Height <= 12) || (img.Height >= 80 && img.Width <= 12));
                if (isDivider && slots.DividerImageId.HasValue && img.GumpId != slots.DividerImageId.Value)
                {
                    var item = CreateModifyItem(img, "Borders & Panels", "DividerImage", checkDynamicArt: true);
                    item.OriginalValues["GumpId"] = img.GumpId;
                    item.PropertyChanges["GumpId"] = slots.DividerImageId.Value;
                    return FinalizeDisplay(item, $"{SafeName(img)} (0x{img.GumpId:X} → 0x{slots.DividerImageId.Value:X})",
                        $"Divider GumpID {img.GumpId} → {slots.DividerImageId.Value}");
                }
                return null;
            }

            case GumpButton btn:
            {
                var role = ClassifyButtonRole(btn, pageLabels, hostBounds);
                var pair = slots.GetButtonPair(role);
                if (pair is null || (btn.NormalId == pair.NormalId && btn.PressedId == pair.PressedId))
                    return null;

                string catName = role switch
                {
                    TemplateButtonRole.Close => "Close / Cancel Buttons",
                    TemplateButtonRole.PrevPage or TemplateButtonRole.NextPage => "Page Navigation Buttons",
                    TemplateButtonRole.Tab => "Tab Buttons",
                    TemplateButtonRole.SmallAction => "Small / Cast Buttons",
                    _ => "Action Buttons"
                };

                var item = CreateModifyItem(btn, catName, $"Button:{role}", checkDynamicArt: true);
                item.OriginalValues["NormalId"] = btn.NormalId;
                item.OriginalValues["PressedId"] = btn.PressedId;
                item.PropertyChanges["NormalId"] = pair.NormalId;
                item.PropertyChanges["PressedId"] = pair.PressedId;
                AddSwapDimensionAdjustments(item, btn, pair.NormalId, layout, getAssetDimensions);

                return FinalizeDisplay(item,
                    $"{SafeName(btn)} ({btn.NormalId}/{btn.PressedId} → {pair.NormalId}/{pair.PressedId})",
                    FormatPropertyChanges(item));
            }

            case GumpCheck chk:
            {
                var pair = slots.Checkbox;
                if (pair is null || (chk.InactiveId == pair.InactiveId && chk.ActiveId == pair.ActiveId))
                    return null;

                var item = CreateModifyItem(chk, "Checkboxes & Radios", "Checkbox", checkDynamicArt: true);
                item.OriginalValues["InactiveId"] = chk.InactiveId;
                item.OriginalValues["ActiveId"] = chk.ActiveId;
                item.PropertyChanges["InactiveId"] = pair.InactiveId;
                item.PropertyChanges["ActiveId"] = pair.ActiveId;
                AddSwapDimensionAdjustments(item, chk, pair.InactiveId, layout, getAssetDimensions);

                return FinalizeDisplay(item,
                    $"{SafeName(chk)} ({chk.InactiveId}/{chk.ActiveId} → {pair.InactiveId}/{pair.ActiveId})",
                    FormatPropertyChanges(item));
            }

            case GumpRadio rad:
            {
                var pair = slots.RadioButton;
                if (pair is null || (rad.InactiveId == pair.InactiveId && rad.ActiveId == pair.ActiveId))
                    return null;

                var item = CreateModifyItem(rad, "Checkboxes & Radios", "RadioButton", checkDynamicArt: true);
                item.OriginalValues["InactiveId"] = rad.InactiveId;
                item.OriginalValues["ActiveId"] = rad.ActiveId;
                item.PropertyChanges["InactiveId"] = pair.InactiveId;
                item.PropertyChanges["ActiveId"] = pair.ActiveId;
                AddSwapDimensionAdjustments(item, rad, pair.InactiveId, layout, getAssetDimensions);

                return FinalizeDisplay(item,
                    $"{SafeName(rad)} ({rad.InactiveId}/{rad.ActiveId} → {pair.InactiveId}/{pair.ActiveId})",
                    FormatPropertyChanges(item));
            }

            case GumpLabel label:
            {
                bool isTitle = label.Y <= titleThresholdY ||
                               label.Name.Contains("Title", StringComparison.OrdinalIgnoreCase) ||
                               label.Name.Contains("Header", StringComparison.OrdinalIgnoreCase);

                int? targetHue = isTitle
                    ? (slots.TitleLabelHue ?? slots.BodyLabelHue)
                    : slots.BodyLabelHue;

                if (!targetHue.HasValue || label.Hue == targetHue.Value) return null;

                var item = CreateModifyItem(label, isTitle ? "Title Labels" : "Body Labels",
                    isTitle ? "TitleLabel" : "BodyLabel", checkDynamicHue: true);
                item.OriginalValues["Hue"] = label.Hue;
                item.PropertyChanges["Hue"] = targetHue.Value;

                string snippet = label.Text.Length > 24 ? label.Text[..24] + "…" : label.Text;
                return FinalizeDisplay(item, $"{SafeName(label)} \"{snippet}\"", $"Hue {label.Hue} → {targetHue.Value}");
            }

            case GumpLabelCropped cropped:
            {
                if (!slots.BodyLabelHue.HasValue || cropped.Hue == slots.BodyLabelHue.Value) return null;
                var item = CreateModifyItem(cropped, "Body Labels", "BodyLabelCropped", checkDynamicHue: true);
                item.OriginalValues["Hue"] = cropped.Hue;
                item.PropertyChanges["Hue"] = slots.BodyLabelHue.Value;
                return FinalizeDisplay(item, $"{SafeName(cropped)}", $"Hue {cropped.Hue} → {slots.BodyLabelHue.Value}");
            }

            case GumpTextEntry entry:
            {
                if (!slots.TextEntryHue.HasValue || entry.Hue == slots.TextEntryHue.Value) return null;
                var item = CreateModifyItem(entry, "Text Entries", "TextEntry", checkDynamicHue: true);
                item.OriginalValues["Hue"] = entry.Hue;
                item.PropertyChanges["Hue"] = slots.TextEntryHue.Value;
                return FinalizeDisplay(item, $"{SafeName(entry)}", $"Hue {entry.Hue} → {slots.TextEntryHue.Value}");
            }

            case GumpHtml html:
            {
                var item = CreateModifyItem(html, "HTML Regions", "HtmlRegion", checkDynamicText: !string.IsNullOrWhiteSpace(slots.HtmlTextColorHex));
                if (!string.IsNullOrWhiteSpace(slots.HtmlTextColorHex))
                {
                    string rewritten = RewriteHtmlBaseFontColor(html.Text, slots.HtmlTextColorHex);
                    if (!string.Equals(rewritten, html.Text, StringComparison.Ordinal))
                    {
                        item.OriginalValues["Text"] = html.Text;
                        item.PropertyChanges["Text"] = rewritten;
                    }
                }
                if (slots.HtmlHasBackground.HasValue && html.HasBackground != slots.HtmlHasBackground.Value)
                {
                    item.OriginalValues["HasBackground"] = html.HasBackground;
                    item.PropertyChanges["HasBackground"] = slots.HtmlHasBackground.Value;
                }
                if (slots.HtmlHasScrollbar.HasValue && html.HasScrollbar != slots.HtmlHasScrollbar.Value)
                {
                    item.OriginalValues["HasScrollbar"] = html.HasScrollbar;
                    item.PropertyChanges["HasScrollbar"] = slots.HtmlHasScrollbar.Value;
                }

                if (item.PropertyChanges.Count == 0) return null;
                return FinalizeDisplay(item, $"{SafeName(html)}", FormatPropertyChanges(item));
            }

            default:
                return null;
        }
    }

    private static TemplateChangeItem CreateModifyItem(
        GumpElement element,
        string category,
        string matchedRole,
        bool checkDynamicArt = false,
        bool checkDynamicHue = false,
        bool checkDynamicText = false)
    {
        bool isDynamic =
            (checkDynamicArt && element.SourceInfo?.HasDynamicArtId == true) ||
            (checkDynamicHue && element.SourceInfo?.HasDynamicHue == true) ||
            (checkDynamicText && element.SourceInfo?.HasDynamicText == true);

        var item = new TemplateChangeItem
        {
            Category = category,
            Kind = TemplateChangeKind.ModifyElement,
            TargetElementId = element.Id,
            PageNumber = element.Page,
            MatchedRole = matchedRole,
            LoopCallSiteId = element.SourceInfo?.IsLoopGenerated == true ? element.SourceInfo.CallSiteId : null,
            HasDynamicWarning = isDynamic,
            SourceProvenance = element.SourceInfo?.Clone()
        };

        if (isDynamic)
        {
            item.IsEnabled = false;
            item.WarningMessage = "Computed/dynamic C# expression — skipped by default for safety";
        }

        return item;
    }

    private static void AddSwapDimensionAdjustments(
        TemplateChangeItem item,
        GumpElement element,
        int newArtId,
        TemplateLayoutOptions layout,
        Func<int, (int Width, int Height)?>? getAssetDimensions)
    {
        if (getAssetDimensions is null) return;
        var newDims = getAssetDimensions(newArtId);
        if (newDims is not { Width: > 0, Height: > 0 }) return;

        int oldW = element.Width;
        int oldH = element.Height;
        int newW = newDims.Value.Width;
        int newH = newDims.Value.Height;

        if (oldW != newW)
        {
            item.OriginalValues["Width"] = oldW;
            item.PropertyChanges["Width"] = newW;
        }
        if (oldH != newH)
        {
            item.OriginalValues["Height"] = oldH;
            item.PropertyChanges["Height"] = newH;
        }

        if (layout.EffectiveSwapAlignment == TemplateSwapAlignment.PreserveCenter && oldW > 0 && oldH > 0)
        {
            int dx = (oldW - newW) / 2;
            int dy = (oldH - newH) / 2;
            if (dx != 0)
            {
                item.OriginalValues["X"] = element.X;
                item.PropertyChanges["X"] = Math.Max(0, element.X + dx);
            }
            if (dy != 0)
            {
                item.OriginalValues["Y"] = element.Y;
                item.PropertyChanges["Y"] = Math.Max(0, element.Y + dy);
            }
        }
    }

    private static void PlanDocumentFlag(
        TemplateApplicationPlan plan,
        GumpDocument doc,
        string propName,
        bool currentValue,
        bool? targetValue,
        string label)
    {
        if (!targetValue.HasValue || currentValue == targetValue.Value) return;
        var item = new TemplateChangeItem
        {
            Category = "Gump Behavior Flags",
            Kind = TemplateChangeKind.DocumentFlag,
            PageNumber = 0,
            DisplayTitle = $"{label}: {currentValue} → {targetValue.Value}",
            DetailSummary = $"Set gump property {label} = {targetValue.Value.ToString().ToLowerInvariant()}",
            MatchedRole = $"Flag:{propName}"
        };
        item.OriginalValues[propName] = currentValue;
        item.PropertyChanges[propName] = targetValue.Value;
        plan.Changes.Add(item);
    }

    private static List<int> ResolveTargetPages(GumpDocument doc, TemplateAddedComponent comp)
    {
        return comp.PageScope switch
        {
            TemplateTargetPageScope.Page0 => [0],
            TemplateTargetPageScope.FirstContentPage => doc.Pages.Any(p => p.PageNumber > 0)
                ? [doc.Pages.Where(p => p.PageNumber > 0).Min(p => p.PageNumber)]
                : [0],
            TemplateTargetPageScope.AllContentPages => doc.Pages.Any(p => p.PageNumber > 0)
                ? doc.Pages.Where(p => p.PageNumber > 0).OrderBy(p => p.PageNumber).Select(p => p.PageNumber).ToList()
                : [0],
            TemplateTargetPageScope.SpecificPage => [Math.Max(0, comp.SpecificPageNumber)],
            _ => [0]
        };
    }

    private static GumpElement? FindExistingInjectedElement(GumpDocument doc, int pageNum, string templateId, string componentId)
    {
        var page = doc.Pages.FirstOrDefault(p => p.PageNumber == pageNum);
        if (page is null) return null;

        return page.Elements.SelectMany(GumpDocument.FlattenElement).FirstOrDefault(e =>
            (e.TemplateInfo is not null &&
             string.Equals(e.TemplateInfo.TemplateId, templateId, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(e.TemplateInfo.ComponentId, componentId, StringComparison.OrdinalIgnoreCase)) ||
            (e.SourceInfo is not null &&
             string.Equals(e.SourceInfo.MarkerTemplateId, templateId, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(e.SourceInfo.MarkerComponentId, componentId, StringComparison.OrdinalIgnoreCase)));
    }

    private static GumpElement BuildInjectedElement(
        TemplateAddedComponent comp,
        GumpDocument doc,
        int pageNumber,
        (int MinX, int MinY, int MaxX, int MaxY) bounds,
        string templateId,
        HashSet<int> usedButtonIds,
        GumpElement? existingInjected,
        Func<int, (int Width, int Height)?>? getAssetDimensions)
    {
        int hostW = Math.Max(100, bounds.MaxX - bounds.MinX);
        int hostH = Math.Max(80, bounds.MaxY - bounds.MinY);

        // Determine width/height
        int w = comp.Width;
        int h = comp.Height;

        if (comp.Anchor is TemplateAnchor.HeaderBar or TemplateAnchor.FooterBar)
        {
            if (w <= 0) w = Math.Max(40, hostW - Math.Abs(comp.OffsetX) * 2);
            if (h <= 0) h = 28;
        }
        else if (comp.Anchor == TemplateAnchor.WrapFrame)
        {
            if (w <= 0) w = hostW + Math.Abs(comp.OffsetX) * 2;
            if (h <= 0) h = hostH + Math.Abs(comp.OffsetY) * 2;
        }
        else
        {
            int artId = comp.Kind == TemplateAddedElementKind.Button ? comp.NormalId : comp.GumpId;
            if ((w <= 0 || h <= 0) && artId > 0 && getAssetDimensions is not null)
            {
                var dims = getAssetDimensions(artId);
                if (dims is { Width: > 0, Height: > 0 })
                {
                    if (w <= 0) w = dims.Value.Width;
                    if (h <= 0) h = dims.Value.Height;
                }
            }
            if (w <= 0) w = comp.Kind == TemplateAddedElementKind.Label ? Math.Max(60, comp.Text.Length * 7) : 32;
            if (h <= 0) h = comp.Kind == TemplateAddedElementKind.Label ? 20 : 24;
        }

        // Compute anchored X, Y
        int x, y;
        switch (comp.Anchor)
        {
            case TemplateAnchor.TopLeft:
                x = bounds.MinX + comp.OffsetX;
                y = bounds.MinY + comp.OffsetY;
                break;
            case TemplateAnchor.TopCenter:
                x = bounds.MinX + (hostW - w) / 2 + comp.OffsetX;
                y = bounds.MinY + comp.OffsetY;
                break;
            case TemplateAnchor.TopRight:
                x = bounds.MaxX + comp.OffsetX;
                y = bounds.MinY + comp.OffsetY;
                break;
            case TemplateAnchor.BottomLeft:
                x = bounds.MinX + comp.OffsetX;
                y = bounds.MaxY + comp.OffsetY;
                break;
            case TemplateAnchor.BottomCenter:
                x = bounds.MinX + (hostW - w) / 2 + comp.OffsetX;
                y = bounds.MaxY + comp.OffsetY;
                break;
            case TemplateAnchor.BottomRight:
                x = bounds.MaxX + comp.OffsetX;
                y = bounds.MaxY + comp.OffsetY;
                break;
            case TemplateAnchor.HeaderBar:
                x = bounds.MinX + comp.OffsetX;
                y = bounds.MinY + comp.OffsetY;
                break;
            case TemplateAnchor.FooterBar:
                x = bounds.MinX + comp.OffsetX;
                y = bounds.MaxY + comp.OffsetY;
                break;
            case TemplateAnchor.WrapFrame:
                x = Math.Max(0, bounds.MinX + comp.OffsetX);
                y = Math.Max(0, bounds.MinY + comp.OffsetY);
                break;
            default: // Absolute
                x = comp.OffsetX;
                y = comp.OffsetY;
                break;
        }

        x = Math.Max(0, x);
        y = Math.Max(0, y);

        string resolvedText = (comp.Text ?? string.Empty)
            .Replace("{ClassName}", doc.GumpClassName, StringComparison.OrdinalIgnoreCase)
            .Replace("{Title}", doc.Name, StringComparison.OrdinalIgnoreCase);

        GumpElement el = comp.Kind switch
        {
            TemplateAddedElementKind.Background => new GumpBackground { GumpId = comp.GumpId },
            TemplateAddedElementKind.Image => new GumpImage { GumpId = comp.GumpId, Hue = comp.Hue },
            TemplateAddedElementKind.ImageTiled => new GumpImageTiled { GumpId = comp.GumpId },
            TemplateAddedElementKind.AlphaRegion => new GumpAlphaRegion(),
            TemplateAddedElementKind.Label => new GumpLabel { Text = resolvedText, Hue = comp.Hue },
            TemplateAddedElementKind.Html => new GumpHtml { Text = resolvedText, HasBackground = comp.HasBackground, HasScrollbar = comp.HasScrollbar },
            TemplateAddedElementKind.Button => CreateInjectedButton(comp, usedButtonIds, existingInjected as GumpButton),
            _ => new GumpImage { GumpId = comp.GumpId }
        };

        el.Name = comp.Name;
        el.X = x;
        el.Y = y;
        el.Width = w;
        el.Height = h;
        el.Page = pageNumber;
        el.TemplateInfo = new ElementTemplateProvenance
        {
            TemplateId = templateId,
            ComponentId = comp.ComponentId,
            MatchedRole = $"Added:{comp.ComponentId}"
        };

        return el;
    }

    private static GumpButton CreateInjectedButton(
        TemplateAddedComponent comp,
        HashSet<int> usedButtonIds,
        GumpButton? existingButton)
    {
        int buttonId;
        if (comp.ButtonType == GumpButtonType.Page)
        {
            buttonId = comp.PreferredButtonId;
        }
        else if (existingButton is not null)
        {
            buttonId = existingButton.ButtonId;
        }
        else if (comp.PreferredButtonId == 0 && !usedButtonIds.Contains(0))
        {
            buttonId = 0;
            usedButtonIds.Add(0);
        }
        else
        {
            buttonId = Math.Max(1, comp.PreferredButtonId);
            while (usedButtonIds.Contains(buttonId))
                buttonId++;
            usedButtonIds.Add(buttonId);
        }

        return new GumpButton
        {
            NormalId = comp.NormalId,
            PressedId = comp.PressedId > 0 ? comp.PressedId : comp.NormalId + 1,
            ButtonId = buttonId,
            ButtonType = comp.ButtonType,
            Param = comp.Param
        };
    }

    private static TemplateChangeItem? CreateUpdateInjectedChange(
        GumpElement existing,
        GumpElement desired,
        TemplateAddedComponent comp)
    {
        var item = new TemplateChangeItem
        {
            Category = string.IsNullOrWhiteSpace(comp.Category) ? "Added Components" : comp.Category,
            Kind = TemplateChangeKind.UpdateInjectedElement,
            TargetElementId = existing.Id,
            PageNumber = existing.Page,
            MatchedRole = $"Added:{comp.ComponentId}",
            SourceComponent = comp.Clone(),
            SourceProvenance = existing.SourceInfo?.Clone()
        };

        void Diff<T>(string prop, T oldVal, T newVal)
        {
            if (!EqualityComparer<T>.Default.Equals(oldVal, newVal))
            {
                item.OriginalValues[prop] = oldVal;
                item.PropertyChanges[prop] = newVal;
            }
        }

        Diff("X", existing.X, desired.X);
        Diff("Y", existing.Y, desired.Y);
        Diff("Width", existing.Width, desired.Width);
        Diff("Height", existing.Height, desired.Height);

        switch (existing, desired)
        {
            case (GumpBackground a, GumpBackground b):
                Diff("GumpId", a.GumpId, b.GumpId);
                break;
            case (GumpImage a, GumpImage b):
                Diff("GumpId", a.GumpId, b.GumpId);
                Diff("Hue", a.Hue, b.Hue);
                break;
            case (GumpImageTiled a, GumpImageTiled b):
                Diff("GumpId", a.GumpId, b.GumpId);
                break;
            case (GumpButton a, GumpButton b):
                Diff("NormalId", a.NormalId, b.NormalId);
                Diff("PressedId", a.PressedId, b.PressedId);
                break;
            case (GumpLabel a, GumpLabel b):
                Diff("Text", a.Text, b.Text);
                Diff("Hue", a.Hue, b.Hue);
                break;
            case (GumpHtml a, GumpHtml b):
                Diff("Text", a.Text, b.Text);
                Diff("HasBackground", a.HasBackground, b.HasBackground);
                Diff("HasScrollbar", a.HasScrollbar, b.HasScrollbar);
                break;
        }

        if (item.PropertyChanges.Count == 0) return null;

        return FinalizeDisplay(item, $"↻ Update {comp.Name} (already injected)", FormatPropertyChanges(item));
    }

    private static void ApplyFrameExpansionToDocument(GumpDocument doc, TemplateChangeItem expansion)
    {
        int expTop = GetIntObj(expansion.PropertyChanges, "ExpandTop");
        int expBottom = GetIntObj(expansion.PropertyChanges, "ExpandBottom");
        int expLeft = GetIntObj(expansion.PropertyChanges, "ExpandLeft");
        int expRight = GetIntObj(expansion.PropertyChanges, "ExpandRight");
        bool shift = GetBoolObj(expansion.PropertyChanges, "ShiftExisting");

        var primaryBg = expansion.TargetElementId.HasValue
            ? doc.GetAllElements().FirstOrDefault(e => e.Id == expansion.TargetElementId.Value)
            : FindPrimaryBackground(doc);

        if (primaryBg is not null)
        {
            primaryBg.Width += expLeft + expRight;
            primaryBg.Height += expTop + expBottom;
        }

        if (shift && (expLeft > 0 || expTop > 0))
        {
            foreach (var el in doc.GetAllElements())
            {
                if (el == primaryBg) continue;
                el.X += expLeft;
                el.Y += expTop;
            }
        }
    }

    private static void ApplyDocumentFlagChange(GumpDocument doc, TemplateChangeItem change)
    {
        foreach (var (key, val) in change.PropertyChanges)
        {
            if (val is not bool b) continue;
            switch (key)
            {
                case "IsClosable": doc.IsClosable = b; break;
                case "IsDisposable": doc.IsDisposable = b; break;
                case "IsDraggable": doc.IsDraggable = b; break;
                case "IsResizable": doc.IsResizable = b; break;
            }
        }
    }

    private static void AddDocumentFlagCommand(List<IEditCommand> commands, GumpDocument doc, TemplateChangeItem change)
    {
        foreach (var (key, val) in change.PropertyChanges)
        {
            if (val is not bool b) continue;
            switch (key)
            {
                case "IsClosable":
                    commands.Add(new ChangePropertyCommand<bool>(v => doc.IsClosable = v, doc.IsClosable, b, "Set Closable"));
                    break;
                case "IsDisposable":
                    commands.Add(new ChangePropertyCommand<bool>(v => doc.IsDisposable = v, doc.IsDisposable, b, "Set Disposable"));
                    break;
                case "IsDraggable":
                    commands.Add(new ChangePropertyCommand<bool>(v => doc.IsDraggable = v, doc.IsDraggable, b, "Set Draggable"));
                    break;
                case "IsResizable":
                    commands.Add(new ChangePropertyCommand<bool>(v => doc.IsResizable = v, doc.IsResizable, b, "Set Resizable"));
                    break;
            }
        }
    }

    private static void ApplyPropertyChangesToElement(GumpElement el, Dictionary<string, object?> changes)
    {
        foreach (var (key, val) in changes)
        {
            switch (key)
            {
                case "X" when val is int x: el.X = x; break;
                case "Y" when val is int y: el.Y = y; break;
                case "Width" when val is int w: el.Width = w; break;
                case "Height" when val is int h: el.Height = h; break;
                case "GumpId" when val is int gid:
                    if (el is GumpBackground bg) bg.GumpId = gid;
                    else if (el is GumpImage img) img.GumpId = gid;
                    else if (el is GumpImageTiled t) t.GumpId = gid;
                    break;
                case "NormalId" when val is int nid && el is GumpButton btn: btn.NormalId = nid; break;
                case "PressedId" when val is int pid && el is GumpButton btn2: btn2.PressedId = pid; break;
                case "InactiveId" when val is int iid:
                    if (el is GumpCheck chk) chk.InactiveId = iid;
                    else if (el is GumpRadio rad) rad.InactiveId = iid;
                    break;
                case "ActiveId" when val is int aid:
                    if (el is GumpCheck chk2) chk2.ActiveId = aid;
                    else if (el is GumpRadio rad2) rad2.ActiveId = aid;
                    break;
                case "Hue" when val is int hue:
                    if (el is GumpImage imgH) imgH.Hue = hue;
                    else if (el is GumpLabel lbl) lbl.Hue = hue;
                    else if (el is GumpLabelCropped lc) lc.Hue = hue;
                    else if (el is GumpTextEntry te) te.Hue = hue;
                    break;
                case "Text" when val is string text:
                    if (el is GumpLabel lblT) lblT.Text = text;
                    else if (el is GumpLabelCropped lcT) lcT.Text = text;
                    else if (el is GumpHtml htmlT) htmlT.Text = text;
                    break;
                case "HasBackground" when val is bool hb && el is GumpHtml htmlB: htmlB.HasBackground = hb; break;
                case "HasScrollbar" when val is bool hs && el is GumpHtml htmlS: htmlS.HasScrollbar = hs; break;
            }
        }
    }

    private static void AddElementPropertyCommands(
        List<IEditCommand> commands,
        GumpElement el,
        Dictionary<string, object?> changes,
        string templateId,
        string? matchedRole)
    {
        foreach (var (key, val) in changes)
        {
            switch (key)
            {
                case "X" when val is int x:
                    commands.Add(new ChangePropertyCommand<int>(v => el.X = v, el.X, x, $"Set {el.Name}.X"));
                    break;
                case "Y" when val is int y:
                    commands.Add(new ChangePropertyCommand<int>(v => el.Y = v, el.Y, y, $"Set {el.Name}.Y"));
                    break;
                case "Width" when val is int w:
                    commands.Add(new ChangePropertyCommand<int>(v => el.Width = v, el.Width, w, $"Set {el.Name}.Width"));
                    break;
                case "Height" when val is int h:
                    commands.Add(new ChangePropertyCommand<int>(v => el.Height = v, el.Height, h, $"Set {el.Name}.Height"));
                    break;
                case "GumpId" when val is int gid:
                    if (el is GumpBackground bg)
                        commands.Add(new ChangePropertyCommand<int>(v => bg.GumpId = v, bg.GumpId, gid, $"Set {el.Name}.GumpId"));
                    else if (el is GumpImage img)
                        commands.Add(new ChangePropertyCommand<int>(v => img.GumpId = v, img.GumpId, gid, $"Set {el.Name}.GumpId"));
                    else if (el is GumpImageTiled t)
                        commands.Add(new ChangePropertyCommand<int>(v => t.GumpId = v, t.GumpId, gid, $"Set {el.Name}.GumpId"));
                    break;
                case "NormalId" when val is int nid && el is GumpButton btn:
                    commands.Add(new ChangePropertyCommand<int>(v => btn.NormalId = v, btn.NormalId, nid, $"Set {el.Name}.NormalId"));
                    break;
                case "PressedId" when val is int pid && el is GumpButton btn2:
                    commands.Add(new ChangePropertyCommand<int>(v => btn2.PressedId = v, btn2.PressedId, pid, $"Set {el.Name}.PressedId"));
                    break;
                case "InactiveId" when val is int iid:
                    if (el is GumpCheck chk)
                        commands.Add(new ChangePropertyCommand<int>(v => chk.InactiveId = v, chk.InactiveId, iid, $"Set {el.Name}.InactiveId"));
                    else if (el is GumpRadio rad)
                        commands.Add(new ChangePropertyCommand<int>(v => rad.InactiveId = v, rad.InactiveId, iid, $"Set {el.Name}.InactiveId"));
                    break;
                case "ActiveId" when val is int aid:
                    if (el is GumpCheck chk2)
                        commands.Add(new ChangePropertyCommand<int>(v => chk2.ActiveId = v, chk2.ActiveId, aid, $"Set {el.Name}.ActiveId"));
                    else if (el is GumpRadio rad2)
                        commands.Add(new ChangePropertyCommand<int>(v => rad2.ActiveId = v, rad2.ActiveId, aid, $"Set {el.Name}.ActiveId"));
                    break;
                case "Hue" when val is int hue:
                    if (el is GumpImage imgH)
                        commands.Add(new ChangePropertyCommand<int>(v => imgH.Hue = v, imgH.Hue, hue, $"Set {el.Name}.Hue"));
                    else if (el is GumpLabel lbl)
                        commands.Add(new ChangePropertyCommand<int>(v => lbl.Hue = v, lbl.Hue, hue, $"Set {el.Name}.Hue"));
                    else if (el is GumpLabelCropped lc)
                        commands.Add(new ChangePropertyCommand<int>(v => lc.Hue = v, lc.Hue, hue, $"Set {el.Name}.Hue"));
                    else if (el is GumpTextEntry te)
                        commands.Add(new ChangePropertyCommand<int>(v => te.Hue = v, te.Hue, hue, $"Set {el.Name}.Hue"));
                    break;
                case "Text" when val is string text:
                    if (el is GumpLabel lblT)
                        commands.Add(new ChangePropertyCommand<string>(v => lblT.Text = v, lblT.Text, text, $"Set {el.Name}.Text"));
                    else if (el is GumpLabelCropped lcT)
                        commands.Add(new ChangePropertyCommand<string>(v => lcT.Text = v, lcT.Text, text, $"Set {el.Name}.Text"));
                    else if (el is GumpHtml htmlT)
                        commands.Add(new ChangePropertyCommand<string>(v => htmlT.Text = v, htmlT.Text, text, $"Set {el.Name}.Text"));
                    break;
                case "HasBackground" when val is bool hb && el is GumpHtml htmlB:
                    commands.Add(new ChangePropertyCommand<bool>(v => htmlB.HasBackground = v, htmlB.HasBackground, hb, $"Set {el.Name}.HasBackground"));
                    break;
                case "HasScrollbar" when val is bool hs && el is GumpHtml htmlS:
                    commands.Add(new ChangePropertyCommand<bool>(v => htmlS.HasScrollbar = v, htmlS.HasScrollbar, hs, $"Set {el.Name}.HasScrollbar"));
                    break;
            }
        }

        var oldInfo = el.TemplateInfo?.Clone();
        var newInfo = new ElementTemplateProvenance
        {
            TemplateId = templateId,
            ComponentId = oldInfo?.ComponentId,
            MatchedRole = matchedRole
        };
        commands.Add(new ChangePropertyCommand<ElementTemplateProvenance?>(
            v => el.TemplateInfo = v, oldInfo, newInfo, $"Update {el.Name} template provenance"));
    }

    private static List<TemplateOverlapWarning> DetectOverlaps(
        GumpDocument doc,
        HashSet<Guid> modifiedIds,
        HashSet<Guid> addedIds)
    {
        var overlaps = new List<TemplateOverlapWarning>();
        var touched = new HashSet<Guid>(modifiedIds);
        touched.UnionWith(addedIds);
        if (touched.Count == 0) return overlaps;

        static bool IsForegroundControl(GumpElement e) =>
            e is GumpButton or GumpCheck or GumpRadio or GumpLabel or GumpLabelCropped or GumpTextEntry;

        var page0Foreground = doc.Pages.FirstOrDefault(p => p.PageNumber == 0)?
            .Elements.SelectMany(GumpDocument.FlattenElement)
            .Where(e => e.IsVisible && IsForegroundControl(e))
            .ToList() ?? [];

        foreach (var page in doc.Pages)
        {
            var fg = page.PageNumber == 0
                ? page0Foreground
                : page0Foreground.Concat(
                    page.Elements.SelectMany(GumpDocument.FlattenElement)
                        .Where(e => e.IsVisible && IsForegroundControl(e))).ToList();

            for (int i = 0; i < fg.Count; i++)
            {
                for (int j = i + 1; j < fg.Count; j++)
                {
                    var a = fg[i];
                    var b = fg[j];
                    if (!touched.Contains(a.Id) && !touched.Contains(b.Id)) continue;
                    if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0) continue;

                    // Shrink intersection test by 2px margin to ignore tight-adjacent UO labels
                    int ax1 = a.X + 2, ay1 = a.Y + 2, ax2 = a.X + a.Width - 2, ay2 = a.Y + a.Height - 2;
                    int bx1 = b.X + 2, by1 = b.Y + 2, bx2 = b.X + b.Width - 2, by2 = b.Y + b.Height - 2;
                    if (ax1 < bx2 && ax2 > bx1 && ay1 < by2 && ay2 > by1)
                    {
                        overlaps.Add(new TemplateOverlapWarning
                        {
                            ElementAId = a.Id,
                            ElementAName = SafeName(a),
                            ElementBId = b.Id,
                            ElementBName = SafeName(b),
                            PageNumber = page.PageNumber
                        });
                    }
                }
            }
        }

        return overlaps;
    }

    private static (int MinX, int MinY, int MaxX, int MaxY) ComputeBounds(List<GumpElement> elements, GumpDocument doc)
    {
        if (elements.Count == 0)
            return (0, 0, Math.Max(300, doc.CanvasWidth), Math.Max(200, doc.CanvasHeight));

        int minX = elements.Min(e => e.X);
        int minY = elements.Min(e => e.Y);
        int maxX = elements.Max(e => e.X + Math.Max(e.Width, 16));
        int maxY = elements.Max(e => e.Y + Math.Max(e.Height, 16));
        return (minX, minY, maxX, maxY);
    }

    private static void FitCanvasToElements(GumpDocument doc)
    {
        var all = doc.GetAllElements().ToList();
        if (all.Count == 0) return;

        int maxR = all.Max(e => e.X + Math.Max(e.Width, 20));
        int maxB = all.Max(e => e.Y + Math.Max(e.Height, 20));
        doc.CanvasWidth = Math.Max(doc.CanvasWidth, maxR + 24);
        doc.CanvasHeight = Math.Max(doc.CanvasHeight, maxB + 24);
    }

    private static void RemoveElementFromDocument(GumpDocument doc, GumpElement target)
    {
        foreach (var page in doc.Pages)
        {
            if (page.Elements.Remove(target)) return;
            foreach (var grp in page.Elements.OfType<GumpGroup>())
            {
                if (RemoveFromGroup(grp, target)) return;
            }
        }
    }

    private static bool RemoveFromGroup(GumpGroup group, GumpElement target)
    {
        if (group.Children.Remove(target)) return true;
        foreach (var child in group.Children.OfType<GumpGroup>())
        {
            if (RemoveFromGroup(child, target)) return true;
        }
        return false;
    }

    public static string RewriteHtmlBaseFontColor(string html, string hexColor)
    {
        string normalized = hexColor.Trim();
        if (!normalized.StartsWith('#'))
            normalized = "#" + normalized;

        if (BaseFontColorRegex().IsMatch(html))
        {
            return BaseFontColorRegex().Replace(html, $"$1{normalized}$2");
        }

        return $"<BASEFONT COLOR={normalized}>{html}</BASEFONT>";
    }

    [GeneratedRegex(@"(<basefont\b[^>]*\bcolor\s*=\s*['""]?)(#?[0-9a-fA-F]{3,6})(['""]?)", RegexOptions.IgnoreCase)]
    private static partial Regex BaseFontColorRegex();

    private static TemplateChangeItem FinalizeDisplay(TemplateChangeItem item, string title, string detail)
    {
        return new TemplateChangeItem
        {
            Id = item.Id,
            Category = item.Category,
            Kind = item.Kind,
            TargetElementId = item.TargetElementId,
            PageNumber = item.PageNumber,
            DisplayTitle = title,
            DetailSummary = detail,
            MatchedRole = item.MatchedRole,
            LoopCallSiteId = item.LoopCallSiteId,
            LoopInstanceCount = item.LoopInstanceCount,
            HasDynamicWarning = item.HasDynamicWarning,
            WarningMessage = item.WarningMessage,
            IsEnabled = item.IsEnabled,
            AddedElementPrototype = item.AddedElementPrototype,
            SourceComponent = item.SourceComponent,
            SourceProvenance = item.SourceProvenance,
            InsertBehindExisting = item.InsertBehindExisting
        }.CopyDictionariesFrom(item);
    }

    private static TemplateChangeItem CopyDictionariesFrom(this TemplateChangeItem dst, TemplateChangeItem src)
    {
        foreach (var kv in src.PropertyChanges) dst.PropertyChanges[kv.Key] = kv.Value;
        foreach (var kv in src.OriginalValues) dst.OriginalValues[kv.Key] = kv.Value;
        return dst;
    }

    private static string FormatPropertyChanges(TemplateChangeItem item)
    {
        var parts = new List<string>();
        foreach (var (k, v) in item.PropertyChanges)
        {
            string oldStr = item.OriginalValues.TryGetValue(k, out var ov) ? ov?.ToString() ?? "" : "";
            parts.Add(string.IsNullOrEmpty(oldStr) ? $"{k}={v}" : $"{k}: {oldStr} → {v}");
        }
        return string.Join(", ", parts);
    }

    private static string DescribeInjectedElement(GumpElement el, TemplateAddedComponent comp) => el switch
    {
        GumpButton btn => $"AddButton({btn.X}, {btn.Y}, 0x{btn.NormalId:X}, 0x{btn.PressedId:X}, id={btn.ButtonId}, {btn.ButtonType}) [{comp.Anchor}]",
        GumpBackground bg => $"AddBackground({bg.X}, {bg.Y}, {bg.Width}, {bg.Height}, 0x{bg.GumpId:X}) [{comp.Anchor}]",
        GumpImageTiled t => $"AddImageTiled({t.X}, {t.Y}, {t.Width}, {t.Height}, 0x{t.GumpId:X}) [{comp.Anchor}]",
        GumpImage img => $"AddImage({img.X}, {img.Y}, 0x{img.GumpId:X}) [{comp.Anchor}]",
        GumpLabel lbl => $"AddLabel({lbl.X}, {lbl.Y}, {lbl.Hue}, \"{lbl.Text}\") [{comp.Anchor}]",
        GumpHtml html => $"AddHtml({html.X}, {html.Y}, {html.Width}, {html.Height}) [{comp.Anchor}]",
        _ => $"{el.ElementType} at ({el.X}, {el.Y}) [{comp.Anchor}]"
    };

    private static string SafeName(GumpElement el) =>
        string.IsNullOrWhiteSpace(el.Name) ? el.ElementType : el.Name;

    private static int GetIntObj(Dictionary<string, object?> dict, string key) =>
        dict.TryGetValue(key, out var v) && v is int i ? i : 0;

    private static bool GetBoolObj(Dictionary<string, object?> dict, string key) =>
        dict.TryGetValue(key, out var v) && v is bool b && b;
}
