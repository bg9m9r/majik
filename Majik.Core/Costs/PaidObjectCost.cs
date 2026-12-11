using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>CR 608.2h - what a cost paid with, at the instant before it moved.</summary>
public sealed record PaidObject(ObjectRef Object, PaidObjectView View);

/// <summary>A paid component, indexed in the order of the action's cost parts.</summary>
public sealed record PaidObjectCost(int PartIndex, ObjectCostAction Action, ImmutableArray<PaidObject> Objects);

public sealed record PaidObjectView(
    string Name, ZoneType Zone, int ManaValue, int Power, int Toughness,
    ImmutableHashSet<CardType> Types, ImmutableHashSet<CardSubtype> Subtypes,
    ImmutableHashSet<CardSupertype> Supertypes, ImmutableHashSet<ManaColor> Colors)
{
    internal static string NameOf(Card card) =>
        card is Permanent { Zone: ZoneType.Battlefield } p ? p.GetEffectiveName() : card.Name;

    internal static int PowerOf(Card card) =>
        card is Permanent { Zone: ZoneType.Battlefield } p ? p.GetEffectivePower()
        : (card as Permanent)?.PrintedPowerToughness?.Power ?? 0;

    internal static PaidObjectView Of(Card card)
    {
        var permanent = card.Zone == ZoneType.Battlefield ? card as Permanent : null;
        return new(NameOf(card), card.Zone, permanent?.GetEffectiveManaValue() ?? SpellManaValue.Of(card),
            PowerOf(card), permanent?.GetEffectiveToughness() ?? (card as Permanent)?.PrintedPowerToughness?.Toughness ?? 0,
            CurrentTypes.Types(card).ToImmutableHashSet(), CurrentTypes.Subtypes(card).ToImmutableHashSet(),
            (permanent?.GetEffectiveSupertypes().AsEnumerable() ?? card.Supertypes).ToImmutableHashSet(),
            LiveRead.Colors(card).ToImmutableHashSet());
    }
}

internal interface IObjectSelectionCost
{
    ObjectCostSelection Selection { get; }
    ImmutableArray<PaidObject> PaidObjects { get; }
}
