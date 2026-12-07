using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.49a — the part of a ninjutsu cost that is not mana: "Reveal this
/// card from your hand, Return an unblocked attacking creature you control to
/// its owner's hand." The creature is the player's choice
/// (<see cref="IChooseCardsCost"/>, asked before anything is paid, CR 602.2b)
/// among their attacking creatures that are unblocked
/// (<see cref="CombatMembershipRegistry.IsUnblocked"/>), so the cost cannot
/// be paid before blockers are declared (CR 509.1h) or with a blocked
/// attacker. Paying it removes the creature from combat (CR 506.4) and
/// records what it was attacking (<see cref="Record"/>), which the ability
/// reads as it resolves (CR 702.49c).
/// </summary>
public sealed class ReturnUnblockedAttackerCost : ICost, IChooseCardsCost, IRemovesPermanentCost, IRecordsReturnedAttacker, IRebindableCost
{
    private readonly ICard _revealed;

    /// <param name="revealed">The card with the ability, revealed as the cost is paid.</param>
    public ReturnUnblockedAttackerCost(ICard revealed)
    {
        _revealed = revealed ?? throw new ArgumentNullException(nameof(revealed));
    }

    public string Description => "return an unblocked attacking creature you control to its owner's hand";

    public int CardCount => 1;

    public BotIntent ChoiceIntent => BotIntent.None;

    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public ReturnedAttacker? Record { get; private set; }

    /// <summary>The player's unblocked attacking creatures, the one a bot
    /// gives up first leading: a card before a token (a token returned to a
    /// hand is gone, CR 111.7), then the least power.</summary>
    public IReadOnlyList<ICard> EligibleCards(Player player)
    {
        if (player == null) return Array.Empty<ICard>();
        var combat = CombatMembershipRegistryProvider.Current;
        return combat.Attacking()
            .Where(p => p.Zone == ZoneType.Battlefield
                && ReferenceEquals(p.Controller, player)
                && combat.IsUnblocked(p))
            .OrderBy(p => p.IsToken)
            .ThenBy(p => p.GetEffectivePower())
            .ThenBy(p => p.InstanceId)
            .ToList<ICard>();
    }

    /// <summary>CR 702.49a, 702.49d — the card is revealed from its owner's
    /// hand (or is their commander in the command zone), and they control an
    /// unblocked attacking creature.</summary>
    public bool CanPay(Player player) =>
        player != null
        && ReferenceEquals(_revealed.Owner, player)
        && _revealed.Zone is ZoneType.Hand or ZoneType.Command
        && EligibleCards(player).Count > 0;

    public ICost RebindTo(object oldSource, object newSource) =>
        ReferenceEquals(oldSource, _revealed) && newSource is ICard card ? new ReturnUnblockedAttackerCost(card) : this;

    public void Pay(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        // CR 602.2b — the creature the player chose (refused when none was
        // chosen among two or more: the cost never chooses for the player).
        var returned = (Permanent)Majik.Core.Costs.ChosenCards.Resolve(this, player)[0];
        ChosenCards = null;
        Record = new ReturnedAttacker(returned, returned.Ref, CombatMembershipRegistryProvider.Current.AttackedBy(returned));

        Majik.Core.Events.EventBusRegistry.Get(player)?.Publish(
            new Majik.Core.Events.CardRevealedEvent(_revealed, player, _revealed.Zone, "ninjutsu"));
        // CR 506.4 — leaving the battlefield removes it from combat.
        Majik.Core.Primitives.Fx.BounceToHand(returned, Majik.Core.Services.ZoneServiceRegistry.Get(player));
    }
}

/// <summary>CR 702.49c — the attacking creature a ninjutsu cost returned: the
/// card, the object of it that was attacking, and the player or planeswalker
/// that object was attacking (null when the combat did not record one).</summary>
public sealed record ReturnedAttacker(Permanent Card, ObjectRef Object, object? Attacked);

/// <summary>A cost that returns an attacking creature and says which.</summary>
public interface IRecordsReturnedAttacker
{
    /// <summary>What the cost returned the last time it was paid; null before
    /// that. An activation keeps its own copy
    /// (<see cref="Majik.Core.Abilities.ResolutionContext.CostReturn"/>).</summary>
    ReturnedAttacker? Record { get; }
}
