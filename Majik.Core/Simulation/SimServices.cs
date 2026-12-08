using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;

namespace Majik.Core.Simulation;

/// <summary>
/// #4148 — the services of a simulated game. A card's behaviour captures the
/// services of the game it was built in (its bus, its continuous effects,
/// its replacement bus, its trigger manager, its zones, its stack, the
/// <see cref="GameServices"/> they come in). In a copy, every one of them is
/// the copy's own: a game has exactly one of each, so the copy's service of
/// the same kind is the one meant. Registrations, zone moves and events made
/// in the copy stay in the copy.
/// </summary>
internal sealed class SimServices(GameServices services)
{
    /// <summary>The copy's services, as a set a card is built with.</summary>
    public GameServices Services { get; } = services;

    /// <summary>The kinds of service a copy maps to its own.</summary>
    private static readonly Type[] Mapped =
    [
        typeof(IEventBus),
        typeof(ReplacementBus),
        typeof(ContinuousEffectsService),
        typeof(TriggerManager),
        typeof(ZoneService),
        typeof(Majik.Core.Stack.Stack),
        typeof(GameServices),
        typeof(AttackRestrictionRegistry),
        typeof(StateBasedActions),
        typeof(StackResolver),
        typeof(CombatFlow),
        typeof(PriorityManager),
        typeof(LandDropTracker),
        typeof(ControlPlayerRegistry),
        typeof(ExtraTurnQueue),
        typeof(GameRegistries),
        typeof(TurnState),
        typeof(DecisionChannel),
    ];

    /// <summary>Whether <paramref name="t"/> is a service a copy maps to its own.</summary>
    internal static bool Maps(Type t)
    {
        foreach (var m in Mapped)
            if (m.IsAssignableFrom(t)) return true;
        return false;
    }

    /// <summary>The copy's service of the kind of <paramref name="service"/>.</summary>
    internal object Map(object service) => service switch
    {
        IEventBus => Services.EventBus,
        ReplacementBus => Services.Replacements,
        ContinuousEffectsService => Services.Effects,
        TriggerManager => Services.Triggers,
        ZoneService => Services.Zones,
        Majik.Core.Stack.Stack _ => Services.Stack,
        GameServices => Services,
        AttackRestrictionRegistry => Services.AttackRestrictions,
        StateBasedActions => Services.StateBasedActions,
        StackResolver => Services.Resolver,
        CombatFlow => Services.Combat,
        PriorityManager => Services.Priority,
        LandDropTracker => Services.LandDrops,
        ControlPlayerRegistry => Services.ControlPlayers,
        ExtraTurnQueue => Services.ExtraTurns,
        GameRegistries => Services.Registries,
        TurnState => Services.TurnState,
        DecisionChannel => Services.Decisions,
        _ => throw new InvalidOperationException($"{service.GetType().Name} is not a service a copy maps"),
    };

    /// <summary>Every service the copy owns, for the guard.</summary>
    internal IEnumerable<object> All() =>
    [
        Services.EventBus, Services.Replacements, Services.Effects, Services.Triggers, Services.Zones,
        Services.Stack, Services, Services.AttackRestrictions, Services.StateBasedActions,
        Services.Resolver, Services.Combat, Services.Priority, Services.LandDrops,
        Services.ControlPlayers, Services.ExtraTurns, Services.Registries, Services.TurnState,
        Services.Decisions,
    ];
}
