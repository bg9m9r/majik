using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Api.Tests;

/// <summary>
/// PLAN 08 prerequisite — the executable definition of done for the
/// determinism fix: build a facade with an explicit <see cref="GameRandom"/>
/// seed + a per-game <see cref="LogicalClock"/>, drive a scripted command log
/// through <see cref="GameFacade.SubmitAsync"/> across a turn (combat-relevant
/// permanents, a legend-rule conflict, a layer effect), then build a SECOND
/// facade with the SAME seed + SAME commands and assert the resulting game
/// state is STRUCTURALLY equivalent.
///
/// <para>"Structurally" deliberately ignores the still-nondeterministic
/// portal-facing ids (<c>Card.InstanceId</c>, <c>Player.Id</c>, ability/stack
/// ids) — the deferred id-reseeding work. We compare zones by card name +
/// order, life totals, computed P/T, tapped state, phase, turn number, and
/// stack contents. This proves the engine's game DECISIONS are reproducible
/// given (seed, commands).</para>
/// </summary>
public class DeterminismReplayTests
{
    [Fact]
    public async Task SameSeedSameCommands_YieldStructurallyIdenticalState()
    {
        const int seed = 42;

        // Both runs use the SAME deterministic decision policy + the SAME RNG
        // seed + a fresh per-game logical clock, and drive the game through the
        // real SubmitAsync path. The command-KIND sequence and the final game
        // state must be structurally identical.
        var run1 = await RunAsync(seed);
        var run2 = await RunAsync(seed);

        run1.CommandKinds.Should().NotBeEmpty(
            "the scenario must actually submit commands through SubmitAsync");

        // The decision sequence itself is reproducible (commands modulo ids).
        run2.CommandKinds.Should().Equal(run1.CommandKinds);

        // And the resulting game state is structurally identical.
        Structural(run2.State).Should().BeEquivalentTo(
            Structural(run1.State), opts => opts.WithStrictOrdering());
    }

    /// <summary>
    /// PLAN 08 — the id-reseeding definition of done. With the per-game
    /// <see cref="DeterministicIdSource"/> installed (ambient, seeded from the
    /// game seed) for BOTH the initial-board construction and the whole run, two
    /// runs with the same seed + same commands produce a state that is not just
    /// structurally equivalent but ID-IDENTICAL: every portal-facing id
    /// (<c>Player.Id</c>/<c>controllerId</c>, <c>Card.InstanceId</c>/<c>cardId</c>,
    /// stack ids) matches byte-for-byte. This is what lets
    /// <c>GameFacade.FromSnapshot</c> rehydrate the portal reducer, which keys on
    /// these ids.
    /// </summary>
    [Fact]
    public async Task SameSeedSameCommands_YieldIdIdenticalState()
    {
        const int seed = 42;

        // Push a deterministic id source (same seed) around the ENTIRE run,
        // including BuildSeededFacade — so even the initial board's player + card
        // ids are seed-derived and reproducible, not the random Guid.NewGuid()
        // they'd get when constructed outside a game scope.
        var run1 = await RunWithIdScopeAsync(seed);
        var run2 = await RunWithIdScopeAsync(seed);

        run2.CommandKinds.Should().Equal(run1.CommandKinds);

        // Full id-level equality: player ids, card instance ids, stack ids — the
        // whole id projection of the state matches across the two runs.
        IdProjection(run2.State).Should().BeEquivalentTo(
            IdProjection(run1.State), opts => opts.WithStrictOrdering());

        // And the ids are the DETERMINISTIC ones (not random): the first
        // constructed object under a seed-42 source has the seed-42 source's
        // first id. (Players are constructed first in BuildSeededFacade.)
        var expectedFirstId = new DeterministicIdSource(seed).NextId();
        run1.State.Players.Select(p => p.Id).Should().Contain(expectedFirstId,
            "the first object minted under the scope (a Player) carries the " +
            "deterministic source's first id");
    }

    private sealed record RunResult(GameStateDto State, IReadOnlyList<string> CommandKinds);

    private static async Task<RunResult> RunAsync(int seed)
    {
        var facade = BuildSeededFacade();
        var kinds = new List<string>();
        await DriveAsync(facade, seed, prompt =>
        {
            var cmd = SnapshotReplayTests.NextCommand(facade, prompt);
            // Record the command KIND (not its nondeterministic ids) so the two
            // runs' decision sequences can be compared structurally.
            kinds.Add(cmd.GetType().Name);
            return cmd;
        });
        return new RunResult(facade.GetState(), kinds);
    }

    /// <summary>
    /// Like <see cref="RunAsync"/> but installs a per-game deterministic id
    /// source (seeded from <paramref name="seed"/>) as ambient across the WHOLE
    /// run — the initial-board construction AND the driver loop — so every id is
    /// seed-derived and the two runs come out id-identical. The driver also
    /// re-pushes its own id source internally, but since it defaults to one
    /// seeded from the same game seed the sequence continues deterministically.
    /// </summary>
    private static async Task<RunResult> RunWithIdScopeAsync(int seed)
    {
        using var idScope = DeterministicIdScope.Push(new DeterministicIdSource(seed));
        var facade = BuildSeededFacade();
        var kinds = new List<string>();
        await DriveAsync(facade, seed, prompt =>
        {
            var cmd = SnapshotReplayTests.NextCommand(facade, prompt);
            kinds.Add(cmd.GetType().Name);
            return cmd;
        });
        return new RunResult(facade.GetState(), kinds);
    }

