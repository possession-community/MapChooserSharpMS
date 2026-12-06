using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using MapChooserSharpMS.Modules.Nomination.Models;
using MapChooserSharpMS.Modules.Nomination.Services;
using MapChooserSharpMS.Shared.Nomination;
using Xunit;

namespace MapChooserSharpMS.Tests.Nomination;

public class NominationPickOrderTests
{
    private static readonly string[] MapNames =
        ["alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel"];

    private static McsNominationData Nominate(string mapName, int participants, bool isAdmin = false)
    {
        var data = new McsNominationData(new McsMapListSorterTests.FakeMapConfig { MapName = mapName })
        {
            IsForceNominated = isAdmin,
        };

        for (int i = 0; i < participants; i++)
            data.Participants.Add(i);

        return data;
    }

    // Same storage as InternalNominationManager: its enumeration order is not
    // the insertion order, which is what made equal counts look random.
    private static IEnumerable<IMcsNominationData> Store(IEnumerable<McsNominationData> nominations)
    {
        var dict = new ConcurrentDictionary<string, IMcsNominationData>();
        foreach (var n in nominations)
            dict.TryAdd(n.MapConfig.MapName, n);
        return dict.Values;
    }

    private static List<string> Names(IEnumerable<IMcsNominationData> nominations)
        => nominations.Select(n => n.MapConfig.MapName).ToList();

    [Fact]
    public void Community_SameCount_KeepsNominationOrder()
    {
        var stored = Store(MapNames.Select(m => Nominate(m, 1)).ToList());

        Assert.Equal(MapNames, Names(NominationPickOrder.CommunityNominations(stored)));
    }

    [Fact]
    public void Community_SameCount_KeepsNominationOrder_WhenInsertedInReverse()
    {
        var nominations = MapNames.Reverse().Select(m => Nominate(m, 1)).ToList();

        Assert.Equal(MapNames.Reverse(), Names(NominationPickOrder.CommunityNominations(Store(nominations))));
    }

    [Fact]
    public void Community_HigherCountFirst_ThenNominationOrder()
    {
        var nominations = new[]
        {
            Nominate("alpha", 1),
            Nominate("bravo", 2),
            Nominate("charlie", 1),
            Nominate("delta", 3),
            Nominate("echo", 2),
        };

        Assert.Equal(
            ["delta", "bravo", "echo", "alpha", "charlie"],
            Names(NominationPickOrder.CommunityNominations(Store(nominations))));
    }

    [Fact]
    public void All_AdminFirstInNominationOrder_ThenCommunity()
    {
        var nominations = new[]
        {
            Nominate("alpha", 1),
            Nominate("bravo", 0, isAdmin: true),
            Nominate("charlie", 5),
            Nominate("delta", 1, isAdmin: true),
            Nominate("echo", 1),
        };

        Assert.Equal(
            ["bravo", "delta", "charlie", "alpha", "echo"],
            Names(NominationPickOrder.All(Store(nominations))));
    }

    [Fact]
    public void AdminAndCommunity_SplitMatchesAll()
    {
        var stored = Store(new[]
        {
            Nominate("alpha", 2),
            Nominate("bravo", 0, isAdmin: true),
            Nominate("charlie", 2),
        }).ToList();

        var split = NominationPickOrder.AdminNominations(stored)
            .Concat(NominationPickOrder.CommunityNominations(stored));

        Assert.Equal(Names(NominationPickOrder.All(stored)), Names(split));
    }
}
