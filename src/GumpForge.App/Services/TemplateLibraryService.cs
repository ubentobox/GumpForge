using System.Collections.ObjectModel;
using GumpForge.Core.Models;
using GumpForge.Core.Serialization;

namespace GumpForge.App.Services;

/// <summary>
/// Manages loading, saving, seeding, inheritance resolution, and CRUD for .gftemplate files
/// scoped to the active ShardProfile's configured templates directory.
/// </summary>
public class TemplateLibraryService
{
    public ObservableCollection<GumpStyleTemplate> Templates { get; } = [];
    public string ActiveDirectory { get; private set; } = TemplateSerializer.DefaultTemplatesDirectory;

    public event Action? TemplatesChanged;

    public void LoadForProfile(ShardProfile? profile, bool seedStartersIfEmpty = true)
    {
        ActiveDirectory = TemplateSerializer.GetTemplatesDirectory(profile);
        bool canWriteDir = true;
        try
        {
            Directory.CreateDirectory(ActiveDirectory);
        }
        catch (Exception ex)
        {
            canWriteDir = false;
            System.Diagnostics.Debug.WriteLine($"Failed to create templates directory '{ActiveDirectory}': {ex.Message}");
        }

        var loaded = canWriteDir ? TemplateSerializer.LoadAllFromDirectory(ActiveDirectory) : [];

        if (loaded.Count == 0 && seedStartersIfEmpty)
        {
            var starters = TemplateSerializer.CreateStarterTemplates();
            foreach (var starter in starters)
            {
                if (canWriteDir)
                {
                    try
                    {
                        var path = Path.Combine(ActiveDirectory, $"{TemplateSerializer.SanitizeFileName(starter.Name)}.gftemplate");
                        File.WriteAllText(path, TemplateSerializer.SerializeToJson(starter));
                        starter.FilePath = path;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to seed starter template: {ex.Message}");
                    }
                }
                loaded.Add(starter);
            }
        }

        Templates.Clear();
        foreach (var t in loaded.OrderBy(t => t.Category, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            Templates.Add(t);

        TemplatesChanged?.Invoke();
    }

    public IReadOnlyDictionary<string, GumpStyleTemplate> BuildLookup()
    {
        var dict = new Dictionary<string, GumpStyleTemplate>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Templates)
            dict[t.Id] = t;
        return dict;
    }

    public GumpStyleTemplate ResolveEffective(GumpStyleTemplate template) =>
        template.ResolveEffective(BuildLookup());

    public async Task<GumpStyleTemplate> SaveTemplateAsync(GumpStyleTemplate template)
    {
        Directory.CreateDirectory(ActiveDirectory);
        await TemplateSerializer.SaveAsync(template, ActiveDirectory);

        var existing = Templates.FirstOrDefault(t => string.Equals(t.Id, template.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            int idx = Templates.IndexOf(existing);
            Templates[idx] = template;
        }
        else
        {
            Templates.Add(template);
        }

        SortTemplatesInPlace();
        TemplatesChanged?.Invoke();
        return template;
    }

    public bool DeleteTemplate(GumpStyleTemplate template)
    {
        TemplateSerializer.Delete(template);
        bool removed = Templates.Remove(template);
        if (removed)
            TemplatesChanged?.Invoke();
        return removed;
    }

    public async Task<GumpStyleTemplate?> ImportTemplateAsync(string sourceFilePath)
    {
        var loaded = await TemplateSerializer.LoadAsync(sourceFilePath);
        if (loaded is null) return null;

        // Ensure unique ID if another template already uses it
        if (Templates.Any(t => string.Equals(t.Id, loaded.Id, StringComparison.OrdinalIgnoreCase)))
        {
            loaded.Id = $"{loaded.Id}-{Guid.NewGuid().ToString("N")[..4]}";
            loaded.Name += " (Imported)";
        }

        loaded.FilePath = null; // Save into active directory under clean filename
        return await SaveTemplateAsync(loaded);
    }

    public async Task ExportTemplateAsync(GumpStyleTemplate template, string targetFilePath)
    {
        var copy = template.Clone();
        await TemplateSerializer.SaveAsync(copy, targetFilePath);
    }

    public GumpStyleTemplate? FindById(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : Templates.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private void SortTemplatesInPlace()
    {
        var ordered = Templates
            .OrderBy(t => t.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Templates.Clear();
        foreach (var t in ordered)
            Templates.Add(t);
    }
}
