using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using MapChooserSharpMS.Modules.MapConfig;
using MapChooserSharpMS.Modules.MapConfig.Models;
using MapChooserSharpMS.Shared.MapConfig;
using MapChooserSharpMS.Shared.MapConfig.Services;
using MapChooserSharpMS.Tests.Nomination;
using Xunit;

namespace MapChooserSharpMS.Tests.MapConfig.Services;

public class McsMapConfigProviderExtensionsTests
{
    [Fact]
    public void GetResolvedMapConfigs_ReturnsResolvedConfig_NotTheBaseEntry()
    {
        var provider = new FakeMapConfigProvider();
        var baseConfig = new McsMapListSorterTests.FakeMapConfig { MapName = "ze_day" };
        var weekendConfig = new McsMapListSorterTests.FakeMapConfig { MapName = "ze_day" };
        provider.Add(baseConfig, weekendConfig, resolved: weekendConfig);

        var resolved = provider.GetResolvedMapConfigs();

        Assert.Same(weekendConfig, resolved["ze_day"]);
    }

    [Fact]
    public void GetResolvedMapConfigs_ContainsEveryMap_CaseInsensitive()
    {
        var provider = new FakeMapConfigProvider();
        var a = new McsMapListSorterTests.FakeMapConfig { MapName = "de_a" };
        var b = new McsMapListSorterTests.FakeMapConfig { MapName = "de_b" };
        provider.Add(a, resolved: a);
        provider.Add(b, resolved: b);

        var resolved = provider.GetResolvedMapConfigs();

        Assert.Equal(2, resolved.Count);
        Assert.Same(a, resolved["DE_A"]);
        Assert.Same(b, resolved["de_b"]);
    }

    // GetMapConfigs() keeps the base entry first (as MapConfigParsingService
    // does); TryGetMapConfig returns whatever the override resolution picked.
    private sealed class FakeMapConfigProvider : IMcsMapConfigProvider
    {
        private readonly Dictionary<string, IReadOnlyCollection<IMapConfigOverrides>> _maps
            = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, IMapConfig> _resolved = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(IMapConfig baseConfig, IMapConfig? overrideConfig = null, IMapConfig? resolved = null)
        {
            var variants = new List<IMapConfigOverrides>
            {
                new MapConfigOverrides(baseConfig, IBaseOverrideConfig.BaseConfigName, true, false, 0,
                    Array.Empty<DayOfWeek>(), Array.Empty<ITimeRange>()),
            };

            if (overrideConfig is not null)
            {
                variants.Add(new MapConfigOverrides(overrideConfig, "weekend", true, false, 1,
                    [DayOfWeek.Saturday, DayOfWeek.Sunday], Array.Empty<ITimeRange>()));
            }

            _maps[baseConfig.MapName] = variants;
            _resolved[baseConfig.MapName] = resolved ?? baseConfig;
        }

        public IMapConfigToolingService ToolingService => throw new NotSupportedException();
        public IMcsMapSearchService MapSearchService => throw new NotSupportedException();

        public void ReloadConfigs() { }

        public IReadOnlyDictionary<string, IReadOnlyCollection<IMapGroupConfigOverrides>> GetGroupSettings()
            => new Dictionary<string, IReadOnlyCollection<IMapGroupConfigOverrides>>();

        public IReadOnlyDictionary<string, IReadOnlyCollection<IMapConfigOverrides>> GetMapConfigs() => _maps;

        public bool TryGetMapConfig(string mapName, [NotNullWhen(true)] out IMapConfig? found)
            => _resolved.TryGetValue(mapName, out found);

        public bool TryGetMapConfig(long workshopId, [NotNullWhen(true)] out IMapConfig? found)
        {
            found = null;
            return false;
        }
    }
}
