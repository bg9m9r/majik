using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// "Would move zones" intent passed through <see cref="ReplacementBus"/>
/// before the move commits. ETB replacements ("enters tapped",
/// "enters with N counters"), "exile instead of graveyard" replacements,
/// and "if you would draw, instead..." all inspect this.
///
/// <see cref="EntersTapped"/> is a side-channel set by ETB replacements
/// that mutate the card's IsTapped after it lands.
///
/// <see cref="PlusOneCountersOnEnter"/> is the dedicated +1/+1 ETB-counter
/// channel (CR 614.1d). It is kept separate from the generic
/// <see cref="CountersOnEnter"/> bag because +1/+1 counters participate in
/// P/T layering. Non-P/T "enters with N counters" loads (charge counters
/// on Everflowing Chalice, etc.) flow through <see cref="CountersOnEnter"/>.
/// Both are put on the permanent through the counter-placement replacements
/// (CR 122.6, <see cref="Majik.Core.Services.EntryCounters"/>), not read by
/// those replacements here.
///
/// <see cref="WasCast"/> is true when the card arrived via a normal
/// <see cref="Majik.Core.Game.SpellCastFlow"/> cast (CR 114.1a). It is
/// false for reanimation, blinks, Sneak Attack / Through the Breach
/// cheats, Aether Vial puts, and every other "put onto the battlefield"
/// path. Containment Priest and similar effects consult this flag.
/// </summary>
public sealed record ZoneMoveIntent(
    ICard Card,
    ZoneType FromZone,
    ZoneType ToZone,
    Player? Controller = null,
    bool EntersTapped = false,
    int PlusOneCountersOnEnter = 0,
    bool WasCast = false) : IReplaceableEvent
{
    /// <summary>CR 701.21a — the move is a sacrifice (<see cref="ZoneService.Sacrifice"/>).
    /// A replacement that sends the permanent elsewhere leaves it sacrificed; the
    /// zone service announces it (<see cref="Events.PermanentSacrificedEvent"/>) when
    /// the move is made, so no caller has to (#5315).</summary>
    internal bool Sacrificed { get; init; }
    internal Primitives.SacrificeCause SacrificeCause { get; init; }

    /// <summary>The resolving permanent spell's X, available during this entry (CR 107.3m).</summary>
    internal int? CastX { get; init; }
    public Services.AuraEntry? AuraEntry { get; init; }
    internal Guid? BattleProtectorId { get; init; }

    // CR 710.2, 614.12. Only the physical flip card has an alternate half after a zone change.
    internal bool EntersFlipped { get; init; }
    internal bool EntersTransformed { get; init; }
    internal Definitions.PrintedFace? FlippedHalf => EntersFlipped && ToZone == ZoneType.Battlefield
        && Card is Permanent { PrintedDefinition: { Layout: Definitions.Layout.Flip, Faces.Count: 2 } print }
        ? print.Faces[1].Printed : null;

    internal bool EntersWithType(Cards.Types.CardType type) =>
        Layers.Legacy.LegacyBoard.EntryCharacteristics(this, Layers.CharacteristicSet.Types)?.Types.Contains(type) ?? EntryFace?.Types.Contains(type)
            ?? CurrentTypes.HasType(Card, type);
    internal bool EntersWithSubtype(Cards.Types.CardSubtype type) =>
        Layers.Legacy.LegacyBoard.EntryCharacteristics(this, Layers.CharacteristicSet.Subtypes)?.Subtypes.Contains(type) ?? EntryFace?.Subtypes.Contains(type)
            ?? CurrentTypes.HasSubtype(Card, type);

    internal bool EntersWithSupertype(Cards.Types.CardSupertype supertype) =>
        Layers.Legacy.LegacyBoard.EntryCharacteristics(this, Layers.CharacteristicSet.Supertypes)?.Supertypes.Contains(supertype)
            ?? EntryFace?.Supertypes.Contains(supertype) ?? Card.HasSupertype(supertype);

    internal Definitions.PrintedFace? EntryFace => Card is Card
        { PrintedDefinition: { } print } and not Permanent { IsFaceDown: true }
            && EnteringFaceOrdinal < print.Faces.Count ? print.Faces[EnteringFaceOrdinal].Printed : null;

    // CR 614.12, 712.14a and 702.145b. Read the face the permanent will enter with.
    internal int EnteringFaceOrdinal
    {
        get
        {
            if (FlippedHalf is not null || EntersTransformed) return 1;
            if (Card is not Permanent { IsFaceDown: false, MdfcState: not null } card) return 0;
            if (card.UpFaceOrdinal == 1 || card.CastFace?.Selection == Definitions.FaceSelection.Back)
                return 1;
            return 0;
        }
    }

    /// <summary>CR 607.2a — set by a replacement that exiles the card with its
    /// own object <c>As</c>. The link is made once the move is.</summary>
    internal (Card Source, ObjectRef As, Layers.Timestamp CopyEffect)? ExiledWith { get; init; }

    /// <summary>CR 122.1 — set by a replacement that exiles the card "with a
    /// void counter on it" (Dauthi Voidwalker). The counter is put on once the
    /// move is.</summary>
    internal bool WithVoidCounter { get; init; }

    /// <summary>Record <see cref="ExiledWith"/> and put the counter of
    /// <see cref="WithVoidCounter"/> for <paramref name="moved"/>, if the move
    /// put it into exile.</summary>
    internal void CompleteExile(ICard moved)
    {
        if (moved.Zone != ZoneType.Exile) return;
        if (ExiledWith is { } link) link.Source.RecordExiledBy(link.As, moved, copyEffect: link.CopyEffect);
        if (WithVoidCounter && moved is Card card) card.PutVoidCounter();
    }

    // CR 616.1 — an entering permanent's controller; else the controller, or
    // the owner where there is none.
    Player? IReplaceableEvent.AffectedPlayer =>
        ToZone == ZoneType.Battlefield ? Controller ?? Card.Owner
        : FromZone == ZoneType.Battlefield ? Card.Controller ?? Card.Owner
        : Card.Owner;

    string IReplaceableEvent.Outcome
    {
        get
        {
            if (ToZone != ZoneType.Battlefield) return $"{Card.Name} goes to {ToZone.ToString().ToLowerInvariant()}";
            var counters = EntryAmounts.Select(c => CounterWording.Counted(c.Amount, c.Type)).ToList();
            return $"{Card.Name} enters the battlefield{(EntersTapped ? " tapped" : "")}"
                + (counters.Count == 0 ? "" : $" with {string.Join(" and ", counters)}");
        }
    }

    string IReplaceableEvent.CancelledOutcome => $"{Card.Name} stays in {FromZone.ToString().ToLowerInvariant()}";

    int IReplaceableEvent.Preference =>
        (EntersTapped ? -1 : 0) + EntryAmounts.Sum(c => CounterWording.Preference(c.Type, c.Amount));

    private IEnumerable<(CounterType Type, int Amount)> EntryAmounts =>
        CountersOnEnter.Select(c => (Type: c.Key, Amount: c.Value))
            .Append((Type: CounterType.PlusOnePlusOne, Amount: PlusOneCountersOnEnter))
            .Where(c => c.Amount > 0)
            .OrderBy(c => c.Type.Name, StringComparer.Ordinal);

    /// <summary>
    /// CR 614.1d — generic "enters the battlefield with N counters of a given
    /// kind" channel for counter types other than +1/+1 (charge, loyalty,
    /// mining, page, …). Accumulated additively by
    /// <see cref="EntersWithCountersReplacement"/> and applied by
    /// <see cref="Majik.Core.Services.ZoneService"/> after the permanent lands
    /// (the same point the <see cref="PlusOneCountersOnEnter"/> +1/+1 channel
    /// is drained), so the permanent enters WITH the counters rather than a
    /// trigger placing them in a separate event afterwards. Empty when no
    /// non-P/T ETB-counter replacement fired.
    /// </summary>
    public ImmutableDictionary<CounterType, int> CountersOnEnter { get; init; } =
        ImmutableDictionary<CounterType, int>.Empty;

    /// <summary>
    /// #4425 — CR 122.6 / 614.12: true once the entry counters
    /// (<see cref="PlusOneCountersOnEnter"/>, <see cref="CountersOnEnter"/>)
    /// have been through the counter-placement replacements
    /// (<see cref="Majik.Core.Services.EntryCounters"/>); the amounts are then
    /// the ones put on the permanent. Set only by that pipeline.
    /// </summary>
    public bool EntryCountersReplaced { get; init; }

    /// <summary>
    /// Returns a copy of this intent with <paramref name="amount"/> more
    /// counters of <paramref name="type"/> queued onto the
    /// <see cref="CountersOnEnter"/> bag (additive — two ETB-counter sources
    /// of the same type accumulate instead of clobbering). Non-positive
    /// amounts are a no-op so a replacement keyed on a dynamic count (e.g.
    /// multikicker × 0) cleanly contributes nothing.
    /// </summary>
    public ZoneMoveIntent WithExtraCounter(CounterType type, int amount)
    {
        if (amount <= 0) return this;
        var current = CountersOnEnter.TryGetValue(type, out var n) ? n : 0;
        return this with { CountersOnEnter = CountersOnEnter.SetItem(type, current + amount) };
    }
}
