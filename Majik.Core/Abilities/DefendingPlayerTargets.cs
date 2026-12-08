using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 508.5, 802.2a — target requirements about "defending player", for a
/// triggered ability's <c>targetRequestsFor</c>: each firing's candidates are
/// those of its own defending player (<see cref="TriggeredAbility.DefendingPlayer"/>),
/// when the targets are chosen (CR 603.3d) and again as it resolves (CR
/// 608.2b). With no defending player there is nothing to target.
/// </summary>
public static class DefendingPlayerTargets
{
    /// <summary>"target creature defending player controls".</summary>
    public static Func<TriggeredAbility, IReadOnlyList<TargetRequest>> Creature(BotIntent intent) =>
        fired => One("target creature defending player controls", intent, fired,
            static defender => defender.Zones.Battlefield.GetCards()
                .Where(static c => c is Permanent permanent && permanent.IsEffectivelyCreature()));

    /// <summary>"target card from defending player's graveyard".</summary>
    public static Func<TriggeredAbility, IReadOnlyList<TargetRequest>> GraveyardCard(BotIntent intent) =>
        fired => One("target card from defending player's graveyard", intent, fired,
            static defender => defender.Zones.Graveyard.GetCards());

    private static IReadOnlyList<TargetRequest> One(
        string phrase, BotIntent intent, TriggeredAbility fired, Func<Player, IEnumerable<ICard>> theirs) =>
    [
        TargetRequest.For(
            new TargetSpec(
                Selector.Custom(_ => fired.DefendingPlayer is { } defender
                    ? theirs(defender).Cast<object>().ToList()
                    : []),
                1, 1, TargetRules.None)
            {
                Description = phrase,
            },
            intent),
    ];
}
