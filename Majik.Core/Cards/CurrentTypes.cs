using Majik.Core.Cards.Types;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// #4348 — "is this a creature (planeswalker) right now?" for targeting.
///
/// CR 205.1b / 613.1d: an object's card types are its CURRENT characteristics
/// after the layer-4 type-changing effects, not its printed types and not the
/// C# class the engine built it as. A <see cref="Land"/> animated by earthbend
/// (CR 701.59a) or by its own ability (Mutavault) is a creature; a
/// <see cref="Creature"/> instance whose type was removed is not. A target
/// filter or candidate builder that tests <c>is Creature</c> /
/// <c>OfType&lt;Creature&gt;()</c> drops the animated land, so "target creature"
/// never offers it (the bug the owner hit with Agatha's Soul Cauldron).
///
/// Every creature-target candidate pool and every creature-target legality
/// check (CR 115.1, 601.2c, and the resolution re-check of CR 608.2b) goes
/// through these, so the type comes from
/// <see cref="Permanent.IsEffectivelyCreature"/> (the layer-computed row).
/// </summary>
public static class CurrentTypes
{
    /// <summary>CR 205.1b / 613.1d — <paramref name="o"/> is a permanent on the
    /// battlefield whose current card types include Creature.</summary>
    public static bool IsCreatureOnBattlefield(object? o) =>
        o is Permanent { Zone: ZoneType.Battlefield } p && p.IsEffectivelyCreature();

    /// <summary>CR 205.1b / 613.1d — <paramref name="o"/> is a permanent whose
    /// current card types include Creature, wherever it is (a resolution
    /// re-check pairs this with its own zone test).</summary>
    public static bool IsCreature(object? o) =>
        o is Permanent p && p.IsEffectivelyCreature();

    /// <summary>CR 205.1b / 306.5b — <paramref name="o"/> is a permanent on the
    /// battlefield that is a planeswalker right now (a real planeswalker, or a
    /// transformed permanent carrying a loyalty body).</summary>
    public static bool IsPlaneswalkerOnBattlefield(object? o) =>
        o is Permanent { Zone: ZoneType.Battlefield } p && p.IsEffectivePlaneswalker();

    /// <summary>CR 205.1b / 613.1d / 604.3 — <paramref name="card"/> has
    /// <paramref name="type"/> right now: the layer-computed types for a
    /// permanent on the battlefield, otherwise the card's own (a cast face or an
    /// off-battlefield ability included). The read to use instead of
    /// <c>card.HasType</c> (#4467). Off the battlefield no layer-4 effect is
    /// applied: none is implemented today. One that changes types of cards in
    /// other zones (CR 611.3, e.g. Conspiracy) belongs here, so every caller
    /// gets it.</summary>
    public static bool HasType(ICard card, CardType type) =>
        card is Permanent { Zone: ZoneType.Battlefield, ActiveEffects: { } effects } p
            ? effects.EffectiveTypes(p).Contains(type)
            : card.HasType(type);

    /// <summary>CR 110.4a. A permanent card, or a permanent spell: one with a permanent type.
    /// The one list of those types.</summary>
    public static bool IsPermanentCard(ICard card) =>
        HasType(card, CardType.Artifact) || HasType(card, CardType.Battle) || HasType(card, CardType.Creature)
        || HasType(card, CardType.Enchantment) || HasType(card, CardType.Land) || HasType(card, CardType.Planeswalker);

    /// <summary><see cref="IsPermanentCard"/> for "nonland permanent card".</summary>
    public static bool IsNonlandPermanentCard(ICard card) => IsPermanentCard(card) && !HasType(card, CardType.Land);

    /// <summary>CR 205.1b / 613.1d — the subtype counterpart of
    /// <see cref="HasType"/>.</summary>
    public static bool HasSubtype(ICard card, CardSubtype subtype) =>
        card is Permanent { Zone: ZoneType.Battlefield, ActiveEffects: { } effects } p
            ? effects.EffectiveSubtypes(p).Contains(subtype)
            : card.HasSubtype(subtype);

    /// <summary>CR 205.1b / 613.1d / 604.3 — every card type
    /// <paramref name="card"/> has right now; the list behind
    /// <see cref="HasType"/>, for a caller that compares whole type lines (a
    /// protection quality, a move's last-known information).</summary>
    public static IReadOnlyCollection<CardType> Types(ICard card) =>
        card is Permanent { Zone: ZoneType.Battlefield, ActiveEffects: { } effects } p
            ? effects.EffectiveTypes(p)
            : card.CardTypes;

    /// <summary>CR 205.1b / 613.1d — the subtype counterpart of
    /// <see cref="Types"/>.</summary>
    public static IReadOnlyCollection<CardSubtype> Subtypes(ICard card) =>
        card is Permanent { Zone: ZoneType.Battlefield, ActiveEffects: { } effects } p
            ? effects.EffectiveSubtypes(p)
            : card.Subtypes;

    /// <summary>The permanents among <paramref name="cards"/> that are creatures
    /// right now (CR 205.1b, 613.1d). Use in place of
    /// <c>OfType&lt;Creature&gt;()</c> in a target candidate pool.</summary>
    public static IEnumerable<Permanent> Creatures(this IEnumerable<ICard> cards) =>
        cards.OfType<Permanent>().Where(p => p.IsEffectivelyCreature());

    /// <summary><see cref="Creatures(IEnumerable{ICard})"/> over objects.</summary>
    public static IEnumerable<Permanent> Creatures(this IEnumerable<object> objects) =>
        objects.OfType<Permanent>().Where(p => p.IsEffectivelyCreature());
}
