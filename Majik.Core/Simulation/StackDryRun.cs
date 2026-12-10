using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Stack;
using Majik.Core.Zones;

namespace Majik.Core.Simulation;

/// <summary>
/// #4219 — what a spell or ability on the stack would do, seen by resolving it
/// in a copy of the game: the copy's own cards, players and services
/// (<see cref="SandboxGame"/>, <see cref="SimRebinder"/>), so the live game is
/// never touched: the copy is the current game of the flow while its object
/// resolves (<see cref="Majik.Core.Game.Game.EnterScope"/>), so nothing it does
/// reaches the live game's registries, event bus or triggers. Used where a player decides whether to answer an object
/// before it resolves (the bots' graveyard hate).
/// </summary>
public static class StackDryRun
{
    /// <summary>
    /// Whether resolving <paramref name="stackObject"/> now would move a card
    /// out of a graveyard to anywhere but exile (CR 400.7): a reanimation
    /// spell, Living End, a persist or undying trigger. The objects above it
    /// are not resolved first; its targets are the ones it has. False when the
    /// object cannot be resolved in a copy. Copying the game is costly, so
    /// callers ask only when they hold a card that could answer (a hate
    /// ability is on offer); nothing is remembered between calls (a side table
    /// beside the object is not allowed, <c>ObjectStateClassificationTests</c>).
    /// </summary>
    public static bool MovesACardOutOfAGraveyard(IStackObject stackObject, IReadOnlyList<Player> livePlayers)
    {
        ArgumentNullException.ThrowIfNull(stackObject);
        ArgumentNullException.ThrowIfNull(livePlayers);
        var live = StackEntry.Unwrap(stackObject) as IStackObject ?? stackObject;
        return Resolve(live, livePlayers);
    }

    private static bool Resolve(IStackObject live, IReadOnlyList<Player> livePlayers)
    {
        try
        {
            var sandbox = SandboxGame.From(livePlayers, new GameRandom(0), _ => new DeterministicBotAgent());
            var cards = new Dictionary<Guid, ICard>(sandbox.State.CardMap);
            // The card of a spell is on the stack, which the copy does not
            // hold: it gets its own copy, so resolving never moves the live one.
            if (live is Majik.Core.Spells.ISpell { Card: Card spellCard } && !cards.ContainsKey(spellCard.InstanceId))
            {
                var cardCopy = spellCard.CloneForSim();
                cards[spellCard.InstanceId] = cardCopy;
                cardCopy.RelinkReferences(spellCard, cards, sandbox.State.PlayerMap);
            }
            // The copy is the current game of this flow while its object resolves:
            // the static registries (zone service, event bus, triggers) of the live
            // game the caller is on would otherwise take the copy's moves, and the
            // live game's triggers would answer events that never happened there.
            using var scope = sandbox.Game.EnterScope();
            var rebinder = new SimRebinder(cards, sandbox.State.PlayerMap, sandbox.Services);
            if (rebinder.Rebind(live) is not IStackObject copy || ReferenceEquals(copy, live)) return false;

            var copyPlayers = livePlayers.Select(p => sandbox.State.PlayerFor(p)).ToList();
            var before = copyPlayers.SelectMany(p => p.Zones.Graveyard.GetCards()).ToList();
            var agent = new DeterministicBotAgent();
            var ctx = new Majik.Core.Game.GameContext(copy.Controller, copyPlayers, copy.Controller, 1, null, sandbox.Game.Services.Stack);
            // A resolution that waits on a choice is not judged (no blocking on a task):
            // the deterministic agent answers at once, so a threat object completes here.
            var resolution = copy.ResolveAsync(agent, ctx);
            if (!resolution.IsCompletedSuccessfully) return false;
            var after = copyPlayers.SelectMany(p => p.Zones.Graveyard.GetCards()).ToHashSet(ReferenceEqualityComparer.Instance);
            return before.Any(c => !after.Contains(c) && c.Zone != ZoneType.Exile);
        }
        catch (Exception) when (live is not null)
        {
            // An object the copy cannot resolve on its own (it needs a choice
            // or a service the copy lacks) is not judged: no threat is assumed.
            return false;
        }
    }
}
