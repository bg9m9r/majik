using Majik.Core.CardData;
using Majik.Core.Cards;

namespace Majik.Core.Definitions;

/// <summary>
/// A definition card has one route: <see cref="DefinitionBuild.Build"/>. Every old route
/// (the oracle-text binders, the keyword binder pass, the spell templates, the printed
/// casting options, the JSON loader, the cast-time lookup by name) refuses such a card by
/// throwing, in production as in a test, so a second route fails closed instead of layering
/// onto the first.
/// </summary>
internal static class DefinitionRoute
{
    /// <summary>Refuse to build or bind <paramref name="card"/> by <paramref name="route"/> when it is a definition card.</summary>
    public static void Refuse(ICard card, string route)
    {
        if (card is Card { Definition: not null })
            throw new InvalidOperationException(
                $"{card.Name} is a definition card: {route} must not touch it (its one route is DefinitionBuild.Build).");
    }

    /// <summary>The same by name, for a route that has no card yet (a loader, a lookup).</summary>
    public static void RefuseName(string name, string route)
    {
        if (NamedCardFactory.DefinitionOf(name) is not null)
            throw new InvalidOperationException(
                $"{name} is a definition card: {route} must not build it (its one route is DefinitionBuild.Build).");
    }
}
