using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CsToml;
using CsToml.Extensions;
using CsToml.Values;
using MapChooserSharpMS.Modules.MapConfig.Extra;
using MapChooserSharpMS.Modules.MapConfig.Interfaces;
using MapChooserSharpMS.Modules.MapConfig.Models;
using MapChooserSharpMS.Shared.MapConfig;

namespace MapChooserSharpMS.Modules.MapConfig.Services;

internal sealed class MapConfigParsingService : IMapConfigParsingService
{
    /// <summary>
    /// Non-fatal issues encountered during the last ParseConfigs call
    /// (e.g. sections skipped because they are not valid map configs).
    /// </summary>
    public List<string> Warnings { get; } = [];

    public IMapConfigParsingResult? ParseConfigs(string configPath)
    {
        var loaded = LoadTomlDocuments(configPath, Warnings);
        if (loaded.Count == 0)
            return null;

        return ParseConfigsFromDocuments(
            loaded.Select(d => d.Document).ToList(),
            loaded.Select(d => d.Source).ToList());
    }

    /// <summary>
    /// Internal entry point for testing: parses from a single TomlDocument.
    /// </summary>
    internal IMapConfigParsingResult? ParseConfigsFromDocument(TomlDocument document)
    {
        return ParseConfigsFromDocuments([document]);
    }

    /// <param name="documents">Documents in load order (see <see cref="GetTomlFilesInLoadOrder"/>).</param>
    /// <param name="sourceNames">Display name of each document, for warnings.</param>
    internal IMapConfigParsingResult? ParseConfigsFromDocuments(
        List<TomlDocument> documents, IReadOnlyList<string>? sourceNames = null)
    {
        // Phase 1: Collect all sections from all documents
        var allSections = new List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)>();
        var sectionSources = new List<string>();

        for (int i = 0; i < documents.Count; i++)
        {
            int before = allSections.Count;
            CollectSections(documents[i].RootNode, "", allSections);

            string source = sourceNames is not null && i < sourceNames.Count ? sourceNames[i] : $"document #{i + 1}";
            for (int s = before; s < allSections.Count; s++)
                sectionSources.Add(source);
        }

        // Phase 1.25: One definition per map / group / Default (last in load order)
        allSections = DeduplicateTopLevelSections(allSections, sectionSources);

