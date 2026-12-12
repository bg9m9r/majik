using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

public class DividedSpellForkTests
{
    [Fact]
    [StackWitness(typeof(Spell))]
    public async Task ArcLightning_RestoresAnnouncedSharesAndReportsMissingProgram()
    {
        using var live = new TestGame(carol: new());
        var card = live.Place(live.Alice, "Arc Lightning", ZoneType.Hand);
        live.AddMana(live.Alice, "2R");
        live.Script(live.Alice).QueueTargets([live.Bob, live.Carol]);
        live.Script(live.Alice).QueueDamageDivision(1, 2);
        (await live.CastAsync(live.Alice, card)).Should().BeTrue();

        var before = StateFingerprint.Of(live.Players, live.Services.Stack, live.Services.Triggers.PendingCount,
            includeStackIdentity: true);
        var fork = Fork();
        var bob = fork.State.PlayerMap[live.Bob];
        var carol = fork.State.PlayerMap[live.Carol];
        var spell = Assert.IsType<Spell>(fork.State.Stack!.Top);
        live.Services.Stack.TopEntryId.Should().Be(spell.Id);
        spell.DamageDivisionSlot.Should().Be(0);
        spell.HeldTargetsForChange().Slots.Should().ContainSingle().Which.Select(t => t.Chosen).Should().Equal(bob, carol);
        spell.ChosenDamageDivision!.Select(share => (share.Target, share.TargetSlotPosition, share.Amount))
            .Should().Equal((bob, 0, 1), (carol, 1, 2));

        // CR 405, 601.2d: the driver sees the announced occurrence and its shares.
        Assert.Same(fork.State.Stack, fork.Game.Services.Stack);
        Assert.Same(spell, fork.Game.Services.Stack.Top);
        var entryId = live.Services.Stack.TopEntryId!.Value;
        fork.Game.Services.Stack.TopEntryId.Should().Be(entryId);
        fork.State.StackCopyIssues.Should().Equal(
            new StackCopyIssue(0, entryId, StackCopyKind.Spell, StackCopyReason.MissingSpellProgram));
        fork.State.IncompleteStackEntryCount.Should().Be(1);

        var snapshot = StateFingerprint.Of(fork.Game.Players, fork.Game.Services.Stack,
            fork.Game.Services.Triggers.PendingCount, includeStackIdentity: true);
        Assert.Equal(fork.State.StackCopyIssues,
            Assert.Throws<IncompleteStackCopyException>(() => fork.Driver).Issues);
        var error = await Assert.ThrowsAsync<IncompleteStackCopyException>(async () =>
            await fork.ResumeAsync(PhaseStateType.PreCombatMain, fork.State.PlayerFor(live.Alice), 1, 1));
        Assert.Equal(fork.State.StackCopyIssues, error.Issues);
        StateFingerprint.Of(fork.Game.Players, fork.Game.Services.Stack,
            fork.Game.Services.Triggers.PendingCount, includeStackIdentity: true).Should().Be(snapshot);
        (bob.LifeTotal, carol.LifeTotal).Should().Be((20, 20));
        StateFingerprint.Of(live.Players, live.Services.Stack, live.Services.Triggers.PendingCount,
            includeStackIdentity: true)
            .Should().Be(before);

        await live.ResolveAsync();
        (live.Bob.LifeTotal, live.Carol.LifeTotal).Should().Be((19, 18));

        SandboxGame Fork() => SandboxGame.From(live.Players, new GameRandom(1),
            _ => new ScriptedAgent { PlainAnswers = true }, live.Services.Stack,
            live.Services.TurnState, EmbeddedCardRepository.Shared);
    }

