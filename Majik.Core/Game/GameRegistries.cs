using Majik.Core.Abilities;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Rules;
using Majik.Core.Services;

namespace Majik.Core.Game;

/// <summary>
/// One game's stores behind the static registry classes
/// (<see cref="AgentRegistry"/>, <see cref="ZoneServiceRegistry"/>,
/// <see cref="CastingRestrictions"/> …): created with the game's services and
/// alive as long as the game. <see cref="Game.EnterScope"/> installs them on
/// the current async flow, so the static classes read and write THIS game's
/// entries there. Nothing is minted per run.
///
/// <para>A registry added here needs a store property and a line in
/// <see cref="Install"/> (guard: <c>GameScopeTests</c>).</para>
/// </summary>
public sealed class GameRegistries
{
    internal GameRegistries(AttackRestrictionRegistry attackRestrictions)
    {
        ArgumentNullException.ThrowIfNull(attackRestrictions);
        AttackRestrictions = attackRestrictions;
    }

    internal AgentRegistry.Store Agents { get; } = new();
    internal GamePlayersRegistry.Store Players { get; } = new();
    internal GameRandomRegistry.Store Randoms { get; } = new();
    internal EventBusRegistry.Store EventBuses { get; } = new();
    internal ZoneServiceRegistry.Store ZoneServices { get; } = new();

    /// <summary>Replaced only by <see cref="Simulation.GameStateCloner"/>, with
    /// the restrictions a simulated copy starts with (#4441), before the copy
    /// runs.</summary>
    internal CastingRestrictions.Store Casting { get; set; } = new();

    internal UntapStepRestrictions.Store UntapSteps { get; } = new();
    internal FlashGrantRegistry.Store FlashGrants { get; } = new();
    internal IndestructibleGrantRegistry.Store IndestructibleGrants { get; } = new();
    internal SkipDrawRegistry.Store SkipDraws { get; } = new();
    internal PlayerStaticAbilities.Store PlayerAbilities { get; } = new();
    internal LibraryTopPlayPermissions.Store LibraryTopPlays { get; } = new();
    internal ActivatedAbilityRestrictions.Store Activations { get; } = new();
    internal ControlPlayerRegistryProvider.Store ControlPlayers { get; } = new();
    internal ContinuousEffectsServiceProvider.Store ContinuousEffects { get; } = new();
    internal TriggerManagerRegistry.Store Triggers { get; } = new();

    /// <summary>The same registry as <see cref="GameServices.AttackRestrictions"/>
    /// (#3728): combat reads it, and the game's cards register on it.</summary>
    internal AttackRestrictionRegistry AttackRestrictions { get; }

    internal CombatMembershipRegistry CombatMembership { get; } = new();
    internal AdditionalCombatQueue AdditionalCombats { get; } = new();

    /// <summary>
    /// Make these stores the ones the static registries resolve on the current
    /// async flow, until disposed. A game installs them through
    /// <see cref="Game.EnterScope"/>.
    /// </summary>
    internal IDisposable Install() => new CompositeScope(
        AgentRegistry.PushScope(Agents),
        GamePlayersRegistry.PushScope(Players),
        GameRandomRegistry.PushScope(Randoms),
        EventBusRegistry.PushScope(EventBuses),
        ZoneServiceRegistry.PushScope(ZoneServices),
        CastingRestrictions.PushScope(Casting),
        UntapStepRestrictions.PushScope(UntapSteps),
        FlashGrantRegistry.PushScope(FlashGrants),
        IndestructibleGrantRegistry.PushScope(IndestructibleGrants),
        SkipDrawRegistry.PushScope(SkipDraws),
        PlayerStaticAbilities.PushScope(PlayerAbilities),
        LibraryTopPlayPermissions.PushScope(LibraryTopPlays),
        ActivatedAbilityRestrictions.PushScope(Activations),
        ControlPlayerRegistryProvider.PushScope(ControlPlayers),
        ContinuousEffectsServiceProvider.PushScope(ContinuousEffects),
        TriggerManagerRegistry.PushScope(Triggers),
        AttackRestrictionRegistryProvider.PushScope(AttackRestrictions),
        CombatMembershipRegistryProvider.PushScope(CombatMembership),
        AdditionalCombatRegistryProvider.PushScope(AdditionalCombats));

    /// <summary>
    /// Empty stores, until disposed, for the registries that look a seat's
    /// services up (<see cref="Game.RegisterSeatServices"/>): for work that
    /// needs them without registering them in the game's own
    /// (<see cref="Game.Place"/>). Every other registry stays as it was.
    /// </summary>
    internal static IDisposable InstallSeatLookups() => new CompositeScope(
        EventBusRegistry.PushScope(new EventBusRegistry.Store()),
        ZoneServiceRegistry.PushScope(new ZoneServiceRegistry.Store()),
        ContinuousEffectsServiceProvider.PushScope(new ContinuousEffectsServiceProvider.Store()),
        GamePlayersRegistry.PushScope(new GamePlayersRegistry.Store()),
        TriggerManagerRegistry.PushScope(new TriggerManagerRegistry.Store()));
}

/// <summary>Several ambient scopes disposed as one, last installed first, so
/// each restores what was active before it.</summary>
internal sealed class CompositeScope(params IDisposable?[] scopes) : IDisposable
{
    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (var i = scopes.Length - 1; i >= 0; i--)
        {
            scopes[i]?.Dispose();
        }
    }
}
