using System.Text.Json.Serialization;

namespace GumpForge.Core.Models;

/// <summary>
/// Semantic UI role for a gump button when applying a style template.
/// </summary>
public enum TemplateButtonRole
{
    Close,
    PrimaryAction,
    PrevPage,
    NextPage,
    Tab,
    SmallAction
}

/// <summary>
/// Policy for handling GumpAlphaRegion overlays when applying a template.
/// </summary>
public enum TemplateAlphaPolicy
{
    Keep,
    EnsurePresent,
    Remove
}

/// <summary>
/// Anchor position for structural components injected by a template.
/// </summary>
public enum TemplateAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    HeaderBar,
    FooterBar,
    WrapFrame,
    Absolute
}

/// <summary>
/// Which page(s) a template-injected structural component targets.
/// </summary>
public enum TemplateTargetPageScope
{
    Page0,
    AllContentPages,
    FirstContentPage,
    SpecificPage
}

/// <summary>
/// How to align fixed-size elements (buttons, checks, radios, icons) when a template swaps them for art with different dimensions.
/// </summary>
public enum TemplateSwapAlignment
{
    PreserveCenter,
    PreserveTopLeft
}

/// <summary>
/// Element kind for a structural component added by a template.
/// </summary>
public enum TemplateAddedElementKind
{
    Background,
    Image,
    ImageTiled,
    AlphaRegion,
    Button,
    Label,
    Html
}

/// <summary>
/// Normal + Pressed gump art ID pair for buttons.
/// </summary>
public class ButtonArtPair
{
    public int NormalId { get; set; }
    public int PressedId { get; set; }

    public ButtonArtPair() { }
    public ButtonArtPair(int normalId, int pressedId)
    {
        NormalId = normalId;
        PressedId = pressedId;
    }

    public ButtonArtPair Clone() => new(NormalId, PressedId);
}

/// <summary>
/// Inactive + Active gump art ID pair for checkboxes and radio buttons.
/// </summary>
public class ToggleArtPair
{
    public int InactiveId { get; set; }
    public int ActiveId { get; set; }

    public ToggleArtPair() { }
    public ToggleArtPair(int inactiveId, int activeId)
    {
        InactiveId = inactiveId;
        ActiveId = activeId;
    }

    public ToggleArtPair Clone() => new(InactiveId, ActiveId);
}

/// <summary>
/// Explicit exact-ID remap override evaluated before semantic role heuristics.
/// </summary>
public class GumpIdRemapRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Target element kind filter: "Any", "Background", "Image", "ImageTiled", "Button", "Check", "Radio".
    /// </summary>
    public string ElementKind { get; set; } = "Any";

    public int SourceId { get; set; }
    public int? SourceSecondaryId { get; set; }
    public int TargetId { get; set; }
    public int? TargetSecondaryId { get; set; }
    public int? TargetHue { get; set; }

    public GumpIdRemapRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        ElementKind = ElementKind,
        SourceId = SourceId,
        SourceSecondaryId = SourceSecondaryId,
        TargetId = TargetId,
        TargetSecondaryId = TargetSecondaryId,
        TargetHue = TargetHue
    };
}

/// <summary>
/// Visual component slots for restyling existing gump elements.
/// Any null property is left untouched by the template.
/// </summary>
public class TemplateStyleSlots
{
    // Backgrounds & Surfaces
    public int? PrimaryBackgroundId { get; set; }
    public int? SecondaryBackgroundId { get; set; }
    public int? InnerPanelTiledId { get; set; }
    public int? BorderTiledId { get; set; }
    public int? DividerImageId { get; set; }
    public TemplateAlphaPolicy? AlphaRegionPolicy { get; set; }

    // Semantic Button Pairs
    public ButtonArtPair? CloseButton { get; set; }
    public ButtonArtPair? PrimaryActionButton { get; set; }
    public ButtonArtPair? PrevPageButton { get; set; }
    public ButtonArtPair? NextPageButton { get; set; }
    public ButtonArtPair? TabButton { get; set; }
    public ButtonArtPair? SmallActionButton { get; set; }

