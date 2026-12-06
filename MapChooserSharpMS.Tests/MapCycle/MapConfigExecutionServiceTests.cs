using System.Collections.Generic;
using System.IO;
using System.Linq;
using MapChooserSharpMS.Modules.MapCycle.Services;
using MapChooserSharpMS.Modules.PluginConfig.Enums;
using Xunit;

namespace MapChooserSharpMS.Tests.MapCycle;

public class MapConfigExecutionServiceTests
{
    private static string[] Files(params string[] names)
        => names.Select(n => Path.Combine("cfg", "mcsms", "maps", n + ".cfg")).ToArray();

    private static List<string> Names(List<string> paths)
        => paths.Select(Path.GetFileNameWithoutExtension).ToList()!;

    [Fact]
    public void ExactMatch_MatchesOnlyExactFileName()
    {
        var files = Files("de_dust2", "de_", "dust");

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.ExactMatch);

        Assert.Equal(["de_dust2"], Names(result));
    }

    [Fact]
    public void StartWithMatch_ExecutesShortestFirst_ExactLast()
    {
        var files = Files("de_dust2", "de_", "de_dust", "cs_");

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.StartWithMatch);

        Assert.Equal(["de_", "de_dust", "de_dust2"], Names(result));
    }

    [Fact]
    public void PartialMatch_ExecutesExactMatchLast()
    {
        var files = Files("de_dust2", "dust", "de_");

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.PartialMatch);

        Assert.Equal(["de_", "dust", "de_dust2"], Names(result));
        Assert.Equal("de_dust2", Names(result).Last());
    }

    [Fact]
    public void PartialMatch_ExactMatchLast_RegardlessOfInputOrder()
    {
        var files = Files("de_dust2", "e_dust", "st2", "de_dust");

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.PartialMatch);

        Assert.Equal("de_dust2", Names(result).Last());
        Assert.Equal(["st2", "e_dust", "de_dust", "de_dust2"], Names(result));
    }

    [Fact]
    public void Match_IgnoresDirectoryNames_MatchesByFileNameOnly()
    {
        string[] files =
        [
            Path.Combine("cfg", "mcsms", "maps", "ze", "de_dust2.cfg"),
            Path.Combine("cfg", "mcsms", "maps", "de_dust2_sub", "de_.cfg"),
            Path.Combine("cfg", "mcsms", "maps", "de_dust2", "unrelated.cfg"),
        ];

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.StartWithMatch);

        Assert.Equal(["de_", "de_dust2"], Names(result));
    }

    [Fact]
    public void SameLength_OrderedByFileName_RegardlessOfInputOrder()
    {
        // "de_", "st2" and "ust" are all 3 characters long and part of the map name.
        var a = MapConfigExecutionService.MatchCfgFiles(Files("ust", "de_", "st2", "de_dust2"), "de_dust2", McsMapConfigExecutionType.PartialMatch);
        var b = MapConfigExecutionService.MatchCfgFiles(Files("st2", "de_dust2", "ust", "de_"), "de_dust2", McsMapConfigExecutionType.PartialMatch);

        Assert.Equal(["de_", "st2", "ust", "de_dust2"], Names(a));
        Assert.Equal(Names(a), Names(b));
    }

    [Fact]
    public void SameName_InDifferentSubfolders_OrderedByPath()
    {
        string[] files =
        [
            Path.Combine("cfg", "mcsms", "maps", "z", "de_.cfg"),
            Path.Combine("cfg", "mcsms", "maps", "a", "de_.cfg"),
            Path.Combine("cfg", "mcsms", "maps", "m", "de_.cfg"),
        ];

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.StartWithMatch);

        Assert.Equal(
            ["a", "m", "z"],
            result.Select(p => Path.GetFileName(Path.GetDirectoryName(p))).ToList());
    }

    [Fact]
    public void GroupCfgs_InGroupOrder_SameNameByPath()
    {
        string[] files =
        [
            Path.Combine("cfg", "mcsms", "groups", "z", "Easy.cfg"),
            Path.Combine("cfg", "mcsms", "groups", "Hard.cfg"),
            Path.Combine("cfg", "mcsms", "groups", "a", "easy.cfg"),
            Path.Combine("cfg", "mcsms", "groups", "Other.cfg"),
        ];

        var result = MapConfigExecutionService.MatchGroupCfgFiles(files, ["Hard", "Easy"]);

        Assert.Equal(
            [
                ("Hard", Path.Combine("cfg", "mcsms", "groups", "Hard.cfg")),
                ("Easy", Path.Combine("cfg", "mcsms", "groups", "a", "easy.cfg")),
                ("Easy", Path.Combine("cfg", "mcsms", "groups", "z", "Easy.cfg")),
            ],
            result);
    }

    [Fact]
    public void MatchIsCaseInsensitive()
    {
        var files = Files("DE_DUST2");

        var result = MapConfigExecutionService.MatchCfgFiles(files, "de_dust2", McsMapConfigExecutionType.PartialMatch);

        Assert.Equal(["DE_DUST2"], Names(result));
    }
}
