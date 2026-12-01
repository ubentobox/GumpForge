using System.Text.RegularExpressions;
using GumpForge.Core.Models;
using GumpForge.Core.Serialization;

namespace GumpForge.Core.Services;

/// <summary>
/// Extracts a reusable GumpStyleTemplate from an existing GumpDocument, converts selected elements
/// into anchored TemplateAddedComponents, and generates live sample / starter GumpDocuments from a template.
/// </summary>
public static partial class TemplateExtractor
{
    /// <summary>
    /// Samples visual style slots (backgrounds, tiled panels, buttons by role, checks/radios, hues, flags)
    /// from an existing GumpDocument to bootstrap a new template.
    /// </summary>
    public static GumpStyleTemplate ExtractFromDocument(GumpDocument doc, string name, string category = "Custom")
    {
        var all = doc.GetAllElements().ToList();
        var primaryBg = TemplateEngine.FindPrimaryBackground(doc);
        var hostBounds = all.Count > 0
            ? (all.Min(e => e.X), all.Min(e => e.Y), all.Max(e => e.X + Math.Max(e.Width, 16)), all.Max(e => e.Y + Math.Max(e.Height, 16)))
            : (0, 0, doc.CanvasWidth, doc.CanvasHeight);

        var slots = new TemplateStyleSlots
        {
            IsClosable = doc.IsClosable,
            IsDisposable = doc.IsDisposable,
            IsDraggable = doc.IsDraggable,
            IsResizable = doc.IsResizable
        };

        // Primary & Secondary backgrounds
        var backgrounds = all.OfType<GumpBackground>().OrderByDescending(b => b.Width * b.Height).ToList();
        if (backgrounds.Count > 0)
            slots.PrimaryBackgroundId = backgrounds[0].GumpId;
        if (backgrounds.Count > 1)
            slots.SecondaryBackgroundId = backgrounds.FirstOrDefault(b => b.GumpId != backgrounds[0].GumpId)?.GumpId;

        // Tiled inner panel & border
        var tiled = all.OfType<GumpImageTiled>().ToList();
        var innerPanel = tiled.Where(t => t.Width > 12 && t.Height > 12)
            .OrderByDescending(t => t.Width * t.Height).FirstOrDefault();
        if (innerPanel is not null)
            slots.InnerPanelTiledId = innerPanel.GumpId;

        var borderTiled = tiled.FirstOrDefault(t => t.Width <= 12 || t.Height <= 12);
        if (borderTiled is not null)
            slots.BorderTiledId = borderTiled.GumpId;

        // Alpha policy
        if (all.OfType<GumpAlphaRegion>().Any())
            slots.AlphaRegionPolicy = TemplateAlphaPolicy.EnsurePresent;

        // Buttons grouped by heuristic role (pick most frequent pair per role)
        var pageLabels = all.OfType<GumpLabel>().ToList();
        var buttonsByRole = all.OfType<GumpButton>()
            .GroupBy(b => TemplateEngine.ClassifyButtonRole(b, pageLabels, hostBounds));

        foreach (var grp in buttonsByRole)
        {
            var topPair = grp.GroupBy(b => (b.NormalId, b.PressedId))
                .OrderByDescending(g => g.Count())
                .First().Key;
            var artPair = new ButtonArtPair(topPair.NormalId, topPair.PressedId);

            switch (grp.Key)
            {
                case TemplateButtonRole.Close: slots.CloseButton = artPair; break;
                case TemplateButtonRole.PrimaryAction: slots.PrimaryActionButton = artPair; break;
                case TemplateButtonRole.PrevPage: slots.PrevPageButton = artPair; break;
                case TemplateButtonRole.NextPage: slots.NextPageButton = artPair; break;
                case TemplateButtonRole.Tab: slots.TabButton = artPair; break;
                case TemplateButtonRole.SmallAction: slots.SmallActionButton = artPair; break;
            }
        }

        // Checkbox & Radio
        var firstCheck = all.OfType<GumpCheck>().FirstOrDefault();
        if (firstCheck is not null)
            slots.Checkbox = new ToggleArtPair(firstCheck.InactiveId, firstCheck.ActiveId);

        var firstRadio = all.OfType<GumpRadio>().FirstOrDefault();
        if (firstRadio is not null)
            slots.RadioButton = new ToggleArtPair(firstRadio.InactiveId, firstRadio.ActiveId);

        // Label hues
        int titleCutoffY = hostBounds.Item2 + Math.Max(36, (hostBounds.Item4 - hostBounds.Item2) / 7);
        var titleLabel = pageLabels.Where(l => l.Y <= titleCutoffY || l.Name.Contains("Title", StringComparison.OrdinalIgnoreCase))
            .OrderBy(l => l.Y).FirstOrDefault();
        if (titleLabel is not null)
            slots.TitleLabelHue = titleLabel.Hue;

        var bodyLabels = pageLabels.Where(l => l != titleLabel).ToList();
        if (bodyLabels.Count > 0)
            slots.BodyLabelHue = bodyLabels.GroupBy(l => l.Hue).OrderByDescending(g => g.Count()).First().Key;

        var textEntry = all.OfType<GumpTextEntry>().FirstOrDefault();
        if (textEntry is not null)
            slots.TextEntryHue = textEntry.Hue;

        // HTML color
        var html = all.OfType<GumpHtml>().FirstOrDefault();
        if (html is not null)
        {
            var match = ExtractHtmlColorRegex().Match(html.Text ?? string.Empty);
            if (match.Success)
                slots.HtmlTextColorHex = match.Groups[1].Value.StartsWith('#') ? match.Groups[1].Value : "#" + match.Groups[1].Value;
        }

        string cleanName = string.IsNullOrWhiteSpace(name) ? $"{doc.GumpClassName} Style" : name.Trim();
        return new GumpStyleTemplate
        {
            Id = TemplateSerializer.SanitizeFileName(cleanName).ToLowerInvariant() + "-" + Guid.NewGuid().ToString("N")[..4],
            Name = cleanName,
            Category = category,
            Description = $"Extracted from {doc.GumpClassName} ({all.Count} elements).",
            Slots = slots
        };
    }

