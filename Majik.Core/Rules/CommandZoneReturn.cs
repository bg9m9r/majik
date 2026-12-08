using Majik.Core.Decisions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Rules;

/// <summary>
/// CR 903.9 — a commander's owner may put it into the command zone: instead of
/// their hand or library (CR 903.9b, a replacement effect,
/// <see cref="Majik.Core.Effects.CommanderReturnReplacement"/>) or from a
/// graveyard or exile it was just put into (CR 903.9a and 704.6d, a state-based
/// action, <see cref="Sba.Checks.CommanderReturnCheck"/>).
/// <para>
/// Both ask the owner here, and nowhere else: this is the one place the
/// question is put to a seat, so the decisions channel (structural step 8.1)
/// replaces one call. The owner is asked whoever controlled the object, and
/// the game never answers for them: a seat that seats a person asks the
/// person; a bot answers by its own policy.
/// </para>
/// </summary>
public static class CommandZoneReturn
{
    /// <summary>CR 903.9b — the question when <paramref name="commander"/>
    /// would be put into its owner's hand or library.</summary>
    public static string QuestionInsteadOf(string commander, ZoneType destination) =>
        $"Put {commander} into the command zone instead of {Words(destination)}?";

    /// <summary>CR 903.9a — the question when <paramref name="commander"/> has
    /// been put into a graveyard or into exile.</summary>
    public static string QuestionFrom(string commander, ZoneType zone) =>
        $"Put {commander} into the command zone from {Words(zone)}?";

    private static string Words(ZoneType zone) => zone switch
    {
        ZoneType.Hand => "your hand",
        ZoneType.Library => "your library",
        ZoneType.Graveyard => "your graveyard",
        ZoneType.Exile => "exile",
        _ => zone.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Ask <paramref name="owner"/> <paramref name="question"/> about their
    /// commander. True: into the command zone. A player with no seat (a
    /// position nobody plays) is not asked and nothing is chosen for them: the
    /// commander goes, or stays, where it would without this rule.
    /// </summary>
    internal static async ValueTask<bool> AskOwnerAsync(
        Player owner, ICard commander, string question, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(commander);
        var decisions = PlayerDecisions.Of(owner);
        if (!decisions.IsSeated(owner)) return false;
        // The one yes/no call site. A bot answers a neutral optional choice
        // with yes: the command zone.
        return await decisions.Ask(new YesNo(
            owner, new DecisionContext(DecisionReason.May, question) { SourceName = NameOf(commander) }), ct)
            .ConfigureAwait(false);
    }

    /// <summary>CR 903.3 — the commander card's own name: a face-down object
    /// is still that card, and the question is its owner's.</summary>
    internal static string NameOf(ICard commander)
    {
        for (var depth = 0; depth < 4 && Services.ZoneService.StandsFor(commander) is { } real; depth++) commander = real;
        return commander.Name;
    }

    /// <summary>The owner of the commander <paramref name="card"/> is: the
    /// player of <paramref name="commander"/>'s record, seated in the card's
    /// game. Null when that player is not in the game any more.</summary>
    internal static Player? OwnerOf(CommanderInfo commander, ICard card)
    {
        var owner = card.Owner;
        return owner is { HasLost: false } && owner.Id == commander.Owner ? owner : null;
    }
}
