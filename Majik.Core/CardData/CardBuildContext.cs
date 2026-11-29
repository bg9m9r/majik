using Majik.Core.Abilities;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.CardData;

/// <summary>
/// The live services of one game: the single bundle both the card-build path
/// (<see cref="CardBuildContext"/>) and the cast path
/// (<see cref="SpellTemplates.SpellBindContext.For"/>) are made from, so a
/// card built for a game and a spell cast in it see the same services.
/// <c>GameFacade</c> builds one per game once its subsystems exist;
/// <c>SandboxGame</c> builds its own the same way.
/// </summary>
public sealed record GameServices(
    ContinuousEffectsService Effects,
    ReplacementBus Replacements,
    TriggerManager Triggers,
    IEventBus EventBus,
    ZoneService Zones,
    Majik.Core.Stack.Stack Stack,
    Func<IReadOnlyList<Player>> Players)
{
    /// <summary>
    /// A self-contained set of fresh services for building a card outside a
    /// running game (the bot's determinization sampler). Nothing registered
    /// on them reaches a live game.
    /// </summary>
    public static GameServices Scratch(Func<IReadOnlyList<Player>>? players = null)
    {
        var bus = new EventBus();
        var replacements = new ReplacementBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var zones = new ZoneService(bus, replacements);
        stack.ZoneService = zones;
        var list = players ?? (() => Array.Empty<Player>());
        var effects = new ContinuousEffectsService(bus) { PlayersProvider = () => list() };
        return new GameServices(effects, replacements, new TriggerManager(stack, bus), bus, zones, stack, list);
    }
}

/// <summary>
/// What a factory receives when a live game builds its card: the owner, the
/// card's data row (null when the repository does not know the name) and the
/// game's <see cref="GameServices"/>. A factory opts in by declaring
/// <c>public static &lt;Card&gt; Create(CardBuildContext ctx)</c>; the
/// generated dispatcher then calls it for every card type, lands included
/// (#3654 stage 1). The factory is authoritative for that card: it registers
/// its own triggers, replacements and continuous effects on these services.
/// </summary>
public sealed record CardBuildContext(Player Owner, CardEntity? Entity, GameServices Services)
{
    /// <summary>The printed name the card is being built as (a reprint or
    /// cycle factory serves several names).</summary>
    public string? Name => Entity?.Name;
}
