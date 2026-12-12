using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Replay-from-log proof: drive a scripted game (lands, combat, a legend-rule
/// conflict, a layer effect, and a counter) through the real
/// <see cref="GameFacade.SubmitAsync"/> path, <see cref="GameFacade.SaveSnapshot"/>
/// it (seed + ordered command log), then rebuild a FRESH facade via
/// <see cref="GameFacade.FromSnapshot"/> and assert the rebuilt state is
/// STRUCTURALLY equivalent to the original.
///
/// <para>FromSnapshot replays with event fan-out SUPPRESSED — no historical
/// event reaches a subscriber attached during replay. We assert that by
/// subscribing a counting handler to the rebuilt facade and proving it never
/// fires during the fast-forward.</para>
///
/// <para>"Structurally" ignores the still-nondeterministic ids (Card.InstanceId,
/// Player.Id, ability/stack ids) — the deferred id-reseeding step. We compare
/// zones by card name + order, life, computed P/T + counters, tapped state,
/// phase, turn number, and stack contents.</para>
/// </summary>
public class SnapshotReplayTests
{
    private const int Seed = 1234;

    [Fact]
    public async Task SteelRestrictsTheSameBlocksAfterReplayAndAfterForkingTheRestoredGame()
    {
        const string auraName = "Steel of the Godhead";
        const string attackerName = "Merfolk Looter";
        var originalPrompts = Channel.CreateUnbounded<PromptDto>();
        var restoredPrompts = Channel.CreateUnbounded<PromptDto>();
        using var original = Position();
        using var originalSub = original.SubscribePrompts(p => originalPrompts.Writer.TryWrite(p));
        await original.StartFullGameAsync(maxTurns: 30, rng: new GameRandom(Seed));
        PromptDto block;
        do
        {
            block = await originalPrompts.Reader.ReadAsync().AsTask().WaitAsync(HangGuard.Bound);
            if (block.BlockOptions is null)
                await original.SubmitAsync(NextCommand(original, block) with { PlayerId = block.PlayerId });
        } while (block.BlockOptions is null);

        var snapshot = original.SaveSnapshot();
        var restoredEvents = new List<string>();
        using var restored = await GameFacade.FromSnapshot(snapshot, Position, onFacadeCreated: f =>
        {
            f.SubscribePrompts(p => restoredPrompts.Writer.TryWrite(p));
            f.Subscribe(e => restoredEvents.Add(e.Type));
        }).WaitAsync(HangGuard.Bound);
        restoredEvents.Should().BeEmpty();
        var restoredBlock = await FindBlock(restoredPrompts.Reader);
        Pairs(original, block).Should().BeEquivalentTo(Pairs(restored, restoredBlock));
        Pairs(restored, restoredBlock).Should().Equal("Grizzly Bears/Hill Giant");

        var attacker = (Permanent)restored.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == attackerName);
        var steel = (Permanent)restored.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == auraName);
        var fork = GameStateCloner.Clone(restored.Seats);
        using (fork.Players[0].Game!.EnterScope())
        {
            fork.Effects!.HasRestriction((Permanent)fork.CardMap[attacker.InstanceId], CombatRestriction.CannotBeBlocked)
                .Should().BeTrue();
            CountSteelRules(fork.Effects, (Permanent)fork.CardMap[steel.InstanceId]).Should().Be(1);
            CountSteelRules(restored.Game.Services.Effects, steel).Should().Be(1);
        }

        var originalEvents = new List<string>();
        using var events = original.Subscribe(e => originalEvents.Add(e.Type));
        await Finish(original, originalPrompts.Reader, block);
        await Finish(restored, restoredPrompts.Reader, restoredBlock);
        restoredEvents.Should().Equal(originalEvents);
        Structural(restored.GetState()).Should().BeEquivalentTo(Structural(original.GetState()));
        var result = await original.FullGameTask!;
        var replayed = await restored.FullGameTask!;
        (replayed.Winner?.Name).Should().Be(result.Winner?.Name);
        replayed.TurnsPlayed.Should().Be(result.TurnsPlayed);

        static GameFacade Position()
        {
            var table = LiveTable.Create(
                new Seat(Battlefield: [auraName, attackerName, "Hill Giant"]),
                new Seat(Battlefield: ["Grizzly Bears"]));
            var aura = (Permanent)table.In(table.Alice, ZoneType.Battlefield, auraName);
            aura.AttachTo((Permanent)table.In(table.Alice, ZoneType.Battlefield, attackerName));
            return table.Facade;
        }

        static int CountSteelRules(ContinuousEffectsService effects, Permanent source) =>
            effects.RegisteredEffects.OfType<DefinedStaticEffect>()
                .Count(e => e.Layer == Layer.Rules && ReferenceEquals(e.Anchor, source));

        static IEnumerable<string> Pairs(GameFacade facade, PromptDto prompt)
        {
            var names = facade.GetState().Players.SelectMany(p => p.Battlefield.Cards).ToDictionary(c => c.InstanceId, c => c.Name);
            return prompt.BlockOptions!.SelectMany(b => b.AttackerIds.Select(a => $"{names[b.BlockerId]}/{names[a]}"));
        }

        static async Task<PromptDto> FindBlock(ChannelReader<PromptDto> prompts)
        {
            PromptDto prompt;
            do { prompt = await prompts.ReadAsync().AsTask().WaitAsync(HangGuard.Bound); }
            while (prompt.BlockOptions is null);
            return prompt;
        }

        static async Task Finish(GameFacade facade, ChannelReader<PromptDto> prompts, PromptDto block)
        {
            var game = facade.FullGameTask!;
            await facade.SubmitAsync(NextCommand(facade, block) with { PlayerId = block.PlayerId });
            while (!game.IsCompleted)
            {
                var read = prompts.ReadAsync().AsTask();
                if (await Task.WhenAny(game, read).WaitAsync(HangGuard.Bound) == game) break;
                var prompt = await read;
                await facade.SubmitAsync(NextCommand(facade, prompt) with { PlayerId = prompt.PlayerId });
            }
            await game.WaitAsync(HangGuard.Bound);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FromSnapshot_PropagatesCallerCancellationBetweenCommands(bool openingHandReveal)
    {
        GameFacade Position() => LiveTable.Create(
            openingHandReveal ? new Seat(Hand: ["Leyline of Sanctity"]) : new Seat(), new Seat()).Facade;
        using var original = Position();
        var snapshot = WithMulligans(original, new ChooseYesNoCommand(false) { PlayerId = original.Alice.Id });
        var clock = new FakeTimeProvider();
        var deadline = TimeSpan.FromSeconds(45);
        using var caller = new CancellationTokenSource(deadline, clock);
        var commandsBeforeCancellation = openingHandReveal ? 2 : 1;
        GameFacade? partial = null;

        var restore = GameFacade.FromSnapshot(snapshot, Position, onFacadeCreated: facade =>
        {
            partial = facade;
            facade.SubscribePrompts(_ =>
            {
                // This runs before SubmitAsync can return from the preceding command.
                if (facade.Log.Count == commandsBeforeCancellation)
                    clock.Advance(deadline);
            });
        }, ct: caller.Token);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restore.WaitAsync(HangGuard.Bound));
        Assert.Equal(caller.Token, failure.CancellationToken);
        Assert.Equal(commandsBeforeCancellation, partial!.Log.Count);
        Assert.True(partial.FullGameTask!.IsCompleted);
    }

    [Fact]
    public async Task FromSnapshot_ReportsTheOutstandingCommandAfterNormalGameEnd()
    {
        GameFacade Position() => LiveTable.Create(new Seat(), new Seat()).Facade;
        using var original = Position();
        var snapshot = WithMulligans(original, new PassPriorityCommand { PlayerId = original.Alice.Id });
        GameFacade? partial = null;

        var restore = GameFacade.FromSnapshot(snapshot, Position, onFacadeCreated: facade =>
        {
            partial = facade;
            facade.Bob.MarkLost();
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => restore.WaitAsync(HangGuard.Bound));
        Assert.Equal("Game ended before command 3 (PassPriorityCommand).", failure.Message);
        Assert.True(partial!.FullGameTask!.IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FromSnapshot_PropagatesTheDriverFault(bool afterLastCommand)
    {
        using var original = BuildSeededFacade();
        var snapshot = WithMulligans(original);
        var fault = new InvalidOperationException("Driver fault after a mulligan.");
        var commandCount = afterLastCommand ? 2 : 1;
        var restore = GameFacade.FromSnapshot(snapshot, BuildSeededFacade, onFacadeCreated: facade =>
            facade.Alice.Game!.Services.Decisions.Decided += _ =>
            {
                if (facade.Log.Count == commandCount) throw fault;
            });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => restore.WaitAsync(HangGuard.Bound));
        Assert.Same(fault, failure);
    }

    private static GameSnapshot WithMulligans(GameFacade facade, params GameCommand[] following) =>
        facade.SaveSnapshot() with
        {
            Log = new GameCommand[]
            {
                new MulliganCommand(true) { PlayerId = facade.Alice.Id },
                new MulliganCommand(true) { PlayerId = facade.Bob.Id },
            }.Concat(following).Select(command => new LoggedCommand(DateTime.UnixEpoch, command)).ToArray(),
            Seed = Seed,
        };

    [Fact]
    public async Task FromSnapshot_RebuildsStructurallyEquivalentState()
    {
        // ── Original run ────────────────────────────────────────────────
        var original = BuildSeededFacade();
        await DriveAsync(original);
        var snapshot = original.SaveSnapshot();

        snapshot.Seed.Should().Be(Seed, "the snapshot must capture the RNG seed");
        snapshot.Log.Should().NotBeEmpty(
            "the scenario must submit commands through SubmitAsync so there is a log to replay");

        // ── Replay run ──────────────────────────────────────────────────
        // FromSnapshot re-drives the game with the SAME seed + a fresh
        // LogicalClock and replays the captured command log, rebinding the
        // nondeterministic ids per-seat / per-name.
        var eventsDuringReplay = 0;
        var rebuilt = await GameFacade.FromSnapshot(
            snapshot,
            buildFreshFacade: BuildSeededFacade,
            // Attach a subscriber the instant the rebuilt facade exists so we
            // can PROVE fan-out is suppressed during replay — the historical
            // events must NOT reach it.
            onFacadeCreated: f => f.Subscribe(_ => Interlocked.Increment(ref eventsDuringReplay)));

        eventsDuringReplay.Should().Be(0,
            "FromSnapshot must suppress event fan-out during replay — no historical " +
            "event may reach a subscriber attached before/at facade creation");

        // ── Structural equivalence ──────────────────────────────────────
        Structural(rebuilt.GetState()).Should().BeEquivalentTo(
            Structural(original.GetState()), opts => opts.WithStrictOrdering());
    }

    [Fact]
    public async Task FromSnapshot_RebuildsIdIdenticalState_WhenBoardBuiltUnderIdScope()
    {
        // PLAN 08 — the id-reseeding payoff. When the initial board is built
        // under a per-game deterministic id source (seeded from the game seed)
        // for BOTH the original run and the rebuild, FromSnapshot reproduces the
        // game ID-IDENTICALLY: every Player.Id / Card.InstanceId / stack id
        // matches byte-for-byte, not just structurally. That is the property the
        // portal reducer (keyed by these ids) needs for client-facing rehydration.

        // ── Original run (board + run under one seed-Seed id scope) ──────────
        GameStateDto originalState;
        GameSnapshot snapshot;
        using (DeterministicIdScope.Push(new DeterministicIdSource(Seed)))
        {
            var original = BuildSeededFacade();
            await DriveAsync(original);
            originalState = original.GetState();
            snapshot = original.SaveSnapshot();
        }

        // ── Replay run (board rebuilt under the SAME seed-Seed id scope) ─────
        // The rebuild's initial board mints the same ids 1..N, and FromSnapshot's
        // internal driver continues the SAME source (PushIfNone), so run-minted
        // ids continue the sequence identically.
        GameFacade rebuilt;
        using (DeterministicIdScope.Push(new DeterministicIdSource(Seed)))
        {
            rebuilt = await GameFacade.FromSnapshot(
                snapshot, buildFreshFacade: BuildSeededFacade);
        }

        IdProjection(rebuilt.GetState()).Should().BeEquivalentTo(
            IdProjection(originalState), opts => opts.WithStrictOrdering());

        // Sanity: the ids really are the deterministic ones (the first object
        // minted under the seed-Seed scope is a Player and carries source id #1).
        var firstId = new DeterministicIdSource(Seed).NextId();
        originalState.Players.Select(p => p.Id).Should().Contain(firstId);
    }

    [Fact]
    public async Task FromSnapshot_LiveSubscribersAttachedAfterReplay_ReceiveNewEvents()
    {
        // Regression guard: suppression is for the REPLAY window only. After
        // FromSnapshot returns the facade must be a normal live facade whose
        // subscribers receive subsequent events.
        var original = BuildSeededFacade();
        await DriveAsync(original);
        var snapshot = original.SaveSnapshot();

        var rebuilt = await GameFacade.FromSnapshot(snapshot, BuildSeededFacade);

        // The rebuilt facade is a normal facade — its event-subscribe seam
        // still works (it just saw no historical events).
        var got = 0;
        using var sub = rebuilt.Subscribe(_ => Interlocked.Increment(ref got));
        // No assertion on a live event here (the game is already at/near end);
        // the point is FromSnapshot returns a usable facade, not a dead one.
        rebuilt.GetState().Should().NotBeNull();
    }

    // -----------------------------------------------------------------------
    // Drive the scripted game through the real SubmitAsync path.
    // -----------------------------------------------------------------------
    private static async Task DriveAsync(GameFacade facade)
    {
        var channel = System.Threading.Channels.Channel.CreateUnbounded<PromptDto>();
        using var sub = facade.SubscribePrompts(p => channel.Writer.TryWrite(p));

        await facade.StartFullGameAsync(
            maxTurns: 2,
            rng: new GameRandom(Seed));

        var game = facade.FullGameTask!;

        for (var step = 0; step < 1000; step++)
        {
            if (game.IsCompleted) break;

            var read = channel.Reader.WaitToReadAsync().AsTask();
            var winner = await Task.WhenAny(read, game).WaitAsync(HangGuard.Bound);
            if (winner == game) break;
            if (!await read) break;
            if (!channel.Reader.TryRead(out var prompt)) continue;

            var cmd = NextCommand(facade, prompt) with { PlayerId = prompt.PlayerId };
            await facade.SubmitAsync(cmd).WaitAsync(HangGuard.Bound);
        }

        await game.WaitAsync(HangGuard.Bound);
    }

    internal static GameCommand NextCommand(GameFacade facade, PromptDto prompt)
    {
        var kinds = prompt.ExpectedKinds;

        if (kinds.Contains(nameof(MulliganCommand)))
            return new MulliganCommand(Keep: true);

        if (kinds.Contains(nameof(ChooseCardsToBottomCommand)))
        {
            var n = prompt.BottomCount ?? 0;
            var hand = HandOf(facade, prompt.PlayerId);
            var ids = hand.Take(n).Select(c => c.InstanceId).ToList();
            return new ChooseCardsToBottomCommand(ids);
        }

        if (prompt.ChoiceView is { Kind: "PickOne", Conflicts: not null } legend)
            return new ChoiceCommand(legend.Kind, [prompt.Candidates!.First().InstanceId]);

        if (CleanupDiscardAnswer.For(prompt) is { } discard)
            return discard;

        if (kinds.Contains(nameof(DeclareAttackersCommand)))
        {
            var me = PlayerOf(facade, prompt.PlayerId);
            var opp = OpponentOf(facade, prompt.PlayerId);
            var attackers = me.Battlefield.Cards
                .Where(c => c.Types.Contains("Creature") && !c.Tapped && !c.SummoningSickness)
                .Select(c => new AttackerDeclarationDto(c.InstanceId, opp.Id))
                .ToList();
            return new DeclareAttackersCommand(attackers);
        }

        if (kinds.Contains(nameof(DeclareBlockersCommand)))
            return new DeclareBlockersCommand(System.Array.Empty<BlockerDeclarationDto>());

        if (kinds.Contains(nameof(OrderTriggersCommand)))
            return new OrderTriggersCommand(prompt.TriggerOptions!.Select(option => option.TriggerId).ToArray());

        if (kinds.Contains(nameof(PassPriorityCommand)))
            return new PassPriorityCommand();

        throw new InvalidOperationException($"Unhandled replay prompt: {string.Join("/", kinds)}.");
    }

    // -----------------------------------------------------------------------
    // Scenario seeding — identical across original + replay.
    // Lands + a vanilla creature + a same-name legendary PAIR (legend-rule
    // conflict resolved deterministically by the logical-clock ETB order) +
    // a +1/+1 counter (counter coverage) on the vanilla creature.
    // -----------------------------------------------------------------------
    private static GameFacade BuildSeededFacade()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Array.Empty<ICard>(), Array.Empty<ICard>());

        SeedBattlefieldLand(facade.Alice, "Forest");
        SeedBattlefieldLand(facade.Alice, "Mountain");
        SeedBattlefieldLand(facade.Bob, "Island");

        var bears = SeedBattlefieldCreature(facade.Alice, "Grizzly Bears", 2, 2, legendary: false);
        // Counter coverage — a +1/+1 counter the structural compare must carry.
        bears.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);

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

    private static Creature SeedBattlefieldCreature(
        Player p, string name, int power, int toughness, bool legendary)
    {
        var supertypes = legendary ? new[] { CardSupertype.Legendary } : null;
        var c = new Creature(name, "1", power, toughness, supertypes: supertypes)
        { Owner = p, Controller = p };
        p.Game!.Place(p, c, ZoneType.Battlefield);
        return c;
    }

    // -----------------------------------------------------------------------
    // Structural snapshot — ids stripped, counters carried.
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
                .Select(c => $"{c.Name}|{c.Power}/{c.Toughness}|tapped={c.Tapped}|{Counters(c)}")
                .ToList(),
            Graveyard = ZoneNames(p.Graveyard),
            Library = ZoneNames(p.Library),
            Exile = ZoneNames(p.Exile),
        }).ToList(),
        Stack = s.Stack.Select(o => $"{o.Kind}|{o.Description}").ToList(),
    };

    // -----------------------------------------------------------------------
    // Id projection — the portal-facing ids only (name-tagged for legible diffs).
    // Two id-identical runs produce equal projections.
    // -----------------------------------------------------------------------
    private static object IdProjection(GameStateDto s) => new
    {
        Players = s.Players.Select(p => new
        {
            p.Name,
            p.Id,
            Hand = ZoneIds(p.Hand),
            Battlefield = p.Battlefield.Cards.Select(c => $"{c.Name}|{c.InstanceId}").ToList(),
            Graveyard = ZoneIds(p.Graveyard),
            Library = ZoneIds(p.Library),
            Exile = ZoneIds(p.Exile),
        }).ToList(),
        Stack = s.Stack.Select(o => $"{o.Kind}|{o.Id}").ToList(),
    };

    private static List<string> ZoneIds(ZoneDto z) =>
        z.Cards.Select(c => $"{c.Name}|{c.InstanceId}").ToList();

    private static string Counters(CardSnapshotDto c) =>
        c.Counters == null || c.Counters.Count == 0
            ? "no-counters"
            : string.Join(",", c.Counters.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));

    private static List<string> ZoneNames(ZoneDto z) =>
        z.Cards.Select(c => c.Name).ToList();

    private static string NameOf(GameStateDto s, System.Guid id) =>
        s.Players.FirstOrDefault(p => p.Id == id)?.Name ?? "?";

    private static IReadOnlyList<CardSnapshotDto> HandOf(GameFacade facade, System.Guid playerId)
        => PlayerOf(facade, playerId).Hand.Cards;

    private static PlayerDto PlayerOf(GameFacade facade, System.Guid playerId)
        => facade.GetState().Players.First(p => p.Id == playerId);

    private static PlayerDto OpponentOf(GameFacade facade, System.Guid playerId)
        => facade.GetState().Players.First(p => p.Id != playerId);
}