    /// <summary>
    /// Converts a selected canvas element into an anchored TemplateAddedComponent relative to the host gump bounds.
    /// </summary>
    public static TemplateAddedComponent CreateComponentFromElement(GumpElement element, GumpDocument hostDoc)
    {
        var all = hostDoc.GetAllElements().ToList();
        int minX = all.Count > 0 ? all.Min(e => e.X) : 0;
        int minY = all.Count > 0 ? all.Min(e => e.Y) : 0;
        int maxX = all.Count > 0 ? all.Max(e => e.X + Math.Max(e.Width, 16)) : hostDoc.CanvasWidth;
        int maxY = all.Count > 0 ? all.Max(e => e.Y + Math.Max(e.Height, 16)) : hostDoc.CanvasHeight;

        int midX = (minX + maxX) / 2;
        int midY = (minY + maxY) / 2;

        // Infer nearest corner anchor
        TemplateAnchor anchor;
        int offX, offY;
        bool isRight = (element.X + element.Width / 2) > midX;
        bool isBottom = (element.Y + element.Height / 2) > midY;

        if (!isRight && !isBottom)
        {
            anchor = TemplateAnchor.TopLeft;
            offX = element.X - minX;
            offY = element.Y - minY;
        }
        else if (isRight && !isBottom)
        {
            anchor = TemplateAnchor.TopRight;
            offX = element.X - maxX;
            offY = element.Y - minY;
        }
        else if (!isRight && isBottom)
        {
            anchor = TemplateAnchor.BottomLeft;
            offX = element.X - minX;
            offY = element.Y - maxY;
        }
        else
        {
            anchor = TemplateAnchor.BottomRight;
            offX = element.X - maxX;
            offY = element.Y - maxY;
        }

        var comp = new TemplateAddedComponent
        {
            ComponentId = $"{TemplateSerializer.SanitizeFileName(element.Name).ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..4]}",
            Name = string.IsNullOrWhiteSpace(element.Name) ? element.ElementType : element.Name,
            Category = "Added Components",
            Anchor = anchor,
            PageScope = element.Page == 0 ? TemplateTargetPageScope.Page0 : TemplateTargetPageScope.SpecificPage,
            SpecificPageNumber = element.Page,
            OffsetX = offX,
            OffsetY = offY,
            Width = element.Width,
            Height = element.Height
        };

        switch (element)
        {
            case GumpBackground bg:
                comp.Kind = TemplateAddedElementKind.Background;
                comp.GumpId = bg.GumpId;
                comp.InsertBehindExisting = true;
                break;
            case GumpImage img:
                comp.Kind = TemplateAddedElementKind.Image;
                comp.GumpId = img.GumpId;
                comp.Hue = img.Hue;
                break;
            case GumpImageTiled tiled:
                comp.Kind = TemplateAddedElementKind.ImageTiled;
                comp.GumpId = tiled.GumpId;
                break;
            case GumpAlphaRegion:
                comp.Kind = TemplateAddedElementKind.AlphaRegion;
                break;
            case GumpButton btn:
                comp.Kind = TemplateAddedElementKind.Button;
                comp.NormalId = btn.NormalId;
                comp.PressedId = btn.PressedId;
                comp.PreferredButtonId = btn.ButtonId;
                comp.ButtonType = btn.ButtonType;
                comp.Param = btn.Param;
                break;
            case GumpLabel lbl:
                comp.Kind = TemplateAddedElementKind.Label;
                comp.Text = lbl.Text;
                comp.Hue = lbl.Hue;
                break;
            case GumpHtml html:
                comp.Kind = TemplateAddedElementKind.Html;
                comp.Text = html.Text;
                comp.HasBackground = html.HasBackground;
                comp.HasScrollbar = html.HasScrollbar;
                break;
            default:
                comp.Kind = TemplateAddedElementKind.Image;
                break;
        }

        return comp;
    }

