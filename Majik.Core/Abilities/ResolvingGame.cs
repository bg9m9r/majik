using System.Diagnostics.CodeAnalysis;
using Majik.Core.CardData;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Abilities;

/// <summary>
/// The services of the game an effect is resolving in. A card's abilities
/// are shared with the bot's simulated copies of the game, so an effect that
/// registers through a service captured when the card was built would
/// register on the live game while a simulation resolves it (#4001). An
/// effect reads them here instead: the resolving game's players are seated
/// in its services (<see cref="Player.AttachGame"/>).
///
/// <para>The overloads taking the service the card was built with return it
/// only when the resolving game has none (a bare unit test that resolves an
/// effect outside a game); in a game, and in a copy of one, they return
/// that game's own.</para>
/// </summary>
public static class ResolvingGame
{
    /// <summary>The player in the resolving game that <paramref name="player"/> is
    /// (the same seat in a simulated copy), or <paramref name="player"/> itself.</summary>
    public static Player PlayerFor(ResolutionContext ctx, Player player)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(player);
        return ctx.Game?.AllPlayers.FirstOrDefault(p => p.Id == player.Id) ?? player;
    }

    /// <summary>The services of the game the effect resolves in; null outside
    /// a game.</summary>
    public static GameServices? Services(ResolutionContext ctx) =>
        Seat(ctx)?.Game?.Services;

    /// <summary>The replacement bus of the game the effect resolves in; null
    /// outside a game (a bare unit test with no bus attached).</summary>
    public static ReplacementBus? Replacements(ResolutionContext ctx) =>
        Seat(ctx)?.Replacements;

    // The resolving controller's seat; null on the legacy synchronous path
    // (ResolutionContext.Legacy has no controller).
    private static Player? Seat(ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Controller is null ? null : PlayerFor(ctx, ctx.Controller);
    }

    /// <summary>The resolving game's replacement bus, else <paramref name="built"/>.</summary>
    [return: NotNullIfNotNull(nameof(built))]
    public static ReplacementBus? Replacements(ResolutionContext ctx, ReplacementBus? built) =>
        Replacements(ctx) ?? built;

    /// <summary>The resolving game's continuous effects, else <paramref name="built"/>.</summary>
    [return: NotNullIfNotNull(nameof(built))]
    public static ContinuousEffectsService? Effects(ResolutionContext ctx, ContinuousEffectsService? built) =>
        Services(ctx)?.Effects ?? built;

    /// <summary>The resolving game's trigger manager, else <paramref name="built"/>.</summary>
    [return: NotNullIfNotNull(nameof(built))]
    public static TriggerManager? Triggers(ResolutionContext ctx, TriggerManager? built) =>
        Services(ctx)?.Triggers ?? built;

    /// <summary>The resolving game's zone service, else <paramref name="built"/>.</summary>
    [return: NotNullIfNotNull(nameof(built))]
    public static Majik.Core.Services.ZoneService? Zones(ResolutionContext ctx, Majik.Core.Services.ZoneService? built) =>
        Services(ctx)?.Zones ?? built;

    /// <summary>The resolving game's event bus, else <paramref name="built"/>.</summary>
    [return: NotNullIfNotNull(nameof(built))]
    public static Majik.Core.Events.IEventBus? EventBus(ResolutionContext ctx, Majik.Core.Events.IEventBus? built) =>
        Services(ctx)?.EventBus ?? built;

    /// <summary>The resolving game's stack, else <paramref name="built"/>.</summary>
    [return: NotNullIfNotNull(nameof(built))]
    public static Majik.Core.Stack.Stack? Stack(ResolutionContext ctx, Majik.Core.Stack.Stack? built) =>
        Services(ctx)?.Stack ?? built;

    /// <summary>
    /// CR 603.3 — "that spell": the spell of the card this firing's condition
    /// stamped (<see cref="TriggeredAbility.SetTriggeringObject(Cards.Card)"/>),
    /// if it is still on <paramref name="stack"/>. Never a copy of it, which
    /// shares the card (CR 707.10) but was not what the event named. #5051
    /// gives the firing the stack object itself, abilities included.
    /// </summary>
    internal static Majik.Core.Spells.ISpell? TriggeringSpell(ResolutionContext ctx, Majik.Core.Stack.Stack stack) =>
        stack.GetAll().OfType<Majik.Core.Spells.ISpell>().SingleOrDefault(s =>
            s is not Majik.Core.Spells.Spell { IsCopy: true }
            && ReferenceEquals(s.Card, ctx.TriggeringObject?.Card));
}
