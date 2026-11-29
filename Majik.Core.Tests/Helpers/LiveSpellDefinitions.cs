using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.Tests.Helpers;

/// <summary>
/// A card's spell definition as a real game resolves it: through the same
/// resolver the facade hands the turn driver
/// (<see cref="SpellDefinitionResolverFactory"/> → <c>LookupSpellDefinition</c>:
/// oracle template, else the factory's <c>Definition(SpellBindContext)</c>).
/// Card tests use this instead of calling a factory's builder directly, so
/// they exercise the definition a game would run (issue 3617).
/// </summary>
public static class LiveSpellDefinitions
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>
    /// The live definition of <paramref name="name"/> cast by
    /// <paramref name="caster"/>. Pass the subsystems of the game under test;
    /// <paramref name="players"/> defaults to the caster alone.
    /// Throws when the cast path has no definition (the card cannot be cast).
    /// </summary>
    public static SpellDefinition For(
        string name,
        Player caster,
        Majik.Core.Stack.Stack? stack = null,
        ZoneService? zones = null,
        IEventBus? eventBus = null,
        TriggerManager? triggers = null,
        ContinuousEffectsService? effects = null,
        ReplacementBus? replacements = null,
        IReadOnlyList<Player>? players = null,
        ICard? card = null)
    {
        var resolver = SpellDefinitionResolverFactory.Create(
            Repo, replacements, effects, triggers, eventBus, zones,
            () => players ?? new[] { caster })!;
        var cast = card ?? DeckCardShellBuilder.Build(
            Repo.GetByName(name) ?? throw new ArgumentException($"unknown card: {name}", nameof(name)));
        return resolver(cast, caster, stack)
            ?? throw new InvalidOperationException($"{name}: the cast path has no definition for this card");
    }
}
