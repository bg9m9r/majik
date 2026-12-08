using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Api;

/// <summary>
/// One way to cast one card (CR 601.2b: the player announces which
/// alternative cost, if any, they will pay). Carries the engine objects the
/// cast needs; <see cref="ToDto"/> is what the client sees.
/// </summary>
internal sealed record CastOption(
    string Id,
    ICard Card,
    ZoneType Zone,
    string Kind,
    ManaCost ManaCost,
    string Label,
    IAlternativeCost? Alternative,
    IReadOnlyList<IAdditionalCost>? Additional,
    bool? BackFace = null)
{
    public CastOptionDto ToDto() =>
        new(Id, Card.InstanceId, Zone.ToString(), Kind, CastOptions.Braces(ManaCost), Label);
}

/// <summary>
/// Enumerates the ways the priority player could cast each card, before
/// feasibility (timing, cost, targets: <see cref="PriorityLegalActions"/>
/// filters). Ids are unique per card and stable across replays (they name a
/// way, plus the pitched card's id for a pitch cost).
/// </summary>
internal static class CastOptions
{
    public const string NormalKind = "Normal";
    public const string FlashbackKind = "Flashback";
    public const string PitchKind = "Pitch";
    /// <summary>CR 118.9 — cast for the card's printed "You may [cost] rather
    /// than pay this spell's mana cost". One option; what the cost takes
    /// (cards from hand, permanents) is asked as the spell is cast.</summary>
    public const string AlternativeKind = "Alternative";
    public const string AlternativeId = "alternative";
    public const string FromExileKind = "FromExile";
    /// <summary>CR 601.3 — cast from a graveyard because an effect allows
    /// it.</summary>
    public const string FromGraveyardKind = "FromGraveyard";
    /// <summary>CR 118.9 — cast from the top of the library by paying what the
    /// permission asks instead of the mana cost. A library-top cast for the
    /// card's own costs has the same kinds as from the hand.</summary>
    public const string FromLibraryTopKind = "FromLibraryTop";
    /// <summary>The back face of a modal double-faced card in hand: a land
    /// face is played, a spell face is cast.</summary>
    public const string BackFaceKind = "BackFace";
    /// <summary>CR 702.62a — suspend the card from hand (exile it with time
    /// counters); a special action, not a cast (CR 116.2f).</summary>
    public const string SuspendKind = "Suspend";
    public const string SuspendId = "suspend";
    /// <summary>CR 702.33 — cast with the kicker paid.</summary>
    public const string KickedKind = "Kicked";
    /// <summary>CR 702.74 — cast for the evoke cost.</summary>
    public const string EvokeKind = "Evoke";
    /// <summary>CR 702.118 — cast for the spectacle cost.</summary>
    public const string SpectacleKind = "Spectacle";
    /// <summary>One half of a split card (CR 709.3).</summary>
    public const string SplitHalfKind = "SplitHalf";
    /// <summary>Both halves of a split card with fuse (CR 702.102).</summary>
    public const string FuseKind = "Fuse";
    /// <summary>An adventurer card's adventure (CR 715.3).</summary>
    public const string AdventureKind = "Adventure";

    /// <summary>CR 702.138 — cast from the graveyard for the escape cost.</summary>
    public const string EscapeKind = "Escape";
    public const string EscapeId = "escape";
    /// <summary>An escape cost an effect gives the card (Underworld Breach).</summary>
    public const string GrantedEscapeId = "escape-granted";

    public const string NormalId = "normal";
    public const string FlashbackId = "flashback";
    public const string GrantedFlashbackId = "flashback-granted";
    public const string FromExileId = PlayPermissions.ExileWayId;
    public const string BackFaceId = "back-face";
    public const string SplitLeftId = "split-left";
    public const string SplitRightId = "split-right";
    public const string FuseId = "fuse";
    public const string AdventureId = "adventure";
    public const string PitchIdPrefix = "pitch:";
    public const string KickedId = "kicked";
    public const string EvokeId = "evoke";
    public const string SpectacleId = "spectacle";
    /// <summary>An evoke that exiles a card from hand: the prefix plus that card's instance id.</summary>
    public const string EvokeIdPrefix = "evoke:";

