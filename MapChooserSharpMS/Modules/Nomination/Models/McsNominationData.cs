using System.Collections.Generic;
using System.Threading;
using MapChooserSharpMS.Shared.MapConfig;
using MapChooserSharpMS.Shared.Nomination;

namespace MapChooserSharpMS.Modules.Nomination.Models;

internal sealed class McsNominationData(IMapConfig mapConfig)
    : IMcsNominationData
{
    private static long _lastCreationOrder;

    public IMapConfig MapConfig { get; } = mapConfig;

    internal HashSet<int> Participants { get; } = new();

    IReadOnlySet<int> IMcsNominationData.NominationParticipants => Participants;

    public bool IsForceNominated { get; internal set; } = false;

    /// <summary>
    /// Monotonic stamp taken when this entry is created. Breaks ties between
    /// nominations with the same participant count (earlier entry first).
    /// The nomination dictionary itself has no stable enumeration order.
    /// </summary>
    internal long CreationOrder { get; } = Interlocked.Increment(ref _lastCreationOrder);
}