        // Phase 1.5: Drop top-level sections that are not valid map configs.
        // The Default/Groups sections live under the MapChooserSharpSettings
        // prefix and are unaffected; anything else must contain only known
        // map config keys plus the "extra"/"DaySettings" sub-tables.
        var rejectedMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fullKey, type, node) in allSections)
        {
            if (type != TomlSectionType.MapSetting || fullKey.Contains('.'))
                continue;

            if (!IsValidMapSection(node, out var offendingKey))
            {
                rejectedMaps.Add(fullKey);
                Warnings.Add($"Section [{fullKey}] is not a valid map config (unrecognized key '{offendingKey}') and will be skipped");
            }
        }

        if (rejectedMaps.Count > 0)
        {
            allSections.RemoveAll(s =>
                s.Type is TomlSectionType.MapSetting or TomlSectionType.MapExtra
                       or TomlSectionType.MapDaySetting or TomlSectionType.MapDaySettingExtra
                && rejectedMaps.Contains(TomlSectionClassifier.ExtractMapName(s.FullKey)));
        }

        // Phase 2: Parse default settings
        var defaultProps = new ParsedProperties();
        IExtraConfigAccessor defaultExtra = ExtraConfigAccessor.Empty;

        foreach (var (fullKey, type, node) in allSections)
        {
            if (type == TomlSectionType.Default)
            {
                defaultProps = TomlPropertyMapper.ExtractProperties(node);
                // Default extra if present
                if (TryGetSubNode(node, "extra", out var extraNode))
                {
                    defaultExtra = new ExtraConfigBuilder().Merge(extraNode).Build();
                }
                break;
            }
        }

        // Phase 3: Parse group settings (before maps)
        var groupConfigs = ParseGroups(allSections, defaultProps, defaultExtra);

        // Phase 4: Parse map settings
        var (mapConfigsName, mapConfigsWorkshopId) = ParseMaps(allSections, defaultProps, defaultExtra, groupConfigs);

        // Phase 5: Parse group DaySettings overrides
        var groupOverrides = ParseGroupOverrides(allSections, groupConfigs, defaultProps, defaultExtra);

        // Phase 6: Parse map DaySettings overrides and build result
        var mapOverridesName = new Dictionary<string, IReadOnlyCollection<IMapConfigOverrides>>(StringComparer.OrdinalIgnoreCase);
        var mapOverridesWorkshopId = new Dictionary<long, IReadOnlyCollection<IMapConfigOverrides>>();

        foreach (var (mapName, baseConfig) in mapConfigsName)
        {
            var overrides = ParseMapOverrides(allSections, mapName, baseConfig, defaultProps, defaultExtra, groupConfigs);
            mapOverridesName[mapName] = overrides;

            if (baseConfig.WorkshopId != 0)
            {
                mapOverridesWorkshopId[baseConfig.WorkshopId] = overrides;
            }
        }

        // Convert Dictionary<string, List<IMapGroupConfigOverrides>> to Dictionary<string, IReadOnlyCollection<IMapGroupConfigOverrides>>
        var groupOverridesResult = new Dictionary<string, IReadOnlyCollection<IMapGroupConfigOverrides>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in groupOverrides)
        {
            groupOverridesResult[key] = value;
        }

        return new MapConfigParsingResult(
            groupOverridesResult,
            mapOverridesName,
            mapOverridesWorkshopId);
    }

    private Dictionary<string, MapGroupConfig> ParseGroups(
        List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> allSections,
        ParsedProperties defaultProps,
        IExtraConfigAccessor defaultExtra)
    {
        var groupConfigs = new Dictionary<string, MapGroupConfig>(StringComparer.OrdinalIgnoreCase);

        foreach (var (fullKey, type, node) in allSections)
        {
            if (type != TomlSectionType.GroupSetting)
                continue;

            var groupName = TomlSectionClassifier.ExtractGroupName(fullKey);
            var groupProps = TomlPropertyMapper.ExtractProperties(node);
            var mergedProps = MapConfigBuilder.MergeProperties(defaultProps, groupProps);

            mergedProps.Cooldown = groupProps.Cooldown;
            mergedProps.CooldownDateTime = groupProps.CooldownDateTime;
            mergedProps.NominationCooldown = groupProps.NominationCooldown;
            mergedProps.NominationCooldownDateTime = groupProps.NominationCooldownDateTime;

            // Build extra: merge default → group extras
            var extraBuilder = new ExtraConfigBuilder().Merge(defaultExtra);
            if (TryGetSubNode(node, "extra", out var extraNode))
            {
                extraBuilder.Merge(extraNode);
            }

            // Also collect separate GroupExtra sections
            foreach (var (ek, et, en) in allSections)
            {
                if (et == TomlSectionType.GroupExtra && TomlSectionClassifier.ExtractGroupName(ek) == groupName)
                {
                    var sectionName = TomlSectionClassifier.ExtractExtraSectionName(ek);
                    MergeExtraSectionNode(extraBuilder, sectionName, en);
                }
            }

            var extra = extraBuilder.Build();
            var config = MapConfigBuilder.BuildGroupConfig(groupName, mergedProps, extra);
            groupConfigs[groupName] = config;
        }

        return groupConfigs;
    }

    private (Dictionary<string, Models.MapConfig>, Dictionary<long, Models.MapConfig>) ParseMaps(
        List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> allSections,
        ParsedProperties defaultProps,
        IExtraConfigAccessor defaultExtra,
        Dictionary<string, MapGroupConfig> groupConfigs)
    {
        var mapConfigsName = new Dictionary<string, Models.MapConfig>(StringComparer.OrdinalIgnoreCase);
        var mapConfigsWorkshopId = new Dictionary<long, Models.MapConfig>();

        foreach (var (fullKey, type, node) in allSections)
        {
            if (type != TomlSectionType.MapSetting)
                continue;

            var mapName = TomlSectionClassifier.ExtractMapName(fullKey);
            var mapProps = TomlPropertyMapper.ExtractProperties(node);

            // Resolve group settings
            var groupNames = mapProps.GroupSettingNames ?? [];
            var resolvedGroups = new List<IMapGroupConfig>();
            var mergedProps = CloneProperties(defaultProps);

            // Apply groups in reverse order (so first group has highest priority after map)
            for (int i = groupNames.Count - 1; i >= 0; i--)
            {
                if (groupConfigs.TryGetValue(groupNames[i], out var gc))
                {
                    resolvedGroups.Insert(0, gc);

                    if (FindSection(allSections, TomlSectionType.GroupSetting, groupNames[i], isGroup: true, out var groupSection))
                    {
                        var groupRawProps = TomlPropertyMapper.ExtractProperties(groupSection);
                        mergedProps = MapConfigBuilder.MergeProperties(mergedProps, groupRawProps);
                    }
                }
            }

            // Apply map properties (highest priority)
            mergedProps = MapConfigBuilder.MergeProperties(mergedProps, mapProps);

            // Build extra: default → groups → map
            var extraBuilder = new ExtraConfigBuilder().Merge(defaultExtra);
            foreach (var gn in groupNames)
            {
                if (groupConfigs.TryGetValue(gn, out var gc))
                    extraBuilder.Merge(gc.ExtraConfiguration);
            }
            if (TryGetSubNode(node, "extra", out var mapExtraNode))
            {
                extraBuilder.Merge(mapExtraNode);
            }
            // Also collect separate MapExtra sections
            foreach (var (ek, et, en) in allSections)
            {
                if (et == TomlSectionType.MapExtra && string.Equals(TomlSectionClassifier.ExtractMapName(ek), mapName, StringComparison.OrdinalIgnoreCase))
                {
                    var sectionName = TomlSectionClassifier.ExtractExtraSectionName(ek);
                    MergeExtraSectionNode(extraBuilder, sectionName, en);
                }
            }

            // Apply CooldownOverride from groups
            foreach (var gn in groupNames)
            {
                if (groupConfigs.TryGetValue(gn, out var gc) && gc.MapCooldownOverride > 0)
                {
                    mergedProps.Cooldown = gc.MapCooldownOverride;
                    break; // First group's override wins
                }
            }

            var extra = extraBuilder.Build();
            var config = MapConfigBuilder.BuildMapConfig(mapName, mergedProps, extra, resolvedGroups);
            mapConfigsName[mapName] = config;

            if (config.WorkshopId != 0)
                mapConfigsWorkshopId[config.WorkshopId] = config;
        }

        return (mapConfigsName, mapConfigsWorkshopId);
    }

    private Dictionary<string, List<IMapGroupConfigOverrides>> ParseGroupOverrides(
        List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> allSections,
        Dictionary<string, MapGroupConfig> groupConfigs,
        ParsedProperties defaultProps,
        IExtraConfigAccessor defaultExtra)
    {
        var result = new Dictionary<string, List<IMapGroupConfigOverrides>>(StringComparer.OrdinalIgnoreCase);

        // Initialize result with base config (no override) for each group
        foreach (var (groupName, baseConfig) in groupConfigs)
        {
            var baseOverride = new MapGroupConfigOverrides(
                GroupConfig: baseConfig,
                OverrideConfigName: IBaseOverrideConfig.BaseConfigName,
                Enabled: true,
                ForceOverride: false,
                OverridePriority: 0,
                TargetDays: [],
                TargetTimeRanges: []);

            result[groupName] = [baseOverride];
        }

        // Collect DaySettings overrides
        foreach (var (fullKey, type, node) in allSections)
        {
            if (type != TomlSectionType.GroupDaySetting)
                continue;

            var groupName = TomlSectionClassifier.ExtractGroupName(fullKey);
            var overrideName = TomlSectionClassifier.ExtractDaySettingsName(fullKey);

            if (!groupConfigs.TryGetValue(groupName, out var baseGroupConfig))
                continue;

            var overrideProps = TomlPropertyMapper.ExtractProperties(node);

            // Merge: default → group base → override
            var mergedProps = CloneProperties(defaultProps);
            int? groupBaseCooldown = null;
            string? groupBaseCooldownDateTime = null;
            int? groupBaseNomCooldown = null;
            string? groupBaseNomCooldownDateTime = null;
            if (FindSection(allSections, TomlSectionType.GroupSetting, groupName, isGroup: true, out var groupSection))
            {
                var groupRawProps = TomlPropertyMapper.ExtractProperties(groupSection);
                groupBaseCooldown = groupRawProps.Cooldown;
                groupBaseCooldownDateTime = groupRawProps.CooldownDateTime;
                groupBaseNomCooldown = groupRawProps.NominationCooldown;
                groupBaseNomCooldownDateTime = groupRawProps.NominationCooldownDateTime;
                mergedProps = MapConfigBuilder.MergeProperties(mergedProps, groupRawProps);
            }
            mergedProps = MapConfigBuilder.MergeProperties(mergedProps, overrideProps);

            mergedProps.Cooldown = overrideProps.Cooldown ?? groupBaseCooldown;
            mergedProps.CooldownDateTime = overrideProps.CooldownDateTime ?? groupBaseCooldownDateTime;
            mergedProps.NominationCooldown = overrideProps.NominationCooldown ?? groupBaseNomCooldown;
            mergedProps.NominationCooldownDateTime = overrideProps.NominationCooldownDateTime ?? groupBaseNomCooldownDateTime;

            // Build extra for override
            var extraBuilder = new ExtraConfigBuilder().Merge(baseGroupConfig.ExtraConfiguration);
            if (TryGetSubNode(node, "extra", out var extraNode))
            {
                extraBuilder.Merge(extraNode);
            }
            // Also collect separate GroupDaySettingExtra sections
            foreach (var (ek, et, en) in allSections)
            {
                if (et == TomlSectionType.GroupDaySettingExtra &&
                    string.Equals(TomlSectionClassifier.ExtractGroupName(ek), groupName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(TomlSectionClassifier.ExtractDaySettingsName(ek), overrideName, StringComparison.OrdinalIgnoreCase))
                {
                    var sectionName = TomlSectionClassifier.ExtractExtraSectionName(ek);
                    MergeExtraSectionNode(extraBuilder, sectionName, en);
                }
            }

            var overrideConfig = MapConfigBuilder.BuildGroupConfig(groupName, mergedProps, extraBuilder.Build());

            var groupOverride = new MapGroupConfigOverrides(
                GroupConfig: overrideConfig,
                OverrideConfigName: overrideName,
                Enabled: overrideProps.Enabled ?? true,
                ForceOverride: overrideProps.ForceOverride ?? false,
                OverridePriority: overrideProps.OverridePriority ?? 0,
                TargetDays: overrideProps.TargetDays ?? [],
                TargetTimeRanges: overrideProps.TargetTimeRanges ?? []);

            if (!result.ContainsKey(groupName))
                result[groupName] = [];

            result[groupName].Add(groupOverride);
        }

        return result;
    }

    private List<IMapConfigOverrides> ParseMapOverrides(
        List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> allSections,
        string mapName,
        Models.MapConfig baseConfig,
        ParsedProperties defaultProps,
        IExtraConfigAccessor defaultExtra,
        Dictionary<string, MapGroupConfig> groupConfigs)
    {
        var overrides = new List<IMapConfigOverrides>();

        // Base config (no override)
        var baseOverride = new MapConfigOverrides(
            MapConfig: baseConfig,
            OverrideConfigName: IBaseOverrideConfig.BaseConfigName,
            Enabled: true,
            ForceOverride: false,
            OverridePriority: 0,
            TargetDays: [],
            TargetTimeRanges: []);
        overrides.Add(baseOverride);

        // Collect DaySettings overrides
        foreach (var (fullKey, type, node) in allSections)
        {
            if (type != TomlSectionType.MapDaySetting)
                continue;

            var thisMapName = TomlSectionClassifier.ExtractMapName(fullKey);
            if (!string.Equals(thisMapName, mapName, StringComparison.OrdinalIgnoreCase))
                continue;

            var overrideName = TomlSectionClassifier.ExtractDaySettingsName(fullKey);
            var overrideProps = TomlPropertyMapper.ExtractProperties(node);

            // Find the map's base section for re-merge
            var mapRawProps = FindSection(allSections, TomlSectionType.MapSetting, mapName, isGroup: false, out var mapSection)
                ? TomlPropertyMapper.ExtractProperties(mapSection)
                : new ParsedProperties();
            var groupNames = mapRawProps.GroupSettingNames ?? [];

            // Merge: default → groups → map → override
            var mergedProps = CloneProperties(defaultProps);
            for (int i = groupNames.Count - 1; i >= 0; i--)
            {
                if (FindSection(allSections, TomlSectionType.GroupSetting, groupNames[i], isGroup: true, out var groupSectionNode))
                {
                    var groupRawProps = TomlPropertyMapper.ExtractProperties(groupSectionNode);
                    mergedProps = MapConfigBuilder.MergeProperties(mergedProps, groupRawProps);
                }
            }
            mergedProps = MapConfigBuilder.MergeProperties(mergedProps, mapRawProps);
            mergedProps = MapConfigBuilder.MergeProperties(mergedProps, overrideProps);

            // Apply CooldownOverride from groups
            foreach (var gn in groupNames)
            {
                if (groupConfigs.TryGetValue(gn, out var gc) && gc.MapCooldownOverride > 0)
                {
                    mergedProps.Cooldown = gc.MapCooldownOverride;
                    break;
                }
            }

            // Build extra for override: base map extra + override extras
            var extraBuilder = new ExtraConfigBuilder().Merge(baseConfig.ExtraConfiguration);
            if (TryGetSubNode(node, "extra", out var extraNode))
            {
                extraBuilder.Merge(extraNode);
            }
            foreach (var (ek, et, en) in allSections)
            {
                if (et == TomlSectionType.MapDaySettingExtra &&
                    string.Equals(TomlSectionClassifier.ExtractMapName(ek), mapName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(TomlSectionClassifier.ExtractDaySettingsName(ek), overrideName, StringComparison.OrdinalIgnoreCase))
                {
                    var sectionName = TomlSectionClassifier.ExtractExtraSectionName(ek);
                    MergeExtraSectionNode(extraBuilder, sectionName, en);
                }
            }

            var resolvedGroups = new List<IMapGroupConfig>();
            foreach (var gn in groupNames)
            {
                if (groupConfigs.TryGetValue(gn, out var gc))
                    resolvedGroups.Add(gc);
            }

            var overrideMapConfig = MapConfigBuilder.BuildMapConfig(mapName, mergedProps, extraBuilder.Build(), resolvedGroups);

            var mapOverride = new MapConfigOverrides(
                MapConfig: overrideMapConfig,
                OverrideConfigName: overrideName,
                Enabled: overrideProps.Enabled ?? true,
                ForceOverride: overrideProps.ForceOverride ?? false,
                OverridePriority: overrideProps.OverridePriority ?? 0,
                TargetDays: overrideProps.TargetDays ?? [],
                TargetTimeRanges: overrideProps.TargetTimeRanges ?? []);
            overrides.Add(mapOverride);
        }

        // Inherit Group DaySettings to Map (if Map doesn't already have a DaySettings with the same name)
        var existingOverrideNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in overrides)
        {
            if (o.OverrideConfigName != IBaseOverrideConfig.BaseConfigName)
                existingOverrideNames.Add(o.OverrideConfigName);
        }

        var inheritMapRawProps = FindSection(allSections, TomlSectionType.MapSetting, mapName, isGroup: false, out var inheritMapSection)
            ? TomlPropertyMapper.ExtractProperties(inheritMapSection)
            : new ParsedProperties();
        var inheritGroupNames = inheritMapRawProps.GroupSettingNames ?? [];

        foreach (var groupName in inheritGroupNames)
        {
            if (!groupConfigs.ContainsKey(groupName))
                continue;

            foreach (var (fullKey, type, node) in allSections)
            {
                if (type != TomlSectionType.GroupDaySetting)
                    continue;

                var thisGroupName = TomlSectionClassifier.ExtractGroupName(fullKey);
                if (!string.Equals(thisGroupName, groupName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var overrideName = TomlSectionClassifier.ExtractDaySettingsName(fullKey);
                if (existingOverrideNames.Contains(overrideName))
                    continue;

                var inheritOverrideProps = TomlPropertyMapper.ExtractProperties(node);

                // Merge: default → groups(reverse) → map → GroupDaySetting override
                var inheritMergedProps = CloneProperties(defaultProps);
                for (int i = inheritGroupNames.Count - 1; i >= 0; i--)
                {
                    if (FindSection(allSections, TomlSectionType.GroupSetting, inheritGroupNames[i], isGroup: true, out var groupSectionNode))
                    {
                        var groupRawProps = TomlPropertyMapper.ExtractProperties(groupSectionNode);
                        inheritMergedProps = MapConfigBuilder.MergeProperties(inheritMergedProps, groupRawProps);
                    }
                }
                inheritMergedProps = MapConfigBuilder.MergeProperties(inheritMergedProps, inheritMapRawProps);
                inheritMergedProps = MapConfigBuilder.MergeProperties(inheritMergedProps, inheritOverrideProps);

                // Apply CooldownOverride from groups
                foreach (var gn in inheritGroupNames)
                {
                    if (groupConfigs.TryGetValue(gn, out var gc) && gc.MapCooldownOverride > 0)
                    {
                        inheritMergedProps.Cooldown = gc.MapCooldownOverride;
                        break;
                    }
                }

                // Build extra: map base extra → GroupDaySetting inline extra → GroupDaySettingExtra sections
                var inheritExtraBuilder = new ExtraConfigBuilder().Merge(baseConfig.ExtraConfiguration);
                if (TryGetSubNode(node, "extra", out var inheritExtraNode))
                {
                    inheritExtraBuilder.Merge(inheritExtraNode);
                }
                foreach (var (ek, et, en) in allSections)
                {
                    if (et == TomlSectionType.GroupDaySettingExtra &&
                        string.Equals(TomlSectionClassifier.ExtractGroupName(ek), groupName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(TomlSectionClassifier.ExtractDaySettingsName(ek), overrideName, StringComparison.OrdinalIgnoreCase))
                    {
                        var sectionName = TomlSectionClassifier.ExtractExtraSectionName(ek);
                        MergeExtraSectionNode(inheritExtraBuilder, sectionName, en);
                    }
                }

                var inheritResolvedGroups = new List<IMapGroupConfig>();
                foreach (var gn in inheritGroupNames)
                {
                    if (groupConfigs.TryGetValue(gn, out var gc))
                        inheritResolvedGroups.Add(gc);
                }

                var inheritOverrideMapConfig = MapConfigBuilder.BuildMapConfig(mapName, inheritMergedProps, inheritExtraBuilder.Build(), inheritResolvedGroups);

                var inheritMapOverride = new MapConfigOverrides(
                    MapConfig: inheritOverrideMapConfig,
                    OverrideConfigName: overrideName,
                    Enabled: inheritOverrideProps.Enabled ?? true,
                    ForceOverride: inheritOverrideProps.ForceOverride ?? false,
                    OverridePriority: inheritOverrideProps.OverridePriority ?? 0,
                    TargetDays: inheritOverrideProps.TargetDays ?? [],
                    TargetTimeRanges: inheritOverrideProps.TargetTimeRanges ?? []);
                overrides.Add(inheritMapOverride);
                existingOverrideNames.Add(overrideName);
            }
        }

        return overrides;
    }

    /// <summary>
    /// Recursively collects all TOML sections with their full dotted key paths.
    /// Skips leaf values (HasValueOnly) and intermediate container nodes.
    /// </summary>
    internal static void CollectSections(TomlDocumentNode node, string prefix, List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> result)
    {
        foreach (var kv in node.GetNodeEnumerator())
        {
            var keyName = kv.Key.GetString();
            var fullKey = string.IsNullOrEmpty(prefix) ? keyName : $"{prefix}.{keyName}";
            var childNode = kv.Value;

            // Skip leaf values (scalars, arrays)
            bool isLeafValue;
            try { isLeafValue = childNode.HasValueOnly; }
            catch { isLeafValue = false; }

            if (isLeafValue)
                continue;

            // Add to result unless this is an intermediate container
            if (!IsIntermediateContainer(fullKey))
            {
                var sectionType = TomlSectionClassifier.Classify(fullKey);
                result.Add((fullKey, sectionType, childNode));
            }

            // Always recurse into non-leaf nodes
            CollectSections(childNode, fullKey, result);
        }
    }

    /// <summary>
    /// A top-level section qualifies as a map config only when every scalar
    /// key is a recognized map config property and every sub-table is either
    /// "extra" or "DaySettings". Anything else (e.g. the plugin's own
    /// config.toml sections) is rejected.
    /// </summary>
    private static bool IsValidMapSection(TomlDocumentNode node, out string offendingKey)
    {
        foreach (var kv in node.GetNodeEnumerator())
        {
            var key = kv.Key.GetString();

            bool isLeafValue;
            try { isLeafValue = kv.Value.HasValueOnly; }
            catch { isLeafValue = false; }

            if (isLeafValue)
            {
                if (!TomlPropertyMapper.KnownMapSectionKeys.Contains(key))
                {
                    offendingKey = key;
                    return false;
                }
            }
            else if (key != "extra" && key != "DaySettings")
            {
                offendingKey = key;
                return false;
            }
        }

        offendingKey = string.Empty;
        return true;
    }

    /// <summary>
    /// Checks if a full key path represents an intermediate container node
    /// that should not be collected as a real section.
    /// E.g., "MapChooserSharpSettings", "MapChooserSharpSettings.Groups",
    /// "ze_test.extra", "ze_test.DaySettings", etc.
    /// </summary>
    private static bool IsIntermediateContainer(string fullKey)
    {
        if (fullKey == "MapChooserSharpSettings" || fullKey == "MapChooserSharpSettings.Groups")
            return true;

        var lastDot = fullKey.LastIndexOf('.');
        if (lastDot >= 0)
        {
            var lastSegment = fullKey.Substring(lastDot + 1);
            if (lastSegment == "extra" || lastSegment == "DaySettings")
                return true;
        }

        return false;
    }

    private static bool TryGetSubNode(TomlDocumentNode parentNode, string key, out TomlDocumentNode result)
    {
        try
        {
            var keyBytes = Encoding.UTF8.GetBytes(key);
            var candidate = parentNode[keyBytes];
            if (candidate.HasValue)
            {
                result = candidate;
                return true;
            }
        }
        catch
        {
            // Key doesn't exist or default struct
        }
        result = default;
        return false;
    }

    private static bool FindSection(
        List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> allSections,
        TomlSectionType sectionType,
        string name,
        bool isGroup,
        out TomlDocumentNode result)
    {
        foreach (var (fullKey, type, node) in allSections)
        {
            if (type != sectionType)
                continue;

            var extractedName = isGroup
                ? TomlSectionClassifier.ExtractGroupName(fullKey)
                : TomlSectionClassifier.ExtractMapName(fullKey);

            if (string.Equals(extractedName, name, StringComparison.OrdinalIgnoreCase))
            {
                result = node;
                return true;
            }
        }
        result = default;
        return false;
    }

    private static void MergeExtraSectionNode(ExtraConfigBuilder builder, string sectionName, TomlDocumentNode sectionNode)
    {
        var data = new Dictionary<string, Dictionary<string, object>>
        {
            [sectionName] = new()
        };

        foreach (var kv in sectionNode.GetNodeEnumerator())
        {
            var key = kv.Key.GetString();
            var value = ExtraConfigBuilder.ConvertToClrValue(kv.Value);
            if (value is not null)
                data[sectionName][key] = value;
        }

        var tempAccessor = new ExtraConfigAccessor(data);
        builder.Merge(tempAccessor);
    }

    private static ParsedProperties CloneProperties(ParsedProperties source)
    {
        return new ParsedProperties
        {
            MapNameAlias = source.MapNameAlias,
            MapDescription = source.MapDescription,
            WorkshopId = source.WorkshopId,
            GroupSettingNames = source.GroupSettingNames is not null ? new List<string>(source.GroupSettingNames) : null,
            CooldownOverride = source.CooldownOverride,
            IsDisabled = source.IsDisabled,
            MaxExtends = source.MaxExtends,
            MaxExtCommandUses = source.MaxExtCommandUses,
            MapTime = source.MapTime,
            ExtendTimePerExtends = source.ExtendTimePerExtends,
            MapRounds = source.MapRounds,
            ExtendRoundsPerExtends = source.ExtendRoundsPerExtends,
            OnlyNomination = source.OnlyNomination,
            MaxPlayers = source.MaxPlayers,
            MinPlayers = source.MinPlayers,
            ProhibitAdminNomination = source.ProhibitAdminNomination,
            RestrictToAllowedUsersOnly = source.RestrictToAllowedUsersOnly,
            DaysAllowed = source.DaysAllowed is not null ? new List<DayOfWeek>(source.DaysAllowed) : null,
            AllowedTimeRanges = source.AllowedTimeRanges is not null ? new List<ITimeRange>(source.AllowedTimeRanges) : null,
            Cooldown = source.Cooldown,
            CooldownDateTime = source.CooldownDateTime,
            NominationCooldown = source.NominationCooldown,
            NominationCooldownDateTime = source.NominationCooldownDateTime,
            Enabled = source.Enabled,
            ForceOverride = source.ForceOverride,
            OverridePriority = source.OverridePriority,
            TargetDays = source.TargetDays is not null ? new List<DayOfWeek>(source.TargetDays) : null,
            TargetTimeRanges = source.TargetTimeRanges is not null ? new List<ITimeRange>(source.TargetTimeRanges) : null,
            MapSelectionWeight = source.MapSelectionWeight,
            ShortGroupName = source.ShortGroupName,
            NominationLimit = source.NominationLimit,
            SearchTags = source.SearchTags is not null ? new List<string>(source.SearchTags) : null,
        };
    }

    /// <summary>
    /// The map config files that are loaded, in load order.
    /// Pattern 1: <c>maps.toml</c> alone when it exists.
    /// Pattern 2: every .toml under the directory (recursive), sorted by
    /// relative path (ordinal, '/' separators) so the order is the same on
    /// every file system. When a section is defined in more than one file,
    /// this order decides which one wins.
    /// </summary>
    internal static List<string> GetTomlFilesInLoadOrder(string configPath)
    {
        var mapsTomlPath = Path.Combine(configPath, "maps.toml");

        if (File.Exists(mapsTomlPath))
            return [mapsTomlPath];

        if (!Directory.Exists(configPath))
            return [];

        return Directory.GetFiles(configPath, "*.toml", SearchOption.AllDirectories)
            .OrderBy(f => ToSourceName(configPath, f), StringComparer.Ordinal)
            .ToList();
    }

    private static string ToSourceName(string configPath, string filePath)
        => Path.GetRelativePath(configPath, filePath).Replace('\\', '/');

    private static List<(string Source, TomlDocument Document)> LoadTomlDocuments(string configPath, List<string> warnings)
    {
        var documents = new List<(string Source, TomlDocument Document)>();

        foreach (var file in GetTomlFilesInLoadOrder(configPath))
        {
            try
            {
                var doc = CsTomlFileSerializer.Deserialize<TomlDocument>(file);
                documents.Add((ToSourceName(configPath, file), doc));
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse TOML file '{file}': {ex.Message}");
            }
        }

        return documents;
    }

    /// <summary>
    /// When the same map, group or Default section is defined more than once
    /// (usually in different files), keeps only one definition and warns:
    /// the last one in load order that has keys of its own. Without this,
    /// parts of the parser kept the first definition and others the last,
    /// mixing settings from both.
    /// A file that only holds a sub-section (e.g. <c>[ze_x.DaySettings.Night]</c>)
    /// still yields an implicit, key-less <c>[ze_x]</c> table; such tables
    /// never replace a definition with keys, so DaySettings / extra can live
    /// in their own file. Sub-sections themselves are collected from every
    /// file as before.
    /// </summary>
    private List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> DeduplicateTopLevelSections(
        List<(string FullKey, TomlSectionType Type, TomlDocumentNode Node)> allSections,
        List<string> sectionSources)
    {
        var definitions = new Dictionary<(TomlSectionType Type, string Name), List<int>>(new SectionIdentityComparer());

        for (int i = 0; i < allSections.Count; i++)
        {
            var (fullKey, type, _) = allSections[i];

            // Only the table itself ([ze_x], [MapChooserSharpSettings.Groups.G]);
            // unknown sub-tables classified the same way are left to the
            // validation below, as before.
            string? name = type switch
            {
                TomlSectionType.Default => "Default",
                TomlSectionType.GroupSetting when IsGroupTable(fullKey) => TomlSectionClassifier.ExtractGroupName(fullKey),
                TomlSectionType.MapSetting when !fullKey.Contains('.') => fullKey,
                _ => null,
            };

            if (name is null)
                continue;

            if (!definitions.TryGetValue((type, name), out var indexes))
                definitions[(type, name)] = indexes = [];

            indexes.Add(i);
        }

        var dropped = new HashSet<int>();
        foreach (var ((type, name), indexes) in definitions)
        {
            if (indexes.Count < 2)
                continue;

            var withKeys = indexes.Where(i => HasOwnKeys(allSections[i].Node)).ToList();
            int kept = withKeys.Count > 0 ? withKeys[^1] : indexes[^1];

            foreach (int i in indexes)
            {
                if (i != kept)
                    dropped.Add(i);
            }

            if (withKeys.Count < 2)
                continue;

            string label = type switch
            {
                TomlSectionType.Default => "[MapChooserSharpSettings.Default]",
                TomlSectionType.GroupSetting => $"Group [MapChooserSharpSettings.Groups.{name}]",
                _ => $"Map [{name}]",
            };
            var sources = withKeys.Select(i => sectionSources[i]).ToList();

            Warnings.Add($"{label} is defined {withKeys.Count} times ({string.Join(", ", sources)}); " +
                         $"only the last one ({sources[^1]}) is used");
        }

        if (dropped.Count == 0)
            return allSections;

        return allSections.Where((_, i) => !dropped.Contains(i)).ToList();
    }

    // Same leaf test as CollectSections: a key with a value (not a sub-table).
    private static bool HasOwnKeys(TomlDocumentNode node)
    {
        foreach (var kv in node.GetNodeEnumerator())
        {
            bool isLeafValue;
            try { isLeafValue = kv.Value.HasValueOnly; }
            catch { isLeafValue = false; }

            if (isLeafValue)
                return true;
        }

        return false;
    }

    private static bool IsGroupTable(string fullKey)
        => fullKey.Length > GroupsKeyPrefix.Length
           && fullKey.StartsWith(GroupsKeyPrefix, StringComparison.Ordinal)
           && fullKey.IndexOf('.', GroupsKeyPrefix.Length) < 0;

    private const string GroupsKeyPrefix = "MapChooserSharpSettings.Groups.";

    private sealed class SectionIdentityComparer : IEqualityComparer<(TomlSectionType Type, string Name)>
    {
        public bool Equals((TomlSectionType Type, string Name) x, (TomlSectionType Type, string Name) y)
            => x.Type == y.Type && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);

        public int GetHashCode((TomlSectionType Type, string Name) obj)
            => HashCode.Combine(obj.Type, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    internal record MapConfigParsingResult(
        Dictionary<string, IReadOnlyCollection<IMapGroupConfigOverrides>> MapGroupSettings,
        Dictionary<string, IReadOnlyCollection<IMapConfigOverrides>> MapConfigsNameMapping,
        Dictionary<long, IReadOnlyCollection<IMapConfigOverrides>> MapConfigsWorkshopIdMapping) : IMapConfigParsingResult
    {
        public Dictionary<string, IReadOnlyCollection<IMapGroupConfigOverrides>> MapGroupSettings { get; } =
            MapGroupSettings;

        public Dictionary<string, IReadOnlyCollection<IMapConfigOverrides>> MapConfigsNameMapping { get; } =
            MapConfigsNameMapping;

        public Dictionary<long, IReadOnlyCollection<IMapConfigOverrides>> MapConfigsWorkshopIdMapping { get; } =
            MapConfigsWorkshopIdMapping;
    }
}
