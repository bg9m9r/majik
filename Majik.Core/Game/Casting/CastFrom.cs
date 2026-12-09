using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.3 — whether a rule or effect lets a player with priority cast this
/// card from where it is, this way: the one judge of it (#5142). A player casts
/// from their own hand; from anywhere else only under a permission
/// (<see cref="PlayPermissions.Casts"/>) or an ability of the card (flashback,
/// CR 702.34a; escape, CR 702.138a). An alternative cost is a price, not a
/// permission (CR 118.9): the one proposed must be the price a permission or
/// ability names, and no cost object is trusted to say where its card may be.
/// <para>Whether a card has the cost proposed at all is <see cref="CastCosts"/>'
/// question, a step later (CR 601.2b).</para>
/// <para>Asked by <see cref="ProposeTheSpell"/>, so by the priority offer's dry
/// run and by every proposed cast alike. A cast an effect makes while it
/// resolves (cascade, suspend; CR 608.2g) does not come here: the effect is its
/// permission and chose the card.</para>
/// </summary>
internal static class CastFrom
{
    /// <summary>Why the caster may not cast the proposed card from where it
    /// is for the proposed cost, or null.</summary>
    public static string? WhyNot(CastProposal proposal, GameContext game)
    {
        var (card, caster, alternative) = (proposal.Card, proposal.Caster, proposal.Alternative);

        // CR 903.8 — from a command zone a player casts only their own
        // commander; no effect that casts while resolving gives that either.
        if (card.Zone == ZoneType.Command && !PlayPermissions.MayCastFromCommandZone(card, caster))
        {
            return $"Cannot cast {card.Name}: only your own commander is cast from the command zone (CR 903.8).";
        }

        // CR 601.3e — from a library only because a continuous effect grants it
        // (Mystic Forge, Bolas's Citadel).
        if (card.Zone == ZoneType.Library && !LibraryTopPlayPermissions.MayCastTopCard(caster, card))
        {
            return $"Cannot cast {card.Name}: no effect lets you cast it from the top of your library (CR 601.3e).";
        }

        // CR 702.102a — fuse: only a split card cast from the hand may be cast
        // as both halves.
        if (alternative is SplitCardCastCost { Fused: true } && !Holds(caster.Zones.Hand.GetCards(), card))
        {
            return $"Cannot cast {card.Name} fused: both halves are cast only from your hand (CR 702.102a).";
        }

        if (!proposal.WithPriority) return null;

        // CR 400.3 — the cards in a hand are their owner's: being in the
        // caster's own is the whole permission.
        if (Holds(caster.Zones.Hand.GetCards(), card)) return null;

        var permitted = PlayPermissions.Casts(caster, game.AllPlayers, game.ActivePlayer, game.TurnNumber, asCast: true)
            .Where(p => ReferenceEquals(p.Card, card));
        foreach (var way in permitted)
        {
            // A permission that names no price casts the card as from the
            // hand, so for any cost of its own (CR 118.9a).
            if (way.Cost is null ? IsAPriceAlone(alternative) : CastCosts.SamePrice(way.Cost, alternative)) return null;
        }

        return CastCosts.IsOwnGraveyardWay(card, caster, alternative)
            ? null
            : $"Cannot cast {card.Name}: it is not in your hand and no effect or ability lets you cast it from where it is (CR 601.3).";
    }

    // The costs that stand for a permission or a zone of their own: none of
    // them is a price of a card cast as from the hand.
    private static bool IsAPriceAlone(IAlternativeCost? alternative) => alternative is not (
        FlashbackAlternativeCost or EscapeAlternativeCost or MadnessAlternativeCost
        or CastFromExileAlternativeCost or ExileCastAlternativeCost
        or GraveyardCastAlternativeCost or GraveyardNonOwnerCastAlternativeCost);

    // The object itself, not one that answers to the same id.
    private static bool Holds(IEnumerable<ICard> cards, ICard card) =>
        cards.Any(c => ReferenceEquals(c, card));
}