    /// <summary>Brace form ("{2}{R}"); "{0}" for a cost of no mana.</summary>
    public static string Braces(ManaCost cost) =>
        cost.ToBraceString() is { Length: > 0 } braced ? braced : "{0}";

    private static string LowerFirst(string text) =>
        text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    public static IEnumerable<CastOption> Candidates(Player self, GameContext ctx)
    {
        foreach (var card in self.Zones.Hand.GetCards())
        {
            if (card.HasType(CardType.Land)) continue;
            foreach (var option in FromHand(card, self, ctx))
            {
                if (WithTotalCost(option, self, ctx) is { } priced) yield return priced;
            }
        }
        foreach (var card in self.Zones.Graveyard.GetCards())
        {
            foreach (var option in FromGraveyard(card, self))
            {
                if (WithTotalCost(option, self, ctx) is { } priced) yield return priced;
            }
        }
        foreach (var option in Permitted(self, ctx))
        {
            if (WithTotalCost(option, self, ctx) is { } priced) yield return priced;
        }
    }

    /// <summary>
    /// CR 601.3 — the casts an effect permits from outside the hand
    /// (<see cref="PlayPermissions.Casts"/>): the top of the library, a
    /// graveyard, exile.
    /// </summary>
    internal static IEnumerable<CastOption> Permitted(Player self, GameContext ctx) =>
        PlayPermissions.Casts(self, ctx.AllPlayers, ctx.ActivePlayer, ctx.TurnNumber)
            .SelectMany(permitted => From(permitted, self, ctx));

    private static IEnumerable<CastOption> From(PermittedCast permitted, Player self, GameContext ctx)
    {
        var card = permitted.Card;
        if (permitted.Cost is not { } cost)
        {
            // The card's own costs, as from the hand (CR 118.9a). Casting
            // another face, and suspend (not a cast), stay with the hand; a
            // commander's back spell face is cast from the command zone too
            // (CR 903.8, 712.8a).
            var command = permitted.Zone == ZoneType.Command;
            var from = command ? "from the command zone" : "from the top of your library";
            foreach (var option in FromHand(card, self, ctx))
            {
                if (option.Kind is SuspendKind || option.Alternative is IFaceCastCost) continue;
                if (option.Kind is BackFaceKind
                    && (!command || card is Card { MdfcState.CastableBackFace.IsLand: true })) continue;
                yield return option with { Zone = permitted.Zone, Label = $"{option.Label} {from}" };
            }
            yield break;
        }

        var mana = cost.AlternativeManaCost;
        var (kind, label) = permitted.Zone switch
        {
            ZoneType.Library => (FromLibraryTopKind,
                $"Cast {card.Name} from the top of your library: {LowerFirst(cost.Description)}"),
            ZoneType.Graveyard => (FromGraveyardKind,
                $"Cast {card.Name} from the graveyard for {Braces(mana)}"
                + (cost is GraveyardCastAlternativeCost { LifeCost: > 0 and var life } ? $" and pay {life} life" : "")),
            _ => (FromExileKind, $"Cast {card.Name} from exile for {Braces(mana)}"),
        };
        yield return new CastOption(permitted.Id, card, permitted.Zone, kind, mana, label, cost, Additional: null);

        // CR 601.2b / 118.9d — kicker is announced with this cast too.
        if (PrintedCastCosts.Kicker(card) is { } kicker)
        {
            yield return new CastOption($"{permitted.Id}-{KickedId}", card, permitted.Zone, KickedKind, mana,
                $"{label}, kicked (kicker {Braces(kicker.KickerCost)})", cost, Additional: [kicker]);
        }
    }

