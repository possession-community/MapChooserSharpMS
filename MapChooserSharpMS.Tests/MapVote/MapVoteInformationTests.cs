using System;
using System.Collections.Generic;
using System.Linq;
using MapChooserSharpMS.Modules.MapVote.Models;
using MapChooserSharpMS.Shared.MapVote;
using Sharp.Shared.Units;
using Xunit;

namespace MapChooserSharpMS.Tests.MapVote;

public class MapVoteInformationTests
{
    private static (MapVoteInformation Session, MapVoteOption[] Options) CreateSession(int seed, params string[] names)
    {
        var session = new MapVoteInformation { TieBreakRandom = new Random(seed) };
        var options = names.Select(n => new MapVoteOption(n, null)).ToArray();
        session.SetVoteOptions(options.Cast<IMapVoteOption>().ToList());
        return (session, options);
    }

    private static void Vote(MapVoteInformation session, MapVoteOption option, params int[] slots)
    {
        foreach (int slot in slots)
            Assert.True(session.AddVote(new PlayerSlot((byte)slot), option));
    }

    [Fact]
    public void GetTopVotedOption_NoVotes_ReturnsNull()
    {
        var (session, _) = CreateSession(0, "extend", "de_a");

        Assert.Null(session.GetTopVotedOption());
    }

    [Fact]
    public void GetTopVotedOption_SingleTop_AlwaysWins()
    {
        for (int seed = 0; seed < 50; seed++)
        {
            var (session, o) = CreateSession(seed, "extend", "de_a", "de_b");
            Vote(session, o[0], 0);
            Vote(session, o[2], 1, 2);

            Assert.Same(o[2], session.GetTopVotedOption());
        }
    }

    [Fact]
    public void GetTopVotedOption_Tie_PicksEitherTiedOption_IncludingPlaceholder()
    {
        var winners = new HashSet<string>();

        for (int seed = 0; seed < 50; seed++)
        {
            var (session, o) = CreateSession(seed, "extend", "de_a", "de_b");
            Vote(session, o[0], 0, 1);
            Vote(session, o[1], 2);
            Vote(session, o[2], 3, 4);

            var top = session.GetTopVotedOption();
            Assert.NotNull(top);
            Assert.Contains(top.MapName, new[] { "extend", "de_b" });
            winners.Add(top.MapName);
        }

        // The placeholder placed first no longer wins every tie.
        Assert.Equal(new HashSet<string> { "extend", "de_b" }, winners);
    }
}