    [Fact]
    public async Task RestoreIsSilentAndKeepsRepeatedEntryAndObjectIds()
    {
        using var live = new TestGame();
        var shock = live.Place(live.Alice, "Shock", ZoneType.Hand);
        live.AddMana(live.Alice, "R");
        (await live.CastAsync(live.Alice, shock, live.Bob)).Should().BeTrue();
        var original = Assert.IsType<Spell>(live.Services.Stack.Top);
        live.Services.Stack.Push(original);
        var (game, state) = GameBuilder.BuildCopy(live.Players);
        var nextId = ((DeterministicIdSource)game.IdSource!).ForACopy().NextId();
        var added = new List<StackObjectAddedEvent>();
        var targeted = new List<TargetsChosenEvent>();
        game.Services.EventBus.Subscribe<StackObjectAddedEvent>(added.Add);
        game.Services.EventBus.Subscribe<TargetsChosenEvent>(targeted.Add);
        using (game.EnterScope())
            game.Services.Stack.RestoreFrom(live.Services.Stack, state.CardMap, state.PlayerMap, state.Rebinder);

        var restored = Assert.IsType<Spell>(game.Services.Stack.Top);
        restored.Id.Should().Be(original.Id);
        restored.Timestamp.Should().Be(original.Timestamp);
        game.Services.Stack.GetAll().Should().Equal(restored, restored);
        game.Services.Stack.GetEntryIds().Should().Equal(live.Services.Stack.GetEntryIds());
        game.IdSource!.NextId().Should().Be(nextId);
        added.Should().BeEmpty();
        targeted.Should().BeEmpty();
    }

    [Fact]
    public async Task TargetOutsideSelectedSeats_IsReportedWithoutRetainingThePlayer()
    {
        using var live = new TestGame(carol: new());
        var shock = live.Place(live.Alice, "Shock", ZoneType.Hand);
        live.AddMana(live.Alice, "R");
        (await live.CastAsync(live.Alice, shock, live.Carol)).Should().BeTrue();

        var (copy, state) = GameBuilder.BuildCopy([live.Alice, live.Bob], live.Services.Stack);

        state.StackCopyIssues.Should().Equal(new StackCopyIssue(0, live.Services.Stack.TopEntryId!.Value,
            StackCopyKind.Spell, StackCopyReason.MissingSpellProgram | StackCopyReason.UnmappedOperand));
        state.IncompleteStackEntryCount.Should().Be(1);
        GameGraph.Of(copy).SharedWith(GameGraph.Of(live.Game)).Should().BeEmpty();
    }

    [Fact]
    public async Task ResponseTargetsTheLowerSpellInEachDriverStack()
    {
        using var live = new TestGame(carol: new());
        var shock = live.Place(live.Alice, "Shock", ZoneType.Hand);
        var response = live.Place(live.Bob, "Counterspell", ZoneType.Hand);
        live.AddMana(live.Alice, "R");
        live.AddMana(live.Bob, "UU");
        (await live.CastAsync(live.Alice, shock, live.Carol)).Should().BeTrue();
        (await live.CastAsync(live.Bob, response, live.Services.Stack.Top!)).Should().BeTrue();

        var fork = SandboxGame.From(live.Players, new GameRandom(1), _ => new ScriptedAgent { PlainAnswers = true },
            live.Services.Stack, live.Services.TurnState, EmbeddedCardRepository.Shared);
        var child = SandboxGame.From(fork.Game.Players, new GameRandom(1), _ => new ScriptedAgent { PlainAnswers = true },
            fork.State.Stack, fork.Game.Services.TurnState, EmbeddedCardRepository.Shared);
        foreach (var copy in new[] { child, fork })
        {
            var view = copy.State.Stack!;
            view.GetEntryIds().Should().Equal(live.Services.Stack.GetEntryIds());
            var spells = view.GetAll().Cast<Spell>().ToArray();
            spells[1].ChosenTargets.Should().ContainSingle().Which.Should().BeSameAs(spells[0]);
            Assert.Same(view, copy.Game.Services.Stack);
            view.Count.Should().Be(2);
            copy.State.StackCopyIssues.Should().Equal(live.Services.Stack.GetEntryIds().Select((id, ordinal) =>
                new StackCopyIssue(ordinal, id, StackCopyKind.Spell, StackCopyReason.MissingSpellProgram)));
            spells[1].HeldTargetsForChange().Slots.Single().Single().StackObject.Should().Be(spells[0].Id);
        }

        await live.ResolveAsync();
        live.Carol.LifeTotal.Should().Be(20);
        live.Alice.Zones.Graveyard.GetCards().Should().Contain(shock);
        live.Bob.Zones.Graveyard.GetCards().Should().Contain(response);
    }
}