    // Checkboxes & Radios
    public ToggleArtPair? Checkbox { get; set; }
    public ToggleArtPair? RadioButton { get; set; }

    // Typography & Colors
    public int? TitleLabelHue { get; set; }
    public int? BodyLabelHue { get; set; }
    public int? AccentLabelHue { get; set; }
    public int? TextEntryHue { get; set; }
    public string? HtmlTextColorHex { get; set; }
    public bool? HtmlHasBackground { get; set; }
    public bool? HtmlHasScrollbar { get; set; }

    // Optional Gump Behavior Flag Overrides
    public bool? IsClosable { get; set; }
    public bool? IsDisposable { get; set; }
    public bool? IsDraggable { get; set; }
    public bool? IsResizable { get; set; }

    public ButtonArtPair? GetButtonPair(TemplateButtonRole role) => role switch
    {
        TemplateButtonRole.Close => CloseButton,
        TemplateButtonRole.PrimaryAction => PrimaryActionButton,
        TemplateButtonRole.PrevPage => PrevPageButton,
        TemplateButtonRole.NextPage => NextPageButton,
        TemplateButtonRole.Tab => TabButton,
        TemplateButtonRole.SmallAction => SmallActionButton,
        _ => null
    };

    public TemplateStyleSlots Clone() => new()
    {
        PrimaryBackgroundId = PrimaryBackgroundId,
        SecondaryBackgroundId = SecondaryBackgroundId,
        InnerPanelTiledId = InnerPanelTiledId,
        BorderTiledId = BorderTiledId,
        DividerImageId = DividerImageId,
        AlphaRegionPolicy = AlphaRegionPolicy,
        CloseButton = CloseButton?.Clone(),
        PrimaryActionButton = PrimaryActionButton?.Clone(),
        PrevPageButton = PrevPageButton?.Clone(),
        NextPageButton = NextPageButton?.Clone(),
        TabButton = TabButton?.Clone(),
        SmallActionButton = SmallActionButton?.Clone(),
        Checkbox = Checkbox?.Clone(),
        RadioButton = RadioButton?.Clone(),
        TitleLabelHue = TitleLabelHue,
        BodyLabelHue = BodyLabelHue,
        AccentLabelHue = AccentLabelHue,
        TextEntryHue = TextEntryHue,
        HtmlTextColorHex = HtmlTextColorHex,
        HtmlHasBackground = HtmlHasBackground,
        HtmlHasScrollbar = HtmlHasScrollbar,
        IsClosable = IsClosable,
        IsDisposable = IsDisposable,
        IsDraggable = IsDraggable,
        IsResizable = IsResizable
    };

