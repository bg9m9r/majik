using System.Collections.Immutable;

namespace Majik.Core.Cards.Types;

/// <summary>Rule 205.3g and the card pool. The artifact types represented by <see cref="CardSubtype"/>.</summary>
internal static class ArtifactSubtypes
{
    internal static ImmutableHashSet<CardSubtype> All { get; } =
    [
        CardSubtype.Attraction, CardSubtype.Blood, CardSubtype.Bobblehead, CardSubtype.Book, CardSubtype.Clue,
        CardSubtype.Equipment, CardSubtype.Food, CardSubtype.Fortification, CardSubtype.Gold,
        CardSubtype.Incubator, CardSubtype.Infinity, CardSubtype.Junk, CardSubtype.Lander,
        CardSubtype.Map, CardSubtype.Powerstone, CardSubtype.Spacecraft, CardSubtype.Stone,
        CardSubtype.Treasure, CardSubtype.Vehicle,
    ];
}