    /// <summary>
    /// Drive a full game with the given seed on the game's own logical clock
    /// (fresh per game, and the one that stamped the seeded board),
    /// responding to every prompt via <paramref name="respond"/> and submitting
    /// through the real <see cref="GameFacade.SubmitAsync"/> path.
    ///
    /// <para>The prompt observer is attached BEFORE StartFullGameAsync so the
    /// very first prompt (which fires synchronously during start) is captured —
    /// prompts are pushed into an unbounded channel and the pump drains them.
    /// Each submitted command causes the engine to raise the next prompt into
    /// the channel, until the game completes.</para>
    /// </summary>
    private static async Task DriveAsync(
        GameFacade facade, int seed, Func<PromptDto, GameCommand> respond)
    {
        var channel = System.Threading.Channels.Channel.CreateUnbounded<PromptDto>();
        using var sub = facade.SubscribePrompts(p => channel.Writer.TryWrite(p));

        await facade.StartFullGameAsync(
            maxTurns: 2,
            rng: new GameRandom(seed));

        var game = facade.FullGameTask!;

        // Bounded by step count so a logic bug can never hang the suite.
        for (var step = 0; step < 1000; step++)
        {
            if (game.IsCompleted) break;

            // Wait for either the next prompt or game completion.
            var read = channel.Reader.WaitToReadAsync().AsTask();
            var winner = await Task.WhenAny(read, game).WaitAsync(HangGuard.Bound);
            if (winner == game) break;
            if (!await read) break;
            if (!channel.Reader.TryRead(out var prompt)) continue;

            var cmd = respond(prompt) with { PlayerId = prompt.PlayerId };
            await facade.SubmitAsync(cmd).WaitAsync(HangGuard.Bound);
        }

        await game.WaitAsync(HangGuard.Bound);
    }

    // -----------------------------------------------------------------------
    // Scenario seeding — identical across both runs.
    // -----------------------------------------------------------------------
    private static GameFacade BuildSeededFacade()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Array.Empty<ICard>(), Array.Empty<ICard>());

        // Lands so each player has board presence; a same-name legendary pair
        // under Alice (legend-rule conflict at game start, resolved by the
        // logical-clock ETB order); an attacker so a combat step has work.
        SeedBattlefieldLand(facade.Alice, "Forest");
        SeedBattlefieldLand(facade.Alice, "Mountain");
        SeedBattlefieldLand(facade.Bob, "Island");

        SeedBattlefieldCreature(facade.Alice, "Grizzly Bears", 2, 2, legendary: false);
        SeedBattlefieldCreature(facade.Alice, "Llanowar Hero", 1, 1, legendary: true);
        SeedBattlefieldCreature(facade.Alice, "Llanowar Hero", 1, 1, legendary: true);

        return facade;
    }

    private static void SeedBattlefieldLand(Player p, string name)
    {
        var land = new Land(name);
        land.Owner = p;
        land.Controller = p;
        p.Game!.Place(p, land, ZoneType.Battlefield);
    }

    private static void SeedBattlefieldCreature(
        Player p, string name, int power, int toughness, bool legendary)
    {
        var supertypes = legendary ? new[] { CardSupertype.Legendary } : null;
        var c = new Creature(name, "1", power, toughness, supertypes: supertypes)
        { Owner = p, Controller = p };
        // The placement stamps the logical-clock ETB timestamp — the legend SBA
        // uses this to decide which copy survives (deterministically,
        // identically each run) — and leaves the creature ready to attack.
        p.Game!.Place(p, c, ZoneType.Battlefield);
    }

    // -----------------------------------------------------------------------
    // Structural snapshot — ids stripped.
    // -----------------------------------------------------------------------
    private static object Structural(GameStateDto s) => new
    {
        s.TurnNumber,
        s.Phase,
        ActivePlayerName = NameOf(s, s.ActivePlayerId),
        Players = s.Players.Select(p => new
        {
            p.Name,
            p.Life,
            p.HasLost,
            Hand = ZoneNames(p.Hand),
            Battlefield = p.Battlefield.Cards
                .Select(c => $"{c.Name}|{c.Power}/{c.Toughness}|tapped={c.Tapped}")
                .ToList(),
            Graveyard = ZoneNames(p.Graveyard),
            Library = ZoneNames(p.Library),
            Exile = ZoneNames(p.Exile),
        }).ToList(),
        Stack = s.Stack.Select(o => $"{o.Kind}|{o.Description}").ToList(),
    };

    // -----------------------------------------------------------------------
    // Id projection — the portal-facing ids ONLY, name-tagged so a mismatch is
    // legible. Two id-identical runs produce equal projections.
    // -----------------------------------------------------------------------
    private static object IdProjection(GameStateDto s) => new
    {
        Players = s.Players.Select(p => new
        {
            p.Name,
            p.Id,
            Hand = ZoneIds(p.Hand),
            Battlefield = p.Battlefield.Cards
                .Select(c => $"{c.Name}|{c.InstanceId}").ToList(),
            Graveyard = ZoneIds(p.Graveyard),
            Library = ZoneIds(p.Library),
            Exile = ZoneIds(p.Exile),
        }).ToList(),
        Stack = s.Stack.Select(o => $"{o.Kind}|{o.Id}").ToList(),
    };

    private static List<string> ZoneIds(ZoneDto z) =>
        z.Cards.Select(c => $"{c.Name}|{c.InstanceId}").ToList();

    private static List<string> ZoneNames(ZoneDto z) =>
        z.Cards.Select(c => c.Name).ToList();

    private static string NameOf(GameStateDto s, System.Guid id) =>
        s.Players.FirstOrDefault(p => p.Id == id)?.Name ?? "?";

}