    /// <summary>
    /// CR 601.2f — the option's cost is the total the mana prompt asks for and
    /// the payment pays: <see cref="CostReduction.TotalCost"/>, the same call
    /// the cast dispatchers make, from the option's base (the mana cost, a
    /// face's cost, or the alternative cost) plus a kicker, with increases,
    /// reductions and minimums (issue 3779). A land face is played, not cast,
    /// and keeps no cost. Null when the cost cannot be computed (the option is
    /// then not offered).
    /// </summary>
    private static CastOption? WithTotalCost(CastOption option, Player self, GameContext ctx)
    {
        if (option is { Kind: BackFaceKind, ManaCost.IsZero: true } && option.Card is Card { MdfcState.CastableBackFace.IsLand: true })
            return option;
        try
        {
            return option with { ManaCost = TotalCostOf(option, self, ctx) };
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>CR 601.2f — the total cost of <paramref name="option"/> with
    /// <paramref name="x"/> announced (null: X not yet counted).</summary>
    internal static ManaCost TotalCostOf(CastOption option, Player self, GameContext ctx, int? x = null)
    {
        // A printed "or pay {N}" cost paid with mana is in the total (#4014).
        var printed = ctx.SpellDefinitions?.Invoke(option.Card, self)?.AdditionalCosts;
        return CostReduction.TotalCost(option.Card, self, ctx.AllPlayers, option.Alternative,
            PrintedCostMana.With(option.Additional, printed),
            face: option.BackFace == true ? CastFaces.BackFace(option.Card, self) : null,
            xValue: x);
    }

    private static IEnumerable<CastOption> FromHand(ICard card, Player self, GameContext ctx)
    {
        var printed = card is Card concrete ? concrete.ManaCostValue : ManaCost.Zero;

        // A modal double-faced card offers each face: the front face cast for
        // its own cost, and the back face, played as a land or cast for its
        // cost. The choice travels with the option, so no face prompt follows.
        if (card is Card { MdfcState: { CanCastEitherFace: true, CastableBackFace: { } back } })
        {
            yield return new CastOption(NormalId, card, ZoneType.Hand, NormalKind, printed,
                $"Cast {card.Name}", Alternative: null, Additional: null, BackFace: false);
            yield return back.IsLand
                ? new CastOption(BackFaceId, card, ZoneType.Hand, BackFaceKind, ManaCost.Zero,
                    $"Play {back.Name} (land)", Alternative: null, Additional: null, BackFace: true)
                : new CastOption(BackFaceId, card, ZoneType.Hand, BackFaceKind, ManaCost.Parse(back.ManaCost),
                    $"Cast {back.Name}", Alternative: null, Additional: null, BackFace: true);
            yield break;
        }

        // CR 709.3 — a split card offers each half: the left half is the
        // card's printed spell, the right half (and, with fuse, both halves,
        // CR 702.102) is cast for its own cost. The half travels with the
        // option, so no prompt asks which half.
        if (SplitCards.For(card) is { } split)
        {
            yield return new CastOption(SplitLeftId, card, ZoneType.Hand, SplitHalfKind, split.Left.Cost,
                $"Cast {split.Left.Name}", Alternative: null, Additional: null);
            yield return new CastOption(SplitRightId, card, ZoneType.Hand, SplitHalfKind, split.Right.Cost,
                $"Cast {split.Right.Name}", new SplitCardCastCost(split, fused: false), Additional: null);
            if (split.Fuse)
            {
                yield return new CastOption(FuseId, card, ZoneType.Hand, FuseKind, split.FusedCost,
                    $"Cast {split.Left.Name} and {split.Right.Name} (fused)", new SplitCardCastCost(split, fused: true), Additional: null);
            }
            yield break;
        }

        yield return new CastOption(NormalId, card, ZoneType.Hand, NormalKind, printed,
            $"Cast {card.Name}", Alternative: null, Additional: null);

        // CR 702.33a / 601.2b / 601.2f — kicker: an additional cost announced
        // with the cast; its mana joins the mana cost in one payment. The
        // option's cost is the total the mana prompt asks for: the mana cost
        // plus the kicker, then cost increases, less cost reductions.
        if (PrintedCastCosts.Kicker(card) is { } kicker)
        {
            yield return new CastOption(KickedId, card, ZoneType.Hand, KickedKind, printed,
                $"Cast {card.Name} kicked (kicker {Braces(kicker.KickerCost)})", Alternative: null, Additional: [kicker]);
        }

        // CR 702.74a / 118.9 — evoke: an alternative cost. A mana evoke is
        // one option; an evoke that exiles a card from hand is one option
        // per card that could be exiled, so the label names it.
        foreach (var evoke in PrintedCastCosts.Evokes(card, self))
        {
            yield return evoke.ExiledCard is { } exiled
                ? new CastOption(EvokeIdPrefix + exiled.InstanceId, card, ZoneType.Hand, EvokeKind, evoke.AlternativeManaCost,
                    $"Evoke {card.Name}: exile {exiled.Name} from your hand" +
                        (evoke.AlternativeManaCost.IsZero ? "" : $" and pay {Braces(evoke.AlternativeManaCost)}"),
                    evoke, Additional: null)
                : new CastOption(EvokeId, card, ZoneType.Hand, EvokeKind, evoke.AlternativeManaCost,
                    $"Evoke {card.Name} for {Braces(evoke.AlternativeManaCost)}", evoke, Additional: null);
        }

        // CR 702.118a — spectacle: an alternative cost, offered (by
        // PriorityLegalActions) only while an opponent has lost life this turn.
        if (PrintedCastCosts.Spectacle(card, self, ctx.AllPlayers) is { } spectacle)
        {
            yield return new CastOption(SpectacleId, card, ZoneType.Hand, SpectacleKind, spectacle.AlternativeManaCost,
                $"Cast {card.Name} for its spectacle cost {Braces(spectacle.AlternativeManaCost)}", spectacle, Additional: null);
        }

        // CR 715.3 — an adventurer card may be cast as its adventure. When the
        // adventure resolves the card is exiled, and the adventure's caster (CR 715.3d) may cast the
        // creature from exile (offered there as a cast from exile).
        if (card is Card { AdventureSpec: { } adventure })
        {
            yield return new CastOption(AdventureId, card, ZoneType.Hand, AdventureKind, adventure.ManaCost,
                $"Cast {adventure.Name} (adventure)", new AdventureAlternativeCost(adventure), Additional: null);
        }

        // CR 702.62a — suspend: rather than cast it, pay the suspend cost and
        // exile it with N time counters (a special action, CR 116.2f).
        if (PrintedCastCosts.Suspend(card) is { } suspend)
        {
            var counters = suspend.TimeCounters == 1 ? "1 time counter" : $"{suspend.TimeCounters} time counters";
            yield return new CastOption(SuspendId, card, ZoneType.Hand, SuspendKind, suspend.AlternativeManaCost,
                $"Suspend {card.Name} for {Braces(suspend.AlternativeManaCost)} ({counters})", suspend, Additional: null);
        }

        // CR 118.9 — pitch: exile a card of the named colour from hand (and
        // maybe pay life) rather than pay the mana cost. One option per card
        // that could be exiled, so the label names it.
        var pitched = PitchAltCostProbe.DefaultLookup(card);
        if (pitched is { } pitch)
        {
            foreach (var other in self.Zones.Hand.GetCards())
            {
                if (ReferenceEquals(other, card)) continue;
                if (!CardColors.GetColors(other).Contains(pitch.RequiredColor)) continue;
                var life = pitch.LifeCost > 0 ? $" and pay {pitch.LifeCost} life" : "";
                yield return new CastOption(PitchIdPrefix + other.InstanceId, card, ZoneType.Hand, PitchKind,
                    ManaCost.Zero, $"Exile {other.Name} from your hand{life} rather than pay {card.Name}'s mana cost",
                    new PitchAlternativeCost(pitch.RequiredColor, other, pitch.LifeCost, pitch.OnlyIfNotYourTurn), Additional: null);
            }
        }

        // CR 118.9 / 601.2b — the card's printed "You may [cost] rather than
        // pay this spell's mana cost", read from its text: one option, and the
        // cast asks what the cost takes (the cards exiled or discarded, the
        // permanents returned or sacrificed). The Force cycle keeps its
        // per-card pitch options above.
        if (pitched is null && PrintedCastCosts.Alternative(card) is { } alternative)
        {
            yield return new CastOption(AlternativeId, card, ZoneType.Hand, AlternativeKind, alternative.AlternativeManaCost,
                $"Cast {card.Name}: {LowerFirst(alternative.Description)}", alternative, Additional: null);
        }
    }

    private static IEnumerable<CastOption> FromGraveyard(ICard card, Player self)
    {
        if (card is not Card concrete) yield break;

        // CR 702.34a — printed flashback, with a "sacrifice a [land type]"
        // rider as an additional cost (Lava Dart).
        // A flashback whose cost has a part the engine cannot charge is never
        // offered (it is reported when the deck is built).
        if (PrintedCastCosts.Flashback(concrete) is { } printed)
        {
            var additional = new List<IAdditionalCost>();
            var payable = true;
            if (printed.SacrificeBasicLandSubtype is { } subtype)
            {
                var land = self.Zones.Battlefield.GetCards().FirstOrDefault(c =>
                    ReferenceEquals(c.Controller, self) && c.HasType(CardType.Land) && c.HasSubtype(subtype));
                if (land is null) payable = false;
                else additional.Add(new SacrificeBasicLandCost(land, subtype));
            }
            if (printed.SacrificeACreature)
            {
                var sacrifice = new SacrificeACreatureAdditionalCost(self.Game?.Services.EventBus);
                if (!sacrifice.CanPay(self)) payable = false;
                else additional.Add(sacrifice);
            }
            if (printed.TapUntappedWhiteCreatures > 0)
            {
                additional.Add(new TapWhiteCreaturesAdditionalCost(printed.TapUntappedWhiteCreatures));
            }
            if (payable)
            {
                yield return new CastOption(FlashbackId, card, ZoneType.Graveyard, FlashbackKind, printed.ManaCost,
                    $"Flashback — {printed.RawCostText}", new FlashbackAlternativeCost(printed.ManaCost),
                    additional.Count > 0 ? additional : null);
            }
        }

        // CR 702.138a — escape: cast from the graveyard for the escape cost,
        // which exiles other cards of the graveyard. The player chooses those
        // cards as the spell is cast (the cost asks, like every cost that
        // exiles graveyard cards), so one option covers every choice.
        foreach (var (byEffect, escape) in PrintedCastCosts.Escapes(card))
        {
            var others = escape.ExileFromGraveyardCount == 1 ? "another card" : $"{escape.ExileFromGraveyardCount} other cards";
            yield return new CastOption(byEffect ? GrantedEscapeId : EscapeId, card, ZoneType.Graveyard, EscapeKind,
                escape.AlternativeManaCost,
                $"Escape {card.Name} for {Braces(escape.AlternativeManaCost)}: exile {others} from your graveyard",
                escape, Additional: null);
        }

        // A granted flashback (Snapcaster Mage: its flashback cost is its
        // mana cost).
        if (concrete.RuntimeFlashbackCost is { } granted)
        {
            yield return new CastOption(GrantedFlashbackId, card, ZoneType.Graveyard, FlashbackKind, granted,
                $"Flashback {Braces(granted)}", new FlashbackAlternativeCost(granted), Additional: null);
        }
    }
}
