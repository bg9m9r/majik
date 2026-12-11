using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2b — the costs a player may announce for this cast: the one judge of
/// them (#5147). An alternative cost (CR 118.9: one at most, given
/// by a rule or effect) must be one the card has, or the price a permission
/// names (<see cref="PlayPermissions.Casts"/>), at that price. A proposed
/// additional cost (CR 118.8) must be an optional one the card has (kicker,
/// CR 702.33a). A cost the chosen way of casting requires (a flashback's
/// sacrifice, CR 702.34a) is added here, whatever the proposal carried.
/// <para>A proposed cost object is a claim: its price, and a condition it was
/// built with, count only when the card or the game says the same. A kind
/// of cost no case here names is refused.</para>
/// <para>Asked by <see cref="AnnounceChoices"/>, so by the dry run and by every
/// proposed cast alike, one an effect makes while it resolves included
/// (CR 608.2g, #5211). A permission is a way for a player with priority, and a
/// cast without paying the mana cost takes no other alternative cost
/// (CR 118.9a): only the choice of face.</para>
/// </summary>
internal static class CastCosts
{
    /// <summary>Why the proposed costs are not ones this cast may be announced
    /// with, or null.</summary>
    /// <param name="announced">The additional costs of the cast beyond the ones
    /// the spell prints: those its way of casting requires, then the optional
    /// ones proposed.</param>
    public static string? WhyNot(
        CastProposal proposal, GameContext game, out IReadOnlyList<IAdditionalCost> announced)
    {
        announced = proposal.Offered;
        if (!proposal.WithPriority && !proposal.WhileResolving) return null;
        var (card, caster, alternative) = (proposal.Card, proposal.Caster, proposal.Alternative);

        if (proposal.WithoutPayingManaCost)
        {
            if (!IsWithoutPaying(alternative, card))
            {
                return $"Cannot cast {card.Name}: it is cast without paying its mana cost, so no other "
                    + "alternative cost can be paid (CR 118.9a).";
            }
        }
        else if (alternative is not null && !IsGiven(alternative, proposal, game))
        {
            return $"Cannot cast {card.Name}: nothing gives it the cost \"{alternative.Description}\" (CR 118.9, 601.2b).";
        }

        var required = new List<IAdditionalCost>();
        if (alternative is FlashbackAlternativeCost flashback
            && AddFlashbackCosts(flashback, card, caster, required) is { } unpayable)
        {
            return unpayable;
        }

        // CR 118.8 — the card's own "cast from your graveyard by …".
        if (alternative is GraveyardCastAlternativeCost { PaysPrintedCost: true }
            && card is Card { PrintedGraveyardCastCost: { } clause }
            && AdditionalCostSentence.Parse(clause, caster.Game?.Services.EventBus) is { } printedCosts)
        {
            required.AddRange(printedCosts);
        }

        var optional = proposal.Offered.ToList();
        // A proposal may name a required cost itself: it is that one, paid once.
        foreach (var cost in required)
        {
            var at = optional.FindIndex(o => IsSameRequiredCost(cost, o));
            if (at < 0) continue;
            if (cost is SacrificeBasicLandCost land) land.ChoosePermanents(Chosen(optional[at]));
            optional.RemoveAt(at);
        }

        // Each is announced once; splice once for each card spliced (CR 702.47a).
        var taken = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < optional.Count; i++)
        {
            var proposed = optional[i];
            var own = proposed is SpliceOntoArcaneCost splice
                ? SpliceOf(splice, card, caster)
                : IsOptionalCostOf(proposed, card) ? proposed : null;
            if (own is null || !taken.Add(own is SpliceOntoArcaneCost s ? s.SplicedCard : own.GetType()))
            {
                return $"Cannot cast {card.Name}: it has no additional cost \"{proposed.Description}\" to pay (CR 118.8, 601.2b).";
            }
            optional[i] = own;
        }