    /// <summary>
    /// Merges child slot overrides on top of parent slots.
    /// </summary>
    public static TemplateStyleSlots Merge(TemplateStyleSlots parent, TemplateStyleSlots child) => new()
    {
        PrimaryBackgroundId = child.PrimaryBackgroundId ?? parent.PrimaryBackgroundId,
        SecondaryBackgroundId = child.SecondaryBackgroundId ?? parent.SecondaryBackgroundId,
        InnerPanelTiledId = child.InnerPanelTiledId ?? parent.InnerPanelTiledId,
        BorderTiledId = child.BorderTiledId ?? parent.BorderTiledId,
        DividerImageId = child.DividerImageId ?? parent.DividerImageId,
        AlphaRegionPolicy = child.AlphaRegionPolicy ?? parent.AlphaRegionPolicy,
        CloseButton = (child.CloseButton ?? parent.CloseButton)?.Clone(),
        PrimaryActionButton = (child.PrimaryActionButton ?? parent.PrimaryActionButton)?.Clone(),
        PrevPageButton = (child.PrevPageButton ?? parent.PrevPageButton)?.Clone(),
        NextPageButton = (child.NextPageButton ?? parent.NextPageButton)?.Clone(),
        TabButton = (child.TabButton ?? parent.TabButton)?.Clone(),
        SmallActionButton = (child.SmallActionButton ?? parent.SmallActionButton)?.Clone(),
        Checkbox = (child.Checkbox ?? parent.Checkbox)?.Clone(),
        RadioButton = (child.RadioButton ?? parent.RadioButton)?.Clone(),
        TitleLabelHue = child.TitleLabelHue ?? parent.TitleLabelHue,
        BodyLabelHue = child.BodyLabelHue ?? parent.BodyLabelHue,
        AccentLabelHue = child.AccentLabelHue ?? parent.AccentLabelHue,
        TextEntryHue = child.TextEntryHue ?? parent.TextEntryHue,
        HtmlTextColorHex = !string.IsNullOrWhiteSpace(child.HtmlTextColorHex) ? child.HtmlTextColorHex : parent.HtmlTextColorHex,
        HtmlHasBackground = child.HtmlHasBackground ?? parent.HtmlHasBackground,
        HtmlHasScrollbar = child.HtmlHasScrollbar ?? parent.HtmlHasScrollbar,
        IsClosable = child.IsClosable ?? parent.IsClosable,
        IsDisposable = child.IsDisposable ?? parent.IsDisposable,
        IsDraggable = child.IsDraggable ?? parent.IsDraggable,
        IsResizable = child.IsResizable ?? parent.IsResizable
    };
}

/// <summary>
/// A structural element (header, footer, outer border, close button, custom action button, graphic)
/// that a template injects into target gumps using bounding-box anchoring.
/// </summary>
public class TemplateAddedComponent
{
    public string ComponentId { get; set; } = $"part-{Guid.NewGuid().ToString("N")[..6]}";
    public string Name { get; set; } = "New Component";
    public string Category { get; set; } = "Added Components";
    public TemplateAddedElementKind Kind { get; set; } = TemplateAddedElementKind.Button;
    public TemplateAnchor Anchor { get; set; } = TemplateAnchor.TopRight;
    public TemplateTargetPageScope PageScope { get; set; } = TemplateTargetPageScope.Page0;
    public int SpecificPageNumber { get; set; } = 1;

    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool InsertBehindExisting { get; set; }

    // Element-type payload
    public int GumpId { get; set; }
    public int Hue { get; set; }
    public int NormalId { get; set; }
    public int PressedId { get; set; }
    public int PreferredButtonId { get; set; }
    public GumpButtonType ButtonType { get; set; } = GumpButtonType.Reply;
    public int Param { get; set; }
    public string Text { get; set; } = string.Empty;
    public bool HasBackground { get; set; }
    public bool HasScrollbar { get; set; }

    /// <summary>
    /// Optional C# statement(s) inserted inside the case block of OnResponse when patching a .cs file.
    /// </summary>
    public string OnResponseSnippet { get; set; } = string.Empty;

    public TemplateAddedComponent Clone() => new()
    {
        ComponentId = ComponentId,
        Name = Name,
        Category = Category,
        Kind = Kind,
        Anchor = Anchor,
        PageScope = PageScope,
        SpecificPageNumber = SpecificPageNumber,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        Width = Width,
        Height = Height,
        InsertBehindExisting = InsertBehindExisting,
        GumpId = GumpId,
        Hue = Hue,
        NormalId = NormalId,
        PressedId = PressedId,
        PreferredButtonId = PreferredButtonId,
        ButtonType = ButtonType,
        Param = Param,
        Text = Text,
        HasBackground = HasBackground,
        HasScrollbar = HasScrollbar,
        OnResponseSnippet = OnResponseSnippet
    };
}

/// <summary>
/// Layout, sizing, padding, and code-patching behavior for a template.
/// </summary>
public class TemplateLayoutOptions
{
    public TemplateSwapAlignment? SwapAlignment { get; set; }
    public int ExpandTop { get; set; }
    public int ExpandBottom { get; set; }
    public int ExpandLeft { get; set; }
    public int ExpandRight { get; set; }
    public bool? ShiftExistingContentForExpansion { get; set; }
    public bool? EmitCSharpMarkerComments { get; set; }

