using System.Collections.Generic;
using System.Linq;
using MapChooserSharpMS.Modules.Nomination.Models;
using MapChooserSharpMS.Shared.Nomination;

namespace MapChooserSharpMS.Modules.Nomination.Services;

/// <summary>
/// The order in which nominations are picked into the map vote. Shared by the
/// vote itself (MapVoteControllingService.BuildNominatedCandidates) and by
/// !nomlist / the slot overflow notification (NominationVoteSlotService), so
/// both always agree.
///
/// 1. Admin nominations, in the order they were created.
/// 2. Community nominations, by participant count (descending); equal counts
///    in the order they were created.
/// </summary>
internal static class NominationPickOrder
{
    public static List<IMcsNominationData> AdminNominations(IEnumerable<IMcsNominationData> nominations)
        => nominations
            .Where(n => n.IsForceNominated)
            .OrderBy(CreationOrder)
            .ToList();

    public static List<IMcsNominationData> CommunityNominations(IEnumerable<IMcsNominationData> nominations)
        => nominations
            .Where(n => !n.IsForceNominated)
            .OrderByDescending(n => n.NominationParticipants.Count)
            .ThenBy(CreationOrder)
            .ToList();

    public static List<IMcsNominationData> All(IEnumerable<IMcsNominationData> nominations)
    {
        var snapshot = nominations.ToList();
        return [.. AdminNominations(snapshot), .. CommunityNominations(snapshot)];
    }

    // Entries not created by MCS have no stamp; keep them after stamped ones.
    private static long CreationOrder(IMcsNominationData nomination)
        => nomination is McsNominationData data ? data.CreationOrder : long.MaxValue;
}