        announced = [.. required, .. optional];
        return null;
    }

    /// <summary>CR 702.34a / 702.138a — whether <paramref name="alternative"/>
    /// is the card's own flashback or escape, printed or given to it, for a card
    /// in its caster's graveyard.</summary>
    public static bool IsOwnGraveyardWay(ICard card, Player caster, IAlternativeCost? alternative)
    {
        if (card is not Card concrete || !caster.Zones.Graveyard.GetCards().Any(c => ReferenceEquals(c, card)))
        {
            return false;
        }
        return alternative switch
        {
            FlashbackAlternativeCost flashback =>
                flashback.AlternativeManaCost.Equals(PrintedCastCosts.Flashback(concrete)?.ManaCost)
                || flashback.AlternativeManaCost.Equals(concrete.RuntimeFlashbackCost),
            EscapeAlternativeCost escape => PrintedCastCosts.Escapes(concrete).Any(e =>
                e.Cost.ExileFromGraveyardCount == escape.ExileFromGraveyardCount
                && e.Cost.AlternativeManaCost.Equals(escape.AlternativeManaCost)),
            _ => false,
        };
    }

    /// <summary>A permission's cost is built again at each reading, so it is
    /// matched by what it charges.</summary>
    public static bool SamePrice(IAlternativeCost permitted, IAlternativeCost? proposed) =>
        proposed is not null
        && proposed.GetType() == permitted.GetType()
        && proposed.AlternativeManaCost.Equals(permitted.AlternativeManaCost)
        && (permitted is not GraveyardCastAlternativeCost graveyard
            || graveyard.SameRidersAs((GraveyardCastAlternativeCost)proposed));

    // CR 118.9a — the effect's price of nothing, for the card or one face of it.
    private static bool IsWithoutPaying(IAlternativeCost? proposed, ICard card) => proposed switch
    {
        CastFromExileAlternativeCost free => free.AlternativeManaCost.IsZero,
        CastTransformedCost transformed => transformed.ConditionsHold(card, null!),
        RoomDoorCastCost { WithoutPayingManaCost: true } door => card is Card c && ReferenceEquals(c.PrintedDefinition, door.Print),
        SplitCardCastCost { WithoutPayingManaCost: true, Fused: false } split => IsHalfOf(split, card),
        AdventureAlternativeCost { WithoutPayingManaCost: true } adventure => IsAdventureOf(adventure, card),
        _ => false,
    };

    private static bool IsHalfOf(SplitCardCastCost split, ICard card) =>
        SplitCards.For(card) is { } spec && spec.Equals(split.Spec);

    private static bool IsAdventureOf(AdventureAlternativeCost adventure, ICard card) =>
        card is Card concrete && adventure.Spec is { } spec && spec.Equals(concrete.AdventureSpec);

    // CR 118.9 — whether a permission or the card itself gives this cost.
    // Where the card may be cast from is CastFrom's question (CR 601.3).
    private static bool IsGiven(IAlternativeCost proposed, CastProposal proposal, GameContext game)
    {
        var (card, caster) = (proposal.Card, proposal.Caster);
        if (!proposal.WhileResolving
            && PlayPermissions.Casts(caster, game.AllPlayers, game.ActivePlayer, game.TurnNumber, asCast: true)
            .Any(way => ReferenceEquals(way.Card, card) && way.Cost is { } price && SamePrice(price, proposed)))
        {
            return true;
        }

        if (card is not Card concrete) return false;
        return proposed switch
        {
            FlashbackAlternativeCost or EscapeAlternativeCost => IsOwnGraveyardWay(card, caster, proposed),
            // CR 709.3 / 702.102a — a half of the split card, or both with
            // fuse, which is a cast from the hand.
            RoomDoorCastCost door => !door.WithoutPayingManaCost && door.ConditionsHold(card, caster),
            SplitCardCastCost split => !split.WithoutPayingManaCost && IsHalfOf(split, card)
                && (!split.Fused || (split.Spec.Fuse && !proposal.WhileResolving)),
            // CR 715.3 — its own adventure.
            AdventureAlternativeCost adventure => !adventure.WithoutPayingManaCost && IsAdventureOf(adventure, card),
            CastConvertedCost converted => converted.CanCastFor(card, caster),
            // CR 702.74a
            EvokeAlternativeCost evoke => PrintedCastCosts.Evokes(card, caster).Any(own =>
                own.AlternativeManaCost.Equals(evoke.AlternativeManaCost)
                && own.PitchColor == evoke.PitchColor
                && ReferenceEquals(own.ExiledCard, evoke.ExiledCard)),
            // CR 702.118a — and "an opponent lost life" read of real opponents.
            SpectacleAlternativeCost spectacle => spectacle.AlternativeManaCost.Equals(PrintedCastCosts.SpectacleCost(card))
                && spectacle.Opponents.All(o => !ReferenceEquals(o, caster) && game.AllPlayers.Contains(o)),
            PrintedAlternativeCost printed => printed.Spec.Equals(concrete.PrintedAlternativeCost),
            PitchAlternativeCost pitch => PitchAltCostProbe.DefaultLookup(card) is { } own
                && own.RequiredColor == pitch.RequiredColor
                && own.LifeCost == pitch.LifeCost
                && own.OnlyIfNotYourTurn == pitch.OnlyIfNotYourTurn,
            // CR 702.94a
            MiracleAlternativeCost miracle => miracle.AlternativeManaCost.Equals(concrete.RuntimeMiracleCost),
            EnergyAlternativeCost energy => EnergyAltCostProbe.DefaultLookup(card) == energy.EnergyAmount,
            // CR 702.96a
            OverloadAlternativeCost overload => overload.AlternativeManaCost.Equals(OverloadAltCostProbe.DefaultLookup(card)),
            // The discards are the game's count, not the proposed cost's.
            DiscardedThisTurnAlternativeCost discarded => concrete.PrintedDiscardedThisTurnCost is { } text
                && discarded.AlternativeManaCost.Equals(ManaCost.Parse(text))
                && game.TurnState?.DiscardsByPlayer(caster) > 0,
            // CR 107.4f — the card's own Phyrexian symbols paid with life.
            PhyrexianManaAlternativeCost phyrexian => IsPhyrexianPriceOf(concrete, phyrexian),
            _ => false,
        };
    }

    private static bool IsPhyrexianPriceOf(Card card, PhyrexianManaAlternativeCost proposed)
    {
        if (card.ManaCost?.Contains("/P", StringComparison.OrdinalIgnoreCase) != true) return false;
        var own = PhyrexianManaAlternativeCost.ForPrintedCost(ManaCost.Parse(card.ManaCost));
        return own.LifeCost == proposed.LifeCost && own.AlternativeManaCost.Equals(proposed.AlternativeManaCost);
    }

    // CR 118.8 — the optional additional costs a player may announce.
    private static bool IsOptionalCostOf(IAdditionalCost cost, ICard card) => cost switch
    {
        // CR 702.33a / 702.33c
        KickerAdditionalCost kicker => ReferenceEquals(kicker.Card, card)
            && kicker.KickerCost.Equals(PrintedCastCosts.Kicker(card)?.KickerCost),
        MultikickerAdditionalCost multikicker => ReferenceEquals(multikicker.Card, card)
            && multikicker.PerKickCost.Equals(MultikickerAltCostProbe.DefaultLookup(card)),
        // CR 702.51a / 702.126a
        ConvokeAdditionalCost convoke => ReferenceEquals(convoke.Source, card) && HasPaymentKeyword(card, "Convoke"),
        ImproviseAdditionalCost improvise => ReferenceEquals(improvise.Source, card) && HasPaymentKeyword(card, "Improvise"),
        _ => false,
    };

    // CR 702.47a — splice is the ability of a card in the caster's hand. The
    // cost, and the text it adds to the spell, are read from that card: a
    // proposed splice only says which card.
    private static SpliceOntoArcaneCost? SpliceOf(SpliceOntoArcaneCost proposed, ICard spell, Player caster)
    {
        if (proposed.SplicedCard is not Card { PrintedSplice: { } own } spliced
            || ReferenceEquals(spliced, spell)
            || !ReferenceEquals(proposed.ArcaneTarget, spell)
            || !own.Cost.Equals(proposed.SpliceCost)
            || !caster.Zones.Hand.GetCards().Any(c => ReferenceEquals(c, spliced)))
        {
            return null;
        }
        return new SpliceOntoArcaneCost(spell, spliced, own.Cost, own.Effects);
    }

    private static bool HasPaymentKeyword(ICard card, string keyword) =>
        TotalCostPayments.KindsOn(card).Any(k => string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase));

    // CR 702.34a — the parts of the printed flashback cost that are not mana. A
    // flashback an effect gives the card has none of them.
    private static string? AddFlashbackCosts(
        FlashbackAlternativeCost flashback, ICard card, Player caster, List<IAdditionalCost> into)
    {
        if (card is not Card concrete
            || flashback.AlternativeManaCost.Equals(concrete.RuntimeFlashbackCost)
            || PrintedCastCosts.Flashback(concrete) is not { } printed)
        {
            return null;
        }

        var events = caster.Game?.Services.EventBus;
        if (printed.SacrificeBasicLandSubtype is { } subtype)
        {
            var land = caster.Zones.Battlefield.GetCards().FirstOrDefault(c =>
                ReferenceEquals(c.Controller, caster)
                && CurrentTypes.HasType(c, CardType.Land) && CurrentTypes.HasSubtype(c, subtype));
            if (land is null) return $"Cannot pay additional cost: sacrifice a {subtype}";
            into.Add(new SacrificeBasicLandCost(land, subtype, events));
        }
        if (printed.SacrificeACreature) into.Add(new SacrificeACreatureAdditionalCost(events));
        if (printed.TapUntappedWhiteCreatures > 0)
        {
            into.Add(new TapWhiteCreaturesAdditionalCost(printed.TapUntappedWhiteCreatures));
        }
        return null;
    }

    private static bool IsSameRequiredCost(IAdditionalCost required, IAdditionalCost proposed) => required switch
    {
        SacrificeBasicLandCost land => proposed is SacrificeBasicLandCost other
            && other.RequiredSubtype == land.RequiredSubtype,
        SacrificeACreatureAdditionalCost => proposed is SacrificeACreatureAdditionalCost,
        TapWhiteCreaturesAdditionalCost tap => proposed is TapWhiteCreaturesAdditionalCost other
            && other.Count == tap.Count,
        _ => false,
    };

    // The land a proposal named for the sacrifice, kept as its first answer.
    private static IReadOnlyList<Permanent> Chosen(IAdditionalCost proposed) =>
        proposed is SacrificeBasicLandCost { Target: Permanent target } ? [target] : [];
}