    [JsonIgnore]
    public TemplateSwapAlignment EffectiveSwapAlignment => SwapAlignment ?? TemplateSwapAlignment.PreserveCenter;

    [JsonIgnore]
    public bool EffectiveShiftExistingContent => ShiftExistingContentForExpansion ?? true;

    [JsonIgnore]
    public bool EffectiveEmitCSharpMarkerComments => EmitCSharpMarkerComments ?? true;

    public TemplateLayoutOptions Clone() => new()
    {
        SwapAlignment = SwapAlignment,
        ExpandTop = ExpandTop,
        ExpandBottom = ExpandBottom,
        ExpandLeft = ExpandLeft,
        ExpandRight = ExpandRight,
        ShiftExistingContentForExpansion = ShiftExistingContentForExpansion,
        EmitCSharpMarkerComments = EmitCSharpMarkerComments
    };

    public static TemplateLayoutOptions Merge(TemplateLayoutOptions parent, TemplateLayoutOptions child) => new()
    {
        SwapAlignment = child.SwapAlignment ?? parent.SwapAlignment,
        ExpandTop = child.ExpandTop != 0 ? child.ExpandTop : parent.ExpandTop,
        ExpandBottom = child.ExpandBottom != 0 ? child.ExpandBottom : parent.ExpandBottom,
        ExpandLeft = child.ExpandLeft != 0 ? child.ExpandLeft : parent.ExpandLeft,
        ExpandRight = child.ExpandRight != 0 ? child.ExpandRight : parent.ExpandRight,
        ShiftExistingContentForExpansion = child.ShiftExistingContentForExpansion ?? parent.ShiftExistingContentForExpansion,
        EmitCSharpMarkerComments = child.EmitCSharpMarkerComments ?? parent.EmitCSharpMarkerComments
    };
}

/// <summary>
/// A unified GumpForge Style + Layout Template.
/// Stored as deterministic .gftemplate JSON files and supports parent theme inheritance.
/// </summary>
public class GumpStyleTemplate
{
    public string Version { get; set; } = "1.0";
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Untitled Template";
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public string? ParentTemplateId { get; set; }
    public DateTime LastModified { get; set; } = DateTime.UtcNow;

    public TemplateStyleSlots Slots { get; set; } = new();
    public List<GumpIdRemapRule> IdRemaps { get; set; } = [];
    public List<TemplateAddedComponent> AddedComponents { get; set; } = [];
    public TemplateLayoutOptions Layout { get; set; } = new();

    /// <summary>Path to the .gftemplate file on disk (not serialized).</summary>
    [JsonIgnore]
    public string? FilePath { get; set; }

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrEmpty(Category) ? Name : $"[{Category}] {Name}";

    public GumpStyleTemplate Clone() => new()
    {
        Version = Version,
        Id = Id,
        Name = Name,
        Description = Description,
        Category = Category,
        ParentTemplateId = ParentTemplateId,
        LastModified = LastModified,
        Slots = Slots.Clone(),
        IdRemaps = IdRemaps.Select(r => r.Clone()).ToList(),
        AddedComponents = AddedComponents.Select(c => c.Clone()).ToList(),
        Layout = Layout.Clone(),
        FilePath = FilePath
    };

