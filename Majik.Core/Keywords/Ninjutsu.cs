using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.49 — ninjutsu, one mechanism for every card that prints it
/// (<c>KeywordBinder</c> adds it from the keyword line).
/// <para>"Ninjutsu [cost]" is an activated ability that works only while the
/// card is in a player's hand: "[Cost], Reveal this card from your hand,
/// Return an unblocked attacking creature you control to its owner's hand:
/// Put this card onto the battlefield from your hand tapped and attacking"
/// (CR 702.49a). It is activated, paid and resolved like any other activated
/// ability (CR 602): offered from the hand with the priority actions
/// (<see cref="ActivationZone"/>), its creature chosen at the cost prompt
/// (<see cref="ReturnUnblockedAttackerCost"/>), put on the stack, and open to
/// responses.</para>
/// <list type="bullet">
/// <item>An attacking creature is unblocked only once blockers are declared
/// (CR 509.1h), so the ability can be activated from the declare blockers
/// step on, and never by returning a blocked attacker.</item>
/// <item>The card enters attacking the player or planeswalker the returned
/// creature was attacking (CR 702.49c), through
/// <see cref="EntersAttacking"/>: it was never declared as an attacker, so
/// nothing triggers on it attacking (CR 508.4).</item>
/// <item>The card is still in the hand while the ability is on the stack. If
/// it has left by the time the ability resolves, nothing happens (CR 400.7,
/// 702.49a: "from your hand").</item>
/// <item>Commander ninjutsu (CR 702.49d) is the same ability, which also
/// works while the card is in the command zone.</item>
/// </list>
/// </summary>
public static class Ninjutsu
{
    /// <summary>The printed name of the ability.</summary>
    public const string Keyword = "Ninjutsu";

    /// <summary>The printed name of the variant that also works from the
    /// command zone (CR 702.49d).</summary>
    public const string CommanderKeyword = "Commander ninjutsu";

    /// <summary>
    /// The ninjutsu ability of <paramref name="card"/> for
    /// <paramref name="cost"/>. <paramref name="commander"/>: commander
    /// ninjutsu, which also works from the command zone (CR 702.49d).
    /// </summary>
    public static ActivatedAbility Build(Permanent card, Player owner, ManaCost cost, bool commander = false)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(cost);

        var label = $"{(commander ? CommanderKeyword : Keyword)} {cost.ToBraceString()}";
        var enters = new Effect(
            $"{label}: put this card onto the battlefield tapped and attacking",
            ctx => PutAttackingAsync(ctx, commander));
        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: [new ManaCostCost(cost), new ReturnUnblockedAttackerCost(card)],
            effects: [enters],
            // #4156 — a card the engine does not implement is not played, by
            // this way either (it is a card's own way onto the battlefield,
            // like a cast).
            canActivateCheck: () => Majik.Core.CardData.CardImplementation.IsPlayable(card, out _),
            rebindSafe: true)
        {
            Label = label,
            ActivatedFrom = ZoneType.Hand,
            AlsoActivatedFrom = commander ? ZoneType.Command : null,
            // Legal after combat damage too (the creature is still an
            // unblocked attacker until combat ends), but the card would
            // arrive after the damage it came to deal: a bot does not.
            WouldChangeSomething = _ => !CombatMembershipRegistryProvider.Current.CombatDamageDealt,
        };
    }

    /// <summary>The ninjutsu ability of <paramref name="card"/>, if it has one.</summary>
    public static ActivatedAbility? Of(ICard card) =>
        card?.Abilities.OfType<ActivatedAbility>().FirstOrDefault(IsNinjutsu);

    /// <summary>Whether <paramref name="ability"/> is a ninjutsu ability
    /// ("whenever you activate a ninjutsu ability"; the bot's scoring).</summary>
    public static bool IsNinjutsu(IActivatedAbility ability) =>
        ability?.Costs.OfType<ReturnUnblockedAttackerCost>().Any() == true;

    // CR 702.49c — "Put this card onto the battlefield from your hand tapped
    // and attacking": the same player or planeswalker the returned creature
    // was attacking.
    private static async ValueTask PutAttackingAsync(ResolutionContext ctx, bool commander)
    {
        if (ctx.Source is not { } card || ctx.Controller is not { } controller) return;
        // CR 400.7 — only the object whose ability was activated, still where
        // the ability puts it from.
        if (ctx.SourceHasLeft(card)) return;
        if (card.Zone != ZoneType.Hand && !(commander && card.Zone == ZoneType.Command)) return;
        var from = card.Zone;
        var zones = ResolvingGame.Zones(ctx, Majik.Core.Services.ZoneServiceRegistry.Get(controller));
        if (zones is null) return;

        await EntersAttacking.PutAsync(
            ctx, card,
            () => zones.MoveCard(card, from, ZoneType.Battlefield, controller),
            tapped: true,
            defender: ctx.CostReturn?.Attacked).ConfigureAwait(false);
    }
}
