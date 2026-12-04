using System;
using System.Collections.Generic;
using System.Linq;
using MapChooserSharpMS.Modules.MapCycle.Services.Interfaces;
using MapChooserSharpMS.Modules.MapVote.Interfaces;
using MapChooserSharpMS.Modules.MapVote.Models;
using MapChooserSharpMS.Modules.Nomination.Interfaces;
using MapChooserSharpMS.Modules.PluginConfig.Interfaces;
using MapChooserSharpMS.Shared.Nomination;
using Microsoft.Extensions.DependencyInjection;

namespace MapChooserSharpMS.Modules.Nomination.Services;

/// <summary>
/// Simulates the vote candidate pick performed by
/// MapVoteControllingService.BuildNominatedCandidates, so that nomination-side
/// features (!nomlist ordering / vote slot overflow notification) stay 1:1
/// with the order maps actually enter the vote.
/// Keep this in sync when changing the pick logic on the MapVote side.
/// </summary>
internal sealed class NominationVoteSlotService(IServiceProvider provider)
{
    private IMcsPluginConfigProvider? _configProvider;
    private IMcsInternalMapExtendService? _extendService;
    private IMcsInternalNominationManager? _nominationManager;

    private IMcsPluginConfigProvider ConfigProvider =>
        _configProvider ??= provider.GetRequiredService<IMcsPluginConfigProvider>();

    private IMcsInternalMapExtendService ExtendService =>
        _extendService ??= provider.GetRequiredService<IMcsInternalMapExtendService>();

    private IMcsInternalNominationManager NominationManager =>
        _nominationManager ??= provider.GetRequiredService<IMcsInternalNominationManager>();

    /// <summary>
    /// Map slots available in the next vote, mirroring the placeholder option
    /// of BuildNominatedCandidates: an RTV vote always has Don't Change, a
    /// scheduled vote has Extend while the extend budget remains.
    /// Once a vote has been initiated (countdown or voting) its kind is known;
    /// before that the next vote is assumed to be the scheduled one, so a
    /// later RTV with the extend budget used up still has one slot fewer.
    /// </summary>
    public int GetAvailableMapSlots()
    {
        int maxElements = ConfigProvider.PluginConfig.VoteConfig.MaxMenuElements;
        bool hasPlaceholder = IsRtvVoteInitiated() || ExtendService.ExtendsLeft > 0;
        return hasPlaceholder ? maxElements - 1 : maxElements;
    }

    private bool IsRtvVoteInitiated()
        => provider.GetService<IMcsInternalVoteController>()?.MapVoteManager.CurrentVote
            is MapVoteInformation { IsRtvVote: true };

    /// <summary>
    /// Whether at least one nomination that could enter the vote would be
    /// dropped for lack of slots. Nominations below
    /// MinNominationCountForVote never enter the vote and are not counted.
    /// </summary>
    public bool IsOverflowing()
        => NominationManager.NominatedMaps.Values.Count(QualifiesForVote) > GetAvailableMapSlots();

    private static bool QualifiesForVote(IMcsNominationData nomination)
        => nomination.IsForceNominated
           || nomination.NominationParticipants.Count >=
           nomination.MapConfig.NominationConfig.MinNominationCountForVote;

    /// <summary>
    /// Splits the current nominations, in pick order (admin nominations
    /// first, then community nominations by participant count), into the
    /// entries that would enter the vote right now and the ones that would
    /// not (over capacity or below MinNominationCountForVote).
    /// </summary>
    public (List<IMcsNominationData> Included, List<IMcsNominationData> Excluded) SplitByPickOrder()
    {
        var nominations = NominationManager.NominatedMaps.Values.ToList();

        var ordered = nominations
            .Where(n => n.IsForceNominated)
            .Concat(nominations
                .Where(n => !n.IsForceNominated)
                .OrderByDescending(n => n.NominationParticipants.Count))
            .ToList();

        int slots = GetAvailableMapSlots();
        var included = new List<IMcsNominationData>();
        var excluded = new List<IMcsNominationData>();

        foreach (var nomination in ordered)
        {
            if (QualifiesForVote(nomination) && included.Count < slots)
                included.Add(nomination);
            else
                excluded.Add(nomination);
        }

        return (included, excluded);
    }
}
