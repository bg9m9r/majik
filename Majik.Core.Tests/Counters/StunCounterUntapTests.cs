using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Counters;

/// <summary>
/// CR 122.1g — Stun counters. "If a permanent with a stun counter on it would
/// become untapped, instead remove a stun counter from it." Exercises the
/// untap-step replacement wired in <see cref="TurnDriver"/>.
/// </summary>
public class StunCounterUntapTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public StunCounterUntapTests()
    {
        UntapStepRestrictions.Clear();
        _game.SetAgent(_alice, new DeterministicBotAgent());
        _game.SetAgent(_bob, new DeterministicBotAgent());
    }

    public void Dispose() => UntapStepRestrictions.Clear();

    private void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            var c = Majik.Core.CardData.NamedCardFactory.Create("Mountain", p);
            _game.Place(p, c, ZoneType.Library);
        }
    }

    [Fact]
    public async Task StunCounter_PreventsOneUntap_ThenRemovesCounter()
    {
        // A tapped creature with one stun counter: at its controller's untap
        // step it stays tapped and the stun counter is removed (CR 122.1g).
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        _game.Place(_alice, bear);
        bear.Tap();
        bear.Counters.Add(CounterType.Stun, 1);

        SeedLibrary(_alice, 5);
        await _game.RunTurnAsync(_alice, 2);

        bear.IsTapped.Should().BeTrue(
            "a permanent with a stun counter does not untap (CR 122.1g)");
        bear.Counters.Count(CounterType.Stun).Should().Be(0,
            "one stun counter is removed instead of untapping");
    }

    [Fact]
    public async Task StunCounter_TwoCounters_NeedTwoUntapSteps()
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        _game.Place(_alice, bear);
        bear.Tap();
        bear.Counters.Add(CounterType.Stun, 2); // Kaito's −2 places two.

        SeedLibrary(_alice, 12);

        // First untap step: removes one counter, still tapped.
        await _game.RunTurnAsync(_alice, 2);
        bear.IsTapped.Should().BeTrue();
        bear.Counters.Count(CounterType.Stun).Should().Be(1);

        // Second untap step: removes the last counter, still tapped.
        await _game.RunTurnAsync(_alice, 4);
        bear.IsTapped.Should().BeTrue();
        bear.Counters.Count(CounterType.Stun).Should().Be(0);

        // Third untap step: no counters left → finally untaps.
        await _game.RunTurnAsync(_alice, 6);
        bear.IsTapped.Should().BeFalse(
            "with no stun counters left the permanent untaps normally");
    }

    [Fact]
    public async Task NoStunCounter_UntapsNormally()
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        _game.Place(_alice, bear);
        bear.Tap();

        SeedLibrary(_alice, 5);
        await _game.RunTurnAsync(_alice, 2);

        bear.IsTapped.Should().BeFalse("no stun counter — normal untap");
    }
}
