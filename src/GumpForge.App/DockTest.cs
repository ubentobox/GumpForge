using System;
using System.Reflection;
using System.Linq;

namespace GumpForge.App;

public class DockTest
{
    public static void FindTypes()
    {
        // Reference DockControl to force load Dock.Avalonia
        var forceLoad = typeof(Dock.Avalonia.Controls.DockControl);
        
        Console.WriteLine("=== loaded assemblies ===");
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.FullName.Contains("Dock", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"Assembly: {assembly.FullName}");
                try
                {
                    var types = assembly.GetTypes().Select(t => t.FullName).OrderBy(name => name);
                    foreach (var type in types)
                    {
                        Console.WriteLine($"  Type: {type}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  Error listing types: {ex.Message}");
                }
            }
        }
    }
}
