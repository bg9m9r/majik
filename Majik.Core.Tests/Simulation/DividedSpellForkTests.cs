using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

public class DividedSpellForkTests
{
    [Fact]
    [StackWitness(typeof(Spell))]
    public async Task ArcLightning_KeepsAnnouncedShares_ButForkPriorityOmitsTheSpell()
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

        // Known gap #5533. CR 117.4: all three seats pass, so the driver's stack
        // should resolve Arc Lightning with its announced damage division.
        Assert.NotSame(fork.State.Stack, fork.Game.Services.Stack);
        Assert.Null(fork.Game.Services.Stack.Top);
        var announcements = new List<TargetsChosenEvent>();
        fork.Bus.Subscribe<TargetsChosenEvent>(announcements.Add);
        using (fork.Driver.Open()) await fork.Driver.PriorityRoundAsync();
        announcements.Should().BeEmpty();
        Assert.Same(spell, fork.State.Stack.Top);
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
    public async Task ResponseTargetsTheLowerSpellInTheForkView_KnownGap5533()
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
            copy.Game.Services.Stack.Count.Should().Be(0);
            using (copy.Driver.Open()) await copy.Driver.PriorityRoundAsync();
            view.Count.Should().Be(2);
        }

        await live.ResolveAsync();
        live.Carol.LifeTotal.Should().Be(20);
        live.Alice.Zones.Graveyard.GetCards().Should().Contain(shock);
        live.Bob.Zones.Graveyard.GetCards().Should().Contain(response);
    }
}
