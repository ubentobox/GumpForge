using System.Text.Json;
using System.Text.Json.Serialization;
using GumpForge.Core.Models;

namespace GumpForge.Core.Serialization;

/// <summary>
/// Handles deterministic JSON serialization and directory discovery for standalone .gftemplate files.
/// </summary>
public static class TemplateSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Default global templates directory (%AppData%/GumpForge/Templates/).
    /// </summary>
    public static string DefaultTemplatesDirectory
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "GumpForge", "Templates");
        }
    }

    /// <summary>
    /// Resolves the template storage directory for a ShardProfile.
    /// Uses profile.TemplatesDirectoryPath if configured, otherwise %AppData%/GumpForge/Templates/&lt;ProfileName&gt;/.
    /// </summary>
    public static string GetTemplatesDirectory(ShardProfile? profile)
    {
        if (profile is not null && !string.IsNullOrWhiteSpace(profile.TemplatesDirectoryPath))
            return profile.TemplatesDirectoryPath;

        if (profile is not null && !string.IsNullOrWhiteSpace(profile.ProfileName))
            return Path.Combine(DefaultTemplatesDirectory, SanitizeFileName(profile.ProfileName));

        return DefaultTemplatesDirectory;
    }

    /// <summary>
    /// Loads all .gftemplate JSON files in the specified directory (recursive).
    /// </summary>
    public static List<GumpStyleTemplate> LoadAllFromDirectory(string directory)
    {
        var results = new List<GumpStyleTemplate>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return results;

        foreach (var file in Directory.GetFiles(directory, "*.gftemplate", SearchOption.AllDirectories))
        {
            try
            {
                var json = File.ReadAllText(file);
                var template = JsonSerializer.Deserialize<GumpStyleTemplate>(json, JsonOptions);
                if (template is not null)
                {
                    if (string.IsNullOrWhiteSpace(template.Id))
                        template.Id = Path.GetFileNameWithoutExtension(file);
                    template.FilePath = file;
                    results.Add(template);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load template '{file}': {ex.Message}");
            }
        }

        return results
            .OrderBy(t => t.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static async Task<GumpStyleTemplate?> LoadAsync(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        var json = await File.ReadAllTextAsync(filePath);
        var template = JsonSerializer.Deserialize<GumpStyleTemplate>(json, JsonOptions);
        if (template is not null)
        {
            if (string.IsNullOrWhiteSpace(template.Id))
                template.Id = Path.GetFileNameWithoutExtension(filePath);
            template.FilePath = filePath;
        }
        return template;
    }

    public static string SerializeToJson(GumpStyleTemplate template) =>
        JsonSerializer.Serialize(template, JsonOptions);

    public static GumpStyleTemplate? DeserializeFromJson(string json) =>
        JsonSerializer.Deserialize<GumpStyleTemplate>(json, JsonOptions);

    /// <summary>
    /// Saves a template as a .gftemplate file in either the explicit file path or the target directory.
    /// </summary>
    public static async Task<string> SaveAsync(GumpStyleTemplate template, string targetDirectoryOrFilePath)
    {
        template.LastModified = DateTime.UtcNow;

        string filePath;
        if (targetDirectoryOrFilePath.EndsWith(".gftemplate", StringComparison.OrdinalIgnoreCase))
        {
            filePath = targetDirectoryOrFilePath;
        }
        else
        {
            Directory.CreateDirectory(targetDirectoryOrFilePath);
            string baseName = !string.IsNullOrWhiteSpace(template.FilePath)
                ? Path.GetFileName(template.FilePath)
                : $"{SanitizeFileName(template.Name)}.gftemplate";
            filePath = Path.Combine(targetDirectoryOrFilePath, baseName);
        }

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(template, JsonOptions);
        await File.WriteAllTextAsync(filePath, json);
        template.FilePath = filePath;
        return filePath;
    }

    public static bool Delete(GumpStyleTemplate template)
    {
        if (string.IsNullOrWhiteSpace(template.FilePath) || !File.Exists(template.FilePath))
            return false;

        File.Delete(template.FilePath);
        return true;
    }

    /// <summary>
    /// Creates a curated set of starter UO style templates if a directory has no templates yet.
    /// </summary>
    public static List<GumpStyleTemplate> CreateStarterTemplates() =>
    [
        new GumpStyleTemplate
        {
            Id = "uo-dark-stone",
            Name = "Dark Stone (Classic Shard)",
            Category = "Core Themes",
            Description = "Uniform dark slate 9-slice frame (9270), translucent inner alpha, gold titles, and standard diamond/arrow buttons.",
            Slots = new TemplateStyleSlots
            {
                PrimaryBackgroundId = 9270,
                SecondaryBackgroundId = 9350,
                InnerPanelTiledId = 2624,
                AlphaRegionPolicy = TemplateAlphaPolicy.EnsurePresent,
                PrimaryActionButton = new ButtonArtPair(4005, 4007),
                CloseButton = new ButtonArtPair(4017, 4019),
                PrevPageButton = new ButtonArtPair(4014, 4016),
                NextPageButton = new ButtonArtPair(4005, 4007),
                TabButton = new ButtonArtPair(4005, 4007),
                SmallActionButton = new ButtonArtPair(2103, 2104),
                Checkbox = new ToggleArtPair(210, 211),
                RadioButton = new ToggleArtPair(208, 209),
                TitleLabelHue = 0x480,
                BodyLabelHue = 1152,
                AccentLabelHue = 0x35,
                TextEntryHue = 1152,
                HtmlTextColorHex = "#E6D8B8"
            },
            Layout = new TemplateLayoutOptions
            {
                SwapAlignment = TemplateSwapAlignment.PreserveCenter,
                EmitCSharpMarkerComments = true
            }
        },
        new GumpStyleTemplate
        {
            Id = "uo-royal-parchment",
            Name = "Royal Parchment",
            Category = "Core Themes",
            Description = "Warm parchment scroll background (9380) with dark ink labels and ornate brass buttons.",
            Slots = new TemplateStyleSlots
            {
                PrimaryBackgroundId = 9380,
                SecondaryBackgroundId = 9300,
                AlphaRegionPolicy = TemplateAlphaPolicy.Remove,
                PrimaryActionButton = new ButtonArtPair(247, 248),
                CloseButton = new ButtonArtPair(241, 242),
                PrevPageButton = new ButtonArtPair(2235, 2235),
                NextPageButton = new ButtonArtPair(2236, 2236),
                SmallActionButton = new ButtonArtPair(2103, 2104),
                Checkbox = new ToggleArtPair(210, 211),
                RadioButton = new ToggleArtPair(208, 209),
                TitleLabelHue = 0x388,
                BodyLabelHue = 0,
                AccentLabelHue = 0x22,
                TextEntryHue = 0,
                HtmlTextColorHex = "#2B1E10"
            },
            Layout = new TemplateLayoutOptions
            {
                SwapAlignment = TemplateSwapAlignment.PreserveCenter,
                EmitCSharpMarkerComments = true
            }
        },
        new GumpStyleTemplate
        {
            Id = "uo-enhanced-spellbook",
            Name = "Enhanced Spellbook Utility",
            Category = "Spellbooks",
            ParentTemplateId = "uo-dark-stone",
            Description = "Inherits Dark Stone styling and adds a quick Close button and Drop/Quick-Cast utility footer bar.",
            Slots = new TemplateStyleSlots
            {
                SmallActionButton = new ButtonArtPair(2117, 2118),
                TitleLabelHue = 0x35
            },
            AddedComponents =
            [
                new TemplateAddedComponent
                {
                    ComponentId = "sb-close-btn",
                    Name = "Top-Right Close Button",
                    Category = "Added Chrome",
                    Kind = TemplateAddedElementKind.Button,
                    Anchor = TemplateAnchor.TopRight,
                    PageScope = TemplateTargetPageScope.Page0,
                    OffsetX = -38,
                    OffsetY = 10,
                    NormalId = 4017,
                    PressedId = 4019,
                    PreferredButtonId = 0,
                    ButtonType = GumpButtonType.Reply,
                    OnResponseSnippet = "// Close gump"
                },
                new TemplateAddedComponent
                {
                    ComponentId = "sb-utility-bar",
                    Name = "Spellbook Utility Footer",
                    Category = "Added Chrome",
                    Kind = TemplateAddedElementKind.ImageTiled,
                    Anchor = TemplateAnchor.FooterBar,
                    PageScope = TemplateTargetPageScope.Page0,
                    OffsetX = 12,
                    OffsetY = -36,
                    Height = 28,
                    GumpId = 2624,
                    InsertBehindExisting = false
                },
                new TemplateAddedComponent
                {
                    ComponentId = "sb-quick-help-btn",
                    Name = "Spell Info Button",
                    Category = "Added Buttons",
                    Kind = TemplateAddedElementKind.Button,
                    Anchor = TemplateAnchor.BottomLeft,
                    PageScope = TemplateTargetPageScope.Page0,
                    OffsetX = 18,
                    OffsetY = -33,
                    NormalId = 4011,
                    PressedId = 4013,
                    PreferredButtonId = 900,
                    ButtonType = GumpButtonType.Reply,
                    OnResponseSnippet = "from.SendMessage(\"Spellbook help requested.\");"
                },
                new TemplateAddedComponent
                {
                    ComponentId = "sb-quick-help-lbl",
                    Name = "Spell Info Label",
                    Category = "Added Buttons",
                    Kind = TemplateAddedElementKind.Label,
                    Anchor = TemplateAnchor.BottomLeft,
                    PageScope = TemplateTargetPageScope.Page0,
                    OffsetX = 52,
                    OffsetY = -31,
                    Hue = 1152,
                    Text = "Spell Info"
                }
            ],
            Layout = new TemplateLayoutOptions
            {
                ExpandBottom = 42,
                SwapAlignment = TemplateSwapAlignment.PreserveCenter,
                EmitCSharpMarkerComments = true
            }
        }
    ];

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        sanitized = sanitized.Replace(' ', '_');
        return string.IsNullOrWhiteSpace(sanitized) ? "template" : sanitized;
    }
}
