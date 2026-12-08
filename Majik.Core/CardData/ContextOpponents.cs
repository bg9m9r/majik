using System.Collections.Generic;
using System.Linq;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Decisions;
using Majik.Core.Services;

namespace Majik.Core.CardData;

/// <summary>
/// How card code names opponents at a table of any size (CR 102.2, 102.3,
/// #4782). A game may have two to five players, so "the opponent" does not
/// exist:
/// <list type="bullet">
/// <item>"each opponent", "your opponents", "an opponent controls" —
/// <see cref="Of"/>: every one of them.</item>
/// <item>"target opponent" — declare a "target opponent" target request and read
/// <see cref="Target"/>. No target means the part does nothing (CR 608.2b).</item>
/// <item>"an opponent" that is not targeted — <c>ChooseAsync</c>: the
/// effect's controller chooses.</item>
/// <item>"that player", "they" — the player of the triggering event.</item>
/// </list>
/// Taking the first other player is refused by the build.
///
/// <para>
/// Also the fix for the "each opponent" resolver-null bug class: it reads the relevant players from the LIVE resolution context
/// (<see cref="ResolutionContext.Game"/> → <c>GameContext.AllPlayers</c>) at
/// RESOLUTION instead of from a <see cref="Func{T}"/> resolver captured at
/// factory-build time.
/// </para>
///
/// <para>
/// The production routed build
/// (<c>GameFacade.BuildDeckCard → NamedCardFactory.Create(name, owner)</c>)
/// dispatches the single-arg <c>Create(Player)</c> overload, leaving any
/// captured <c>opponentResolver</c> / <c>opponentsResolver</c> null — so an
/// each-opponent effect that read the resolver was INERT in real games (only
/// resolver-injecting factory-direct tests ever saw it run). The triggered /
/// activated ability itself IS live on the routed build (auto-registered via
/// <c>TriggerManager.BindCard</c> by zone), so the only fix needed is to make
/// the effect body read the live game off the <see cref="ResolutionContext"/>
/// the ability already threads through <c>ResolveAsync</c>. Mirrors the
/// established fix on Stormbreath (#2540), Yawgmoth / Priest (#2543) and
/// Grist / Soul-Guide Lantern / Knight (#2549).
/// </para>
/// </summary>
public static class ContextOpponents
{
    /// <summary>
    /// CR 102.1 / 102.4 — every opponent of <paramref name="controller"/> that
    /// is still in the game, read from the live resolution context. Returns an
    /// empty sequence when no live game context is available (shape-only paths),
    /// so the each-opponent clause is a safe no-op rather than throwing. When
    /// <paramref name="controller"/> is the context's <c>Self</c> (the common
    /// shape) the memoized <c>GameContext.Opponents</c> list is returned directly
    /// — zero per-call allocation on the each-opponent resolution path.
    /// </summary>
    public static IEnumerable<Player> Of(ResolutionContext ctx, Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        var game = ctx?.Game;
        if (game?.AllPlayers == null) return Enumerable.Empty<Player>();

        // Fast path — the resolving controller IS the context's Self (the
        // overwhelmingly common shape: an each-opponent effect's controller is
        // the player who cast/activated it, i.e. GameContext.Self). Reuse the
        // memoized GameContext.Opponents list (#2687) instead of spinning up a
        // fresh iterator + filter on every resolution. This is the prod path for
        // Gray Merchant / Sheoldred / Hired Claw etc., which the bot evaluates
        // repeatedly during search. The list is already filtered to non-Self /
        // not-lost (CR 102.1 / 800.4a), identical to the slow-path projection.
        if (ReferenceEquals(controller, game.Self))
        {
            return game.Opponents;
        }

        // CR 101.4 — in APNAP order: an "each opponent" that asks or acts on
        // them one after another does so active player first, then in turn order.
        return ApnapOrdering.Opponents(game, controller);
    }

    /// <summary>
    /// Every opponent of <paramref name="controller"/> among
    /// <paramref name="players"/> that is still in the game (CR 102.2, 800.4a),
    /// for code that holds the players but no resolution context (a target
    /// request's candidates).
    /// </summary>
    public static IEnumerable<Player> Of(IReadOnlyList<Player> players, Player controller)
    {
        foreach (var p in players)
        {
            if (p == null) continue;
            // CR 102.1 — a player is never their own opponent.
            if (ReferenceEquals(p, controller)) continue;
            // CR 800.4a — a player who has left the game is no longer an opponent.
            if (p.HasLost) continue;
            yield return p;
        }
    }

    /// <summary>
    /// "An opponent", not targeted: <paramref name="controller"/> chooses one as
    /// the effect resolves (<see cref="ApnapDecisions.ChooseOpponent"/>: the
    /// decision carries its candidates). With one opponent there is nothing to
    /// ask. Null when no opponent is left, or when there are several and no one
    /// to ask.
    /// </summary>
    public static Task<Player?> ChooseAsync(
        ResolutionContext ctx, Player controller, string label, BotIntent intent = BotIntent.None)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ChooseAsync(
            ctx.Game?.AllPlayers, controller, ctx.AgentFor(controller), ctx.Game, label, intent, ctx.Ct);
    }

    /// <inheritdoc cref="ChooseAsync(ResolutionContext, Player, string, BotIntent)"/>
    /// <remarks>For a choice made outside a resolution (a replacement effect, an
    /// "as this enters" choice), from the players of the game.</remarks>
    public static async Task<Player?> ChooseAsync(
        IReadOnlyList<Player>? players,
        Player controller,
        IPlayerAgent? agent,
        GameContext? game,
        string label,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (players is null) return null;

        var opponents = game is null
            ? Of(players, controller).ToList()
            : ApnapOrdering.Opponents(game, controller);
        if (opponents.Count == 1) return opponents[0];
        if (opponents.Count == 0) return null;

        // More than one candidate: the decision is asked, and carries them. In
        // a game it goes through the game's decisions channel, which finds who
        // answers for the controller; an agent given for a choice made with no
        // game is asked as it stands.
        IDecisions? decisions = controller.Game?.Services.Decisions is { } channel && channel.IsSeated(controller)
            ? channel
            : agent is null ? null : AgentDecisions.Of(agent);
        if (decisions is null) return null;
        var chosen = await decisions
            .ChooseOpponent(controller, opponents, label, game?.AsSeenBy(controller), intent, ct: ct)
            .ConfigureAwait(false);
        return chosen is not null && opponents.Contains(chosen) ? chosen : null;
    }

    /// <summary>
    /// "Target opponent": the player chosen for the first target slot, if they
    /// are still an opponent of <paramref name="controller"/> (CR 608.2b). Null
    /// otherwise: no other player stands in for the target.
    /// </summary>
    public static Player? Target(IReadOnlyList<IReadOnlyList<object>>? chosenTargets, Player controller) =>
        chosenTargets is { Count: > 0 }
        && chosenTargets[0] is { Count: > 0 } slot
        && slot[0] is Player player
        && !ReferenceEquals(player, controller)
        && !player.HasLost
            ? player
            : null;
}
