using System;
using System.Linq;
using MapChooserSharpMS.Modules.Audit.Collectors;
using MapChooserSharpMS.Tests.Nomination;
using Xunit;

namespace MapChooserSharpMS.Tests.Audit;

public class NominationAuditCollectorTests
{
    private static McsMapListSorterTests.FakeMapConfig Map(string name) => new() { MapName = name };

    [Fact]
    public void Switch_ClosesThePlayersPreviousCommunityNomination()
    {
        var collector = new NominationAuditCollector("srv");
        collector.OnNomination(Map("de_a"), 100UL, "user", DateTime.UtcNow);
        collector.OnNomination(Map("de_a"), 200UL, "user", DateTime.UtcNow);

        var closed = collector.OnNominatorSwitched(100UL, "de_b");

        var record = Assert.Single(closed);
        Assert.Equal("de_a", record.MapName);
        Assert.Equal(100UL, record.NominatorSteamId);
        Assert.Equal("cancelled_by_self", record.NominationResult);

        // The other player's record for de_a is still pending.
        var remaining = collector.OnNominationCancelled("de_a", "cancelled_by_admin", null);
        Assert.Equal([200UL], remaining.Select(r => r.NominatorSteamId));
    }

    [Fact]
    public void Cancel_WithUserType_LeavesTheAdminRecord()
    {
        // A player-admin both nominated de_a as a player and force-added it.
        var collector = new NominationAuditCollector("srv");
        collector.OnNomination(Map("de_a"), 100UL, "user", DateTime.UtcNow);
        collector.OnNomination(Map("de_a"), 100UL, "admin", DateTime.UtcNow);

        var closed = collector.OnNominationCancelled("de_a", "cancelled_by_self", 100UL, nominationType: "user");

        Assert.Equal(["user"], closed.Select(r => r.NominationType));
        var remaining = collector.OnNominationCancelled("de_a", "cancelled_by_admin", null);
        Assert.Equal(["admin"], remaining.Select(r => r.NominationType));
    }

    [Fact]
    public void Switch_LeavesAdminNominationsAndTheNewMapAlone()
    {
        var collector = new NominationAuditCollector("srv");
        collector.OnNomination(Map("de_admin"), 100UL, "admin", DateTime.UtcNow);
        collector.OnNomination(Map("de_b"), 100UL, "user", DateTime.UtcNow);

        Assert.Empty(collector.OnNominatorSwitched(100UL, "de_b"));
    }
}
