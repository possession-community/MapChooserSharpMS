using System;
using System.IO;
using System.Linq;
using MapChooserSharpMS.Modules.MapConfig.Services;
using Xunit;

namespace MapChooserSharpMS.Tests.MapConfig.Integration;

public class FileLoadingTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MapConfigParsingService _service = new();

    public FileLoadingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mcs_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void ParseConfigs_SingleMapsToml_LoadsCorrectly()
    {
        var toml = """
            [MapChooserSharpSettings.Default]
            MaxExtends = 3
            MapTime = 20

            [ze_file_test]
            MaxExtends = 5
            """;
        File.WriteAllText(Path.Combine(_tempDir, "maps.toml"), toml);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        Assert.True(result!.MapConfigsNameMapping.ContainsKey("ze_file_test"));
        Assert.Equal(5, result.MapConfigsNameMapping["ze_file_test"].First().MapConfig.MaxExtends);
    }

    [Fact]
    public void ParseConfigs_MultipleTomlFiles_AllLoaded()
    {
        var defaults = """
            [MapChooserSharpSettings.Default]
            MaxExtends = 3
            """;
        var maps = """
            [ze_map_a]
            MaxExtends = 5

            [ze_map_b]
            MaxExtends = 7
            """;

        File.WriteAllText(Path.Combine(_tempDir, "defaults.toml"), defaults);
        File.WriteAllText(Path.Combine(_tempDir, "maps_config.toml"), maps);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        Assert.True(result!.MapConfigsNameMapping.ContainsKey("ze_map_a"));
        Assert.True(result.MapConfigsNameMapping.ContainsKey("ze_map_b"));
    }

    [Fact]
    public void ParseConfigs_EmptyDirectory_ReturnsNull()
    {
        var result = _service.ParseConfigs(_tempDir);

        Assert.Null(result);
    }

    [Fact]
    public void ParseConfigs_NonexistentPath_ReturnsNull()
    {
        var result = _service.ParseConfigs(Path.Combine(_tempDir, "nonexistent"));

        Assert.Null(result);
    }

    [Fact]
    public void ParseConfigs_SubdirectoryTomlFiles_LoadedRecursively()
    {
        var subDir = Path.Combine(_tempDir, "subdir");
        Directory.CreateDirectory(subDir);

        var defaults = """
            [MapChooserSharpSettings.Default]
            MaxExtends = 3
            """;
        var maps = """
            [ze_sub_map]
            MaxExtends = 10
            """;

        File.WriteAllText(Path.Combine(_tempDir, "defaults.toml"), defaults);
        File.WriteAllText(Path.Combine(subDir, "sub_maps.toml"), maps);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        Assert.True(result!.MapConfigsNameMapping.ContainsKey("ze_sub_map"));
        Assert.Equal(10, result.MapConfigsNameMapping["ze_sub_map"].First().MapConfig.MaxExtends);
    }

    [Fact]
    public void ParseConfigs_MapsTomlTakesPriority_OtherFilesIgnored()
    {
        var mapsToml = """
            [MapChooserSharpSettings.Default]
            MaxExtends = 3

            [ze_maps_toml]
            MaxExtends = 5
            """;
        var otherToml = """
            [ze_other]
            MaxExtends = 10
            """;

        File.WriteAllText(Path.Combine(_tempDir, "maps.toml"), mapsToml);
        File.WriteAllText(Path.Combine(_tempDir, "other.toml"), otherToml);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        // Only maps.toml should be loaded
        Assert.True(result!.MapConfigsNameMapping.ContainsKey("ze_maps_toml"));
        Assert.False(result.MapConfigsNameMapping.ContainsKey("ze_other"));
    }

    // ================================================================
    // Load order and duplicate sections across files
    // ================================================================

    [Fact]
    public void GetTomlFilesInLoadOrder_SortsByRelativePath()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "sub"));
        File.WriteAllText(Path.Combine(_tempDir, "sub", "c.toml"), "");
        File.WriteAllText(Path.Combine(_tempDir, "b.toml"), "");
        File.WriteAllText(Path.Combine(_tempDir, "a.toml"), "");

        var files = MapConfigParsingService.GetTomlFilesInLoadOrder(_tempDir)
            .Select(f => Path.GetRelativePath(_tempDir, f).Replace('\\', '/'))
            .ToList();

        Assert.Equal(["a.toml", "b.toml", "sub/c.toml"], files);
    }

    [Fact]
    public void GetTomlFilesInLoadOrder_MapsTomlOnly()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.toml"), "");
        File.WriteAllText(Path.Combine(_tempDir, "maps.toml"), "");

        var file = Assert.Single(MapConfigParsingService.GetTomlFilesInLoadOrder(_tempDir));
        Assert.Equal("maps.toml", Path.GetFileName(file));
    }

    [Fact]
    public void ParseConfigs_DuplicateMap_LastFileWins_AndWarns()
    {
        // Written in reverse so creation order does not decide the result.
        File.WriteAllText(Path.Combine(_tempDir, "z.toml"), "[ze_dup]\nMaxExtends = 7\n");
        Directory.CreateDirectory(Path.Combine(_tempDir, "sub"));
        File.WriteAllText(Path.Combine(_tempDir, "sub", "a.toml"), "[ze_dup]\nMaxExtends = 5\nMapTime = 30\n");

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        var config = result!.MapConfigsNameMapping["ze_dup"].First().MapConfig;
        Assert.Equal(7, config.MaxExtends);
        Assert.NotEqual(30, config.MapTime); // nothing is merged from sub/a.toml

        var warning = Assert.Single(_service.Warnings, w => w.Contains("[ze_dup]"));
        Assert.Contains("sub/a.toml, z.toml", warning);
    }

    [Fact]
    public void ParseConfigs_DuplicateGroup_MapsUseTheSameDefinitionAsTheGroup()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a_groups.toml"), """
            [MapChooserSharpSettings.Groups.Dup]
            MaxExtends = 4
            """);
        File.WriteAllText(Path.Combine(_tempDir, "b_groups.toml"), """
            [MapChooserSharpSettings.Groups.Dup]
            MaxExtends = 6
            """);
        File.WriteAllText(Path.Combine(_tempDir, "c_maps.toml"), """
            [ze_grouped]
            GroupSettings = ["Dup"]
            """);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        // Before: the map merged the first definition (4), the group object kept the last.
        Assert.Equal(6, result!.MapConfigsNameMapping["ze_grouped"].First().MapConfig.MaxExtends);
        Assert.Contains(_service.Warnings, w => w.Contains("Groups.Dup") && w.Contains("b_groups.toml"));
    }

    [Fact]
    public void ParseConfigs_DuplicateDefault_LastFileWins()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.toml"), "[MapChooserSharpSettings.Default]\nMaxExtends = 3\n");
        File.WriteAllText(Path.Combine(_tempDir, "b.toml"), "[MapChooserSharpSettings.Default]\nMaxExtends = 9\n");
        File.WriteAllText(Path.Combine(_tempDir, "c.toml"), "[ze_plain]\nMapTime = 20\n");

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        Assert.Equal(9, result!.MapConfigsNameMapping["ze_plain"].First().MapConfig.MaxExtends);
        Assert.Contains(_service.Warnings, w => w.Contains("MapChooserSharpSettings.Default"));
    }

    [Fact]
    public void ParseConfigs_SubSectionOnlyFile_DoesNotReplaceTheDefinition()
    {
        // ze_split_days.toml sorts after ze_split.toml ('.' < '_') and holds
        // only a DaySettings sub-section, i.e. an implicit, key-less [ze_split].
        File.WriteAllText(Path.Combine(_tempDir, "ze_split.toml"), "[ze_split]\nMaxExtends = 5\n");
        File.WriteAllText(Path.Combine(_tempDir, "ze_split_days.toml"), """
            [ze_split.DaySettings.Night]
            TargetDays = ["saturday"]
            MaxExtends = 1
            """);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        var overrides = result!.MapConfigsNameMapping["ze_split"];
        Assert.Equal(5, overrides.First().MapConfig.MaxExtends);
        Assert.Equal(2, overrides.Count);
        Assert.Equal(1, overrides.Last().MapConfig.MaxExtends);
        Assert.DoesNotContain(_service.Warnings, w => w.Contains("[ze_split]"));
    }

    [Fact]
    public void ParseConfigs_GroupDaySettingsInOwnFile_DoesNotReplaceTheGroup()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a_groups.toml"), """
            [MapChooserSharpSettings.Groups.Split]
            MaxExtends = 4
            """);
        File.WriteAllText(Path.Combine(_tempDir, "b_group_days.toml"), """
            [MapChooserSharpSettings.Groups.Split.DaySettings.Weekend]
            TargetDays = ["sunday"]
            MaxExtends = 8
            """);
        File.WriteAllText(Path.Combine(_tempDir, "c_maps.toml"), """
            [ze_in_split]
            GroupSettings = ["Split"]
            """);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        Assert.Equal(4, result!.MapConfigsNameMapping["ze_in_split"].First().MapConfig.MaxExtends);
        Assert.DoesNotContain(_service.Warnings, w => w.Contains("Groups.Split"));
    }

    [Fact]
    public void ParseConfigs_UnknownSubTable_StillRejectsTheMap()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.toml"), """
            [ze_bad]
            MaxExtends = 5

            [ze_bad.unknown]
            Foo = 1
            """);

        var result = _service.ParseConfigs(_tempDir);

        Assert.NotNull(result);
        Assert.False(result!.MapConfigsNameMapping.ContainsKey("ze_bad"));
        Assert.DoesNotContain(_service.Warnings, w => w.Contains("defined"));
    }
}
