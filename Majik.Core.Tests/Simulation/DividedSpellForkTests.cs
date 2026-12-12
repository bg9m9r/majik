using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

public class DividedSpellForkTests
{
    [Fact]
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
        var fork = SandboxGame.From(live.Players, new GameRandom(1),
            _ => new ScriptedAgent { PlainAnswers = true }, live.Services.Stack,
            live.Services.TurnState, EmbeddedCardRepository.Shared);
        var bob = fork.State.PlayerMap[live.Bob];
        var carol = fork.State.PlayerMap[live.Carol];
        var spell = Assert.IsType<Majik.Core.Spells.Spell>(fork.State.Stack!.Top);
        spell.DamageDivisionSlot.Should().Be(0);
        spell.HeldTargetsForChange().Slots.Should().ContainSingle().Which.Select(t => t.Chosen).Should().Equal(bob, carol);
        spell.ChosenDamageDivision!.Select(share => (share.Target, share.TargetSlotPosition, share.Amount))
            .Should().Equal((bob, 0, 1), (carol, 1, 2));

        // Known gap #5533. CR 117.4: all three seats pass, so the driver's stack
        // should resolve Arc Lightning with its announced damage division.
        Assert.NotSame(fork.State.Stack, fork.Game.Services.Stack);
        Assert.Null(fork.Game.Services.Stack.Top);
        using (fork.Driver.Open()) await fork.Driver.PriorityRoundAsync();
        Assert.Same(spell, fork.State.Stack.Top);
        (bob.LifeTotal, carol.LifeTotal).Should().Be((20, 20));
        StateFingerprint.Of(live.Players, live.Services.Stack, live.Services.Triggers.PendingCount,
            includeStackIdentity: true)
            .Should().Be(before);

        await live.ResolveAsync();
        (live.Bob.LifeTotal, live.Carol.LifeTotal).Should().Be((19, 18));
    }
}
