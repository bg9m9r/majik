using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Hostile Investigator — {3}{B} Creature — Ogre Rogue Detective 4/3.
///   "When this creature enters, target opponent discards a card.
///    Whenever one or more players discard one or more cards, investigate.
///    This ability triggers only once each turn."
///
/// The discarding player chooses the card (CR 701.9b). "Triggers only once
/// each turn" is of this object (CR 400.7) and is spent as it triggers:
/// <see cref="CardBuildContext.FlagForThisTurn(Majik.Core.Cards.ICard)"/>.
/// </summary>
[CardName("Hostile Investigator")]
public static class HostileInvestigatorFactory
{
    public const string CardName = "Hostile Investigator";
    public const string Slug = "hostile-investigator";

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Shape(ctx.Owner);
        Wire(card, ctx.Owner, ctx.FlagForThisTurn(card));
        return card;
    }

    /// <summary>The card with no game: nothing resets "this turn".</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = Shape(owner);
        Wire(card, owner, new TurnFlag());
        return card;
    }

    private static Creature Shape(Player owner) =>
        (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);

    private static void Wire(Permanent card, Player owner, TurnFlag investigatedThisTurn)
    {
        TriggeredAbility? enters = null;
        var discard = new Effect(
            $"{CardName}: ETB — target opponent discards a card (CR 701.9)",
            async rc =>
            {
                if (ContextOpponents.Target(enters?.ChosenTargets, rc.You(card)) is not { } opponent) return;
                await EachPlayer.DiscardAsync(rc, new[] { opponent }).ConfigureAwait(false);
            });

        enters = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { discard },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[] { TargetRequest.For(TargetSpec.Opponent()) });
        card.AddAbility(enters);

        var anyDiscard = BatchedTriggerCondition.On<DiscardedEvent>((_, _) =>
        {
            if (investigatedThisTurn.IsSet) return false;
            investigatedThisTurn.Set();
            return true;
        });

        var investigate = Effect.WithContext(
            $"{CardName}: a discard happened — investigate (CR 701.16, once each turn)",
            rc => Fx.Investigate(rc.You(card), ResolvingGame.Zones(rc, null)));

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: anyDiscard,
            effects: new IEffect[] { investigate },
            activeZones: new[] { ZoneType.Battlefield }));
    }
}
