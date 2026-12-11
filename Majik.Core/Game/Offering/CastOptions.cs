using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Definitions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game.Offering;

/// <summary>
/// One way to cast one card (CR 601.2b: the player announces which
/// alternative cost, if any, they will pay). Carries the engine objects the
/// cast needs.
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
    internal FaceSelection? SelectedFace => BackFace switch
    {
        true => FaceSelection.Back,
        false => FaceSelection.Front,
        null => CastFaces.For(Card, Alternative)?.Selection,
    };
}

/// <summary>
/// Enumerates the ways a player could cast each card, before feasibility
/// (timing, cost, targets: <see cref="OfferDryRun"/> filters). The one list of
/// them: the priority offer reads it, and so does a cast an effect makes while
/// it resolves (<see cref="WhileResolving"/>; CR 608.2g, #5211). Ids are unique per card and stable across replays (they name a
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
            if (CurrentTypes.HasType(card, CardType.Land)
                && card is not Card { MdfcState.CanCastEitherFace: true }) continue;
            foreach (var option in FromHand(card, self, ctx))
            {
                if (WithTotalCost(option, self, ctx) is { } priced) yield return priced;
            }
        }
        foreach (var card in self.Zones.Graveyard.GetCards())
        {
            foreach (var option in FromGraveyard(card))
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
    /// CR 608.2g / 601.2b — the ways to cast <paramref name="card"/> while an
    /// effect resolves: the card's own, as from the hand, less what is not a
    /// cast there (suspend, a land face) and fuse, which is the hand's alone
    /// (CR 702.102a). A cast without paying the mana cost takes no other
    /// alternative cost (CR 118.9a): what is left is the choice of face and the
    /// additional costs, each for <paramref name="free"/>.
    /// </summary>
    /// <param name="free">The price of a cast without paying the mana cost;
    /// null: the card's costs are paid.</param>
    internal static IEnumerable<CastOption> WhileResolving(
        ICard card, Player self, GameContext ctx, CastFromExileAlternativeCost? free)
    {
        foreach (var option in FromHand(card, self, ctx))
        {
            if (option.Kind is SuspendKind or FuseKind) continue;
            if (option.Kind is BackFaceKind && card is Card { MdfcState.CastableBackFace.IsLand: true }) continue;
            if (free is null)
            {
                yield return option;
                continue;
            }
            var price = option.Alternative switch
            {
                null => free,
                RoomDoorCastCost door => door with { WithoutPayingManaCost = true },
                SplitCardCastCost half => new SplitCardCastCost(half.Spec, half.Fused) { WithoutPayingManaCost = true },
                AdventureAlternativeCost { Spec: { } adventure } =>
                    (IAlternativeCost)new AdventureAlternativeCost(adventure) { WithoutPayingManaCost = true },
                _ => null,
            };
            if (price is not null) yield return option with { Alternative = price };
        }
    }

    /// <summary>CR 712.11a — the one way to cast <paramref name="card"/> transformed: its back
    /// face, if it is a transforming double-faced card.</summary>
    internal static IEnumerable<CastOption> Transformed(ICard card)
    {
        if (card is not Card { PrintedDefinition: { Layout: Definitions.Layout.Transform, Faces.Count: 2 } print }) yield break;
        var way = new CastTransformedCost(print);
        yield return new CastOption("cast-transformed", card, card.Zone, AlternativeKind, way.AlternativeManaCost,
            way.Description, way, Additional: null);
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
            // The card's own costs, as from the hand (CR 118.9a), faces included:
            // an adventure (CR 715.3), a split card's half (CR 709.3) and a
            // modal double-faced card's back spell face (CR 712.8) are cast
            // from any zone the card may be. Whether a permission's filter
            // lets the spell be cast as that face is CastFrom's question
            // (CR 601.3e), asked by the dry run. Suspend is not a cast, and
            // fuse is the hand's alone (CR 702.102a).
            var from = permitted.Zone == ZoneType.Command ? "from the command zone" : "from the top of your library";
            foreach (var option in FromHand(card, self, ctx))
            {
                if (option.Kind is SuspendKind or FuseKind) continue;
                if (option.Kind is BackFaceKind && card is Card { MdfcState.CastableBackFace.IsLand: true }) continue;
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
                + (cost is GraveyardCastAlternativeCost { LifeCost: > 0 and var life } ? $" and pay {life} life" : "")
                // CR 118.8 — the card's own "by … in addition to".
                + (cost is GraveyardCastAlternativeCost { PaysPrintedCost: true }
                    && card is Card { PrintedGraveyardCastCost: { } printed } ? $" and {printed}" : "")),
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
            if (!CurrentTypes.HasType(card, CardType.Land))
                yield return new CastOption(NormalId, card, ZoneType.Hand, NormalKind, printed,
                    $"Cast {card.Name}", Alternative: null, Additional: null, BackFace: false);
            yield return back.IsLand
                ? new CastOption(BackFaceId, card, ZoneType.Hand, BackFaceKind, ManaCost.Zero,
                    $"Play {back.Name} (land)", Alternative: null, Additional: null, BackFace: true)
                : new CastOption(BackFaceId, card, ZoneType.Hand, BackFaceKind, ManaCost.Parse(back.ManaCost),
                    $"Cast {back.Name}", Alternative: null, Additional: null, BackFace: true);
            yield break;
        }

        // Rule 709.5. Offer doors only on the Room whose executable faces were built.
        if (card is Card room && Definitions.SelectedFaces.Physical(room) is { IsRoom: true } faces)
        {
            for (int ordinal = 0; ordinal < faces.Definition.Faces.Count; ordinal++)
            {
                if (faces.Definition.Faces[ordinal].Abilities.Count == 0) continue;
                var door = new RoomDoorCastCost(faces.Definition, ordinal);
                yield return new CastOption(ordinal == 0 ? SplitLeftId : SplitRightId, card, ZoneType.Hand,
                    SplitHalfKind, door.AlternativeManaCost, door.Description, door, Additional: null);
            }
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

        if (CastConvertedCost.Of(card) is { } converted)
        {
            yield return new CastOption("cast-converted", card, ZoneType.Hand, AlternativeKind, converted.AlternativeManaCost,
                $"Cast {converted.FaceName} for {Braces(converted.AlternativeManaCost)} (More Than Meets the Eye)",
                converted, Additional: null);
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

    private static IEnumerable<CastOption> FromGraveyard(ICard card)
    {
        if (card is not Card concrete) yield break;

        // CR 702.34a — printed flashback. A cost of it that is not mana
        // ("sacrifice a Mountain") is added as the spell is cast (601.2b), and
        // the dry run says whether it can be paid. A flashback whose cost has a
        // part the engine cannot charge is never offered (it is reported when
        // the deck is built).
        if (PrintedCastCosts.Flashback(concrete) is { } printed)
        {
            yield return new CastOption(FlashbackId, card, ZoneType.Graveyard, FlashbackKind, printed.ManaCost,
                $"Flashback — {printed.RawCostText}", new FlashbackAlternativeCost(printed.ManaCost), Additional: null);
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