    /// <summary>
    /// Resolves parent theme inheritance chain (root → child) safely with cycle protection.
    /// </summary>
    public GumpStyleTemplate ResolveEffective(IReadOnlyDictionary<string, GumpStyleTemplate> allTemplates)
    {
        var chain = new List<GumpStyleTemplate>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        GumpStyleTemplate? current = this;
        while (current is not null && visited.Add(current.Id))
        {
            chain.Add(current);
            if (!string.IsNullOrWhiteSpace(current.ParentTemplateId) &&
                allTemplates.TryGetValue(current.ParentTemplateId, out var parent))
            {
                current = parent;
            }
            else
            {
                break;
            }
        }

        chain.Reverse(); // Root ancestor first, this template last

        var effective = chain[0].Clone();
        for (int i = 1; i < chain.Count; i++)
        {
            var child = chain[i];
            effective.Slots = TemplateStyleSlots.Merge(effective.Slots, child.Slots);
            effective.Layout = TemplateLayoutOptions.Merge(effective.Layout, child.Layout);

            // Merge ID remaps: child overrides parent for same ElementKind + SourceId (+ SourceSecondaryId)
            foreach (var remap in child.IdRemaps)
            {
                int idx = effective.IdRemaps.FindIndex(r =>
                    string.Equals(r.ElementKind, remap.ElementKind, StringComparison.OrdinalIgnoreCase) &&
                    r.SourceId == remap.SourceId &&
                    r.SourceSecondaryId == remap.SourceSecondaryId);
                if (idx >= 0)
                    effective.IdRemaps[idx] = remap.Clone();
                else
                    effective.IdRemaps.Add(remap.Clone());
            }

            // Merge AddedComponents: child overrides parent for same ComponentId
            foreach (var comp in child.AddedComponents)
            {
                int idx = effective.AddedComponents.FindIndex(c =>
                    string.Equals(c.ComponentId, comp.ComponentId, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                    effective.AddedComponents[idx] = comp.Clone();
                else
                    effective.AddedComponents.Add(comp.Clone());
            }
        }

        effective.Id = Id;
        effective.Name = Name;
        effective.Description = Description;
        effective.Category = Category;
        effective.ParentTemplateId = ParentTemplateId;
        effective.FilePath = FilePath;
        return effective;
    }
}

/// <summary>
/// Roslyn AST call-site provenance attached to an element parsed from a server C# script.
/// Enables safe in-place patching without clobbering loops, helpers, or computed expressions.
/// </summary>
public class ElementSourceProvenance
{
    public string SourceFilePath { get; set; } = string.Empty;
    public int LineNumber { get; set; }
    public int SpanStart { get; set; }
    public int SpanLength { get; set; }
    public string MethodName { get; set; } = string.Empty;
    public string CallSiteId { get; set; } = string.Empty;
    public bool IsLoopGenerated { get; set; }
    public bool IsHelperCall { get; set; }
    public bool HasDynamicArtId { get; set; }
    public bool HasDynamicCoords { get; set; }
    public bool HasDynamicHue { get; set; }
    public bool HasDynamicText { get; set; }
    public string? MarkerTemplateId { get; set; }
    public string? MarkerComponentId { get; set; }
    public List<string> RawArguments { get; set; } = [];

    public ElementSourceProvenance Clone() => new()
    {
        SourceFilePath = SourceFilePath,
        LineNumber = LineNumber,
        SpanStart = SpanStart,
        SpanLength = SpanLength,
        MethodName = MethodName,
        CallSiteId = CallSiteId,
        IsLoopGenerated = IsLoopGenerated,
        IsHelperCall = IsHelperCall,
        HasDynamicArtId = HasDynamicArtId,
        HasDynamicCoords = HasDynamicCoords,
        HasDynamicHue = HasDynamicHue,
        HasDynamicText = HasDynamicText,
        MarkerTemplateId = MarkerTemplateId,
        MarkerComponentId = MarkerComponentId,
        RawArguments = [.. RawArguments]
    };
}

/// <summary>
/// Template provenance persisted with an element so re-applying an updated template
/// updates previously injected components cleanly instead of duplicating them.
/// </summary>
public class ElementTemplateProvenance
{
    public string TemplateId { get; set; } = string.Empty;
    public string? ComponentId { get; set; }
    public string? MatchedRole { get; set; }

    public ElementTemplateProvenance Clone() => new()
    {
        TemplateId = TemplateId,
        ComponentId = ComponentId,
        MatchedRole = MatchedRole
    };
}
