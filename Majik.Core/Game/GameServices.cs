using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;

namespace Majik.Core.Game;

/// <summary>
/// The live services of one game: what the card-build path
/// (<see cref="CardBuildContext"/>), the cast path
/// (<see cref="CardData.SpellTemplates.SpellBindContext.For"/>) and the driver
/// are all given, so a card built for a game, a spell cast in it and the loop
/// that runs it see the same services. <see cref="GameBuilder"/> composes one
/// per <see cref="Game"/>; <see cref="Simulation.SandboxGame"/> still composes
/// its own (#4508).
/// </summary>
public sealed class GameServices
{
    internal GameServices(
        ContinuousEffectsService effects,
        ReplacementBus replacements,
        TriggerManager triggers,
        IEventBus eventBus,
        ZoneService zones,
        Majik.Core.Stack.Stack stack,
        Func<IReadOnlyList<Player>> players,
        AttackRestrictionRegistry attackRestrictions,
        StateBasedActions stateBasedActions,
        StackResolver resolver,
        CombatFlow combat,
        LandDropTracker landDrops,
        Majik.Core.Players.ControlPlayerRegistry controlPlayers,
        ExtraTurnQueue extraTurns,
        ICardRepository? cards)
    {
        Effects = effects;
        Replacements = replacements;
        Triggers = triggers;
        EventBus = eventBus;
        Zones = zones;
        Stack = stack;
        Players = players;
        AttackRestrictions = attackRestrictions;
        StateBasedActions = stateBasedActions;
        Resolver = resolver;
        Combat = combat;
        LandDrops = landDrops;
        ControlPlayers = controlPlayers;
        ExtraTurns = extraTurns;
        Cards = cards;
        Registries = new GameRegistries(attackRestrictions);
    }

    public ContinuousEffectsService Effects { get; }
    public ReplacementBus Replacements { get; }
    public TriggerManager Triggers { get; }
    public IEventBus EventBus { get; }
    public ZoneService Zones { get; }
    public Majik.Core.Stack.Stack Stack { get; }

    /// <summary>The game's seated players.</summary>
    public Func<IReadOnlyList<Player>> Players { get; }

    /// <summary>The game's attack restrictions ("can't attack you unless its
    /// controller pays …", CR 508.1d, 508.1g): what combat reads, and what the
    /// game installs as the ambient registry while it runs.</summary>
    public AttackRestrictionRegistry AttackRestrictions { get; }

    public StateBasedActions StateBasedActions { get; }
    public StackResolver Resolver { get; }
    public CombatFlow Combat { get; }

    /// <summary>CR 305.2 — the game's one land-play tally.</summary>
    public LandDropTracker LandDrops { get; }

    /// <summary>CR 720 — the game's "control another player" grants.</summary>
    public Majik.Core.Players.ControlPlayerRegistry ControlPlayers { get; }

    /// <summary>CR 500.7 — the game's queued extra turns.</summary>
    public ExtraTurnQueue ExtraTurns { get; }

    /// <summary>The card data the game's cards are built and cast from; null
    /// for a game of hand-made cards.</summary>
    public ICardRepository? Cards { get; }

    /// <summary>The game's own stores behind the static registries, installed by
    /// <see cref="Game.EnterScope"/>.</summary>
    public GameRegistries Registries { get; }

    private PriorityManager? _priority;

    /// <summary>CR 117 — priority between the seated players. Every
    /// <see cref="Game"/> has one; <see cref="Scratch"/> services seat no
    /// player and have none.</summary>
    public PriorityManager Priority => _priority
        ?? throw new InvalidOperationException("These services belong to no game: no player is seated, so there is no priority.");

    /// <summary>Priority needs the players, and a simulated copy's players are
    /// cloned against the copy's services, so it is set once they exist.</summary>
    internal void SeatPriority(PriorityManager priority)
    {
        ArgumentNullException.ThrowIfNull(priority);
        if (_priority is not null) throw new InvalidOperationException("Priority is already seated.");
        _priority = priority;
    }

    /// <summary>
    /// A self-contained set of fresh services for building a card outside a
    /// running game (the bot's determinization sampler). Nothing registered
    /// on them reaches a live game.
    /// </summary>
    public static GameServices Scratch(Func<IReadOnlyList<Player>>? players = null)
    {
        var list = players ?? (() => Array.Empty<Player>());
        return GameBuilder.ComposeServices(() => list(), list, cards: null);
    }
}