    /// <summary>
    /// Creates a brand-new sample / starter GumpDocument styled using the given template.
    /// Used both for "File → New from Template" and the live preview canvas inside Template Builder.
    /// </summary>
    public static GumpDocument CreateSampleDocument(
        GumpStyleTemplate template,
        IReadOnlyDictionary<string, GumpStyleTemplate>? templateLookup = null,
        Func<int, (int Width, int Height)?>? getAssetDimensions = null)
    {
        var baseDoc = CreateNeutralShowcaseDocument(template.Name);
        var plan = TemplateEngine.CreatePlan(baseDoc, template, templateLookup, getAssetDimensions);
        var preview = TemplateEngine.BuildPreview(plan);
        var doc = preview.PreviewDocument;
        doc.GumpClassName = MakeValidClassName(template.Name) + "Gump";
        doc.Name = template.Name;
        return doc;
    }

    private static GumpDocument CreateNeutralShowcaseDocument(string title)
    {
        var doc = new GumpDocument
        {
            Name = title,
            GumpClassName = "TemplatePreviewGump",
            CanvasWidth = 420,
            CanvasHeight = 340
        };

        var p0 = doc.GetOrCreatePage(0);
        p0.Elements.Add(new GumpBackground { X = 0, Y = 0, Width = 380, Height = 290, GumpId = 9200, Name = "MainBackground" });
        p0.Elements.Add(new GumpImageTiled { X = 14, Y = 42, Width = 352, Height = 190, GumpId = 2624, Name = "InnerPanel" });
        p0.Elements.Add(new GumpLabel { X = 22, Y = 14, Width = 260, Height = 20, Hue = 0x480, Text = title, Name = "TitleLabel" });

        // Tab buttons
        p0.Elements.Add(new GumpButton { X = 20, Y = 50, Width = 30, Height = 22, NormalId = 4005, PressedId = 4007, ButtonId = 10, ButtonType = GumpButtonType.Page, Param = 1, Name = "Tab1Button" });
        p0.Elements.Add(new GumpLabel { X = 56, Y = 52, Width = 60, Height = 20, Hue = 1152, Text = "General", Name = "Tab1Label" });
        p0.Elements.Add(new GumpButton { X = 135, Y = 50, Width = 30, Height = 22, NormalId = 4005, PressedId = 4007, ButtonId = 11, ButtonType = GumpButtonType.Page, Param = 2, Name = "Tab2Button" });
        p0.Elements.Add(new GumpLabel { X = 171, Y = 52, Width = 60, Height = 20, Hue = 1152, Text = "Options", Name = "Tab2Label" });

        // HTML box
        p0.Elements.Add(new GumpHtml { X = 22, Y = 82, Width = 336, Height = 64, Text = "Sample description text styled with the active template.", HasBackground = false, HasScrollbar = false, Name = "BodyHtml" });

        // Checkbox, Radio, Small Cast pip, Text Entry
        p0.Elements.Add(new GumpCheck { X = 24, Y = 156, Width = 20, Height = 20, InactiveId = 210, ActiveId = 211, InitialState = true, SwitchId = 1, Name = "SampleCheck" });
        p0.Elements.Add(new GumpLabel { X = 50, Y = 156, Width = 100, Height = 20, Hue = 1152, Text = "Enable Feature", Name = "CheckLabel" });
        p0.Elements.Add(new GumpRadio { X = 180, Y = 156, Width = 20, Height = 20, InactiveId = 208, ActiveId = 209, InitialState = true, SwitchId = 2, GroupId = 1, Name = "SampleRadio" });
        p0.Elements.Add(new GumpLabel { X = 206, Y = 156, Width = 100, Height = 20, Hue = 1152, Text = "Mode A", Name = "RadioLabel" });
        p0.Elements.Add(new GumpButton { X = 28, Y = 192, Width = 12, Height = 12, NormalId = 2103, PressedId = 2104, ButtonId = 101, ButtonType = GumpButtonType.Reply, Name = "Cast_SampleSpell" });
        p0.Elements.Add(new GumpLabel { X = 48, Y = 189, Width = 100, Height = 20, Hue = 1152, Text = "Cast Action", Name = "SmallActionLabel" });
        p0.Elements.Add(new GumpTextEntry { X = 180, Y = 189, Width = 160, Height = 20, Hue = 1152, EntryId = 1, InitialText = "Input text...", Name = "SampleInput" });

        // Bottom actions & page arrows
        p0.Elements.Add(new GumpButton { X = 20, Y = 246, Width = 30, Height = 22, NormalId = 4005, PressedId = 4007, ButtonId = 1, ButtonType = GumpButtonType.Reply, Name = "ConfirmButton" });
        p0.Elements.Add(new GumpLabel { X = 56, Y = 248, Width = 60, Height = 20, Hue = 1152, Text = "Apply", Name = "ConfirmLabel" });
        p0.Elements.Add(new GumpButton { X = 140, Y = 246, Width = 30, Height = 22, NormalId = 4017, PressedId = 4019, ButtonId = 0, ButtonType = GumpButtonType.Reply, Name = "CancelButton" });
        p0.Elements.Add(new GumpLabel { X = 176, Y = 248, Width = 60, Height = 20, Hue = 1152, Text = "Close", Name = "CancelLabel" });
        p0.Elements.Add(new GumpButton { X = 290, Y = 246, Width = 30, Height = 22, NormalId = 4014, PressedId = 4016, ButtonId = 20, ButtonType = GumpButtonType.Page, Param = 1, Name = "PrevPage" });
        p0.Elements.Add(new GumpButton { X = 328, Y = 246, Width = 30, Height = 22, NormalId = 4005, PressedId = 4007, ButtonId = 21, ButtonType = GumpButtonType.Page, Param = 2, Name = "NextPage" });

        return doc;
    }

    private static string MakeValidClassName(string name)
    {
        var chars = name.Where(char.IsLetterOrDigit).ToArray();
        string cleaned = new(chars);
        if (string.IsNullOrEmpty(cleaned) || char.IsDigit(cleaned[0]))
            return "Templated";
        return cleaned;
    }

    [GeneratedRegex(@"color\s*=\s*['""]?(#?[0-9a-fA-F]{3,6})['""]?", RegexOptions.IgnoreCase)]
    private static partial Regex ExtractHtmlColorRegex();
}
