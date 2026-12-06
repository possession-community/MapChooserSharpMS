using System;
using System.Collections.Generic;
using MapChooserSharpMS.Shared.MapConfig;

namespace MapChooserSharpMS.Modules.MapConfig;

internal static class McsMapConfigProviderExtensions
{
    /// <summary>
    /// Every configured map with its DaySettings override resolved for the
    /// current time, keyed by map name (case-insensitive).
    /// Use this instead of <c>GetMapConfigs()</c> + <c>First()</c>: the first
    /// entry of each override list is always the base config, so it ignores
    /// DaySettings.
    /// </summary>
    public static Dictionary<string, IMapConfig> GetResolvedMapConfigs(this IMcsMapConfigProvider provider)
    {
        var resolved = new Dictionary<string, IMapConfig>(StringComparer.OrdinalIgnoreCase);

        foreach (string mapName in provider.GetMapConfigs().Keys)
        {
            if (provider.TryGetMapConfig(mapName, out var config))
                resolved[mapName] = config;
        }

        return resolved;
    }
}
