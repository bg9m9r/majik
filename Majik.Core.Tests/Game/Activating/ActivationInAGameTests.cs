using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using Artifact = Majik.Core.Cards.Artifact;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Game.Activating;

/// <summary>
/// CR 602.2 — an activation taken as a game takes it: what goes on the stack,
/// what is chosen and recorded, and what is paid.
/// </summary>
public sealed class ActivationInAGameTests : IDisposable
{
    private readonly TestGame _game = new();
    public ActivationInAGameTests() => _game.SetTurn(Alice);
    public void Dispose() => _game.Dispose();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Majik.Core.Stack.Stack Stack => _game.Services.Stack;

    private ActivatedAbility Ability(
        ICost[]? costs = null, IEffect[]? effects = null, TargetRequest[]? targets = null)
    {
        var source = _game.Place(Alice, new Artifact("Staff of Fire", ""));
        return new ActivatedAbility(source, Alice, costs: costs, effects: effects, targetRequests: targets);
    }

    private static TargetRequest APlayer(Player player) => new("target player", 1, 1, new object[] { player });

    [Fact]
    public async Task TheAbilityGoesOnTheStack_AsItsOwnObject_AndIsAnnounced()
    {
        var effect = new Effect("eff", () => { });
        var request = APlayer(Bob);
        var ability = Ability(effects: [effect], targets: [request]);
        var fired = _game.Record<AbilityActivatedEvent>();
        var targeted = _game.Record<TargetsChosenEvent>();

        (await _game.ActivateAsync(Alice, ability, Bob)).Should().BeTrue();

        var onStack = Stack.Top.Should().BeOfType<ActivatedAbility>().Subject;
        onStack.Should().NotBeSameAs(ability, "CR 602.2a — an object of its own");
        onStack.Effects.Should().Equal(effect);
        onStack.TargetRequests.Should().Equal(request);
        fired.Should().ContainSingle().Which.Ability.Should().BeSameAs(onStack);
        targeted.Should().ContainSingle();
    }

    [Fact]
    public async Task ManaInThePool_PaysWithoutAPrompt()
    {
        var ability = Ability([new ManaCostCost("R")]);
        _game.AddMana(Alice, "R");

        (await _game.ActivateAsync(Alice, ability)).Should().BeTrue();

        Alice.ManaPool.IsEmpty.Should().BeTrue();
        Stack.Count.Should().Be(1);
    }

    [Fact]
    public async Task AnUnpayableCost_NeverReachesTheStack()
    {
        // #4492 — CR 602.2b, 732.1.
        var ability = Ability([new ManaCostCost("1")]);
        var fired = _game.Record<AbilityActivatedEvent>();

        (await _game.ActivateAsync(Alice, ability)).Should().BeFalse();

        Stack.Count.Should().Be(0);
        fired.Should().BeEmpty();
    }

    [Fact]
    public async Task TargetsAreChosenPerRequest_AndRecordedOnTheAbility()
    {
        var ability = Ability(targets: [APlayer(Bob), APlayer(Alice)]);

        await _game.ActivateAsync(Alice, ability, Bob, Alice);

        ability.ChosenTargets.Should().HaveCount(2);
        ability.ChosenTargets[0].Should().Equal(Bob);
        ability.ChosenTargets[1].Should().Equal(Alice);
    }

    [Fact]
    public async Task AnXInTheCost_IsAnnounced_AndPaidAsThatMuchMana()
    {
        // CR 601.2b, 107.3.
        var ability = Ability([new ManaCostCost("1X")]);
        _game.AddMana(Alice, "4");
        _game.Script(Alice).QueueX(3);

        (await _game.ActivateAsync(Alice, ability)).Should().BeTrue();

        ability.ChosenX.Should().BeNull("the printed ability is reusable");
        ((ActivatedAbility)Stack.Top!).ChosenX.Should().Be(3);
        Alice.ManaPool.IsEmpty.Should().BeTrue("{1} and {3} for X");
    }

    [Fact]
    public async Task ACostWithoutX_AsksForNone()
    {
        var ability = Ability([new ManaCostCost("2")]);
        _game.AddMana(Alice, "2");

        // No X queued: asking for one would throw.
        (await _game.ActivateAsync(Alice, ability)).Should().BeTrue();

        ability.ChosenX.Should().BeNull();
    }

    [Fact]
    public async Task TheEffectsResolve()
    {
        var executed = false;
        var ability = Ability(effects: [new Effect("flag", () => executed = true)]);

        await _game.ActivateAsync(Alice, ability);
        await _game.ResolveAsync();

        executed.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASacrificeCost_AnnouncesTheSacrifice(bool bound)
    {
        // CR 701.21 — the cost is paid on the game's bus, whichever cost class
        // the card uses.
        var source = _game.Place(Alice, new Creature("Mogg Fanatic", "R", 1, 1));
        ICost sacrifice = bound ? new SacrificeSelfCost(source) : AdditionalCost.Sacrifice(source);
        var ability = new ActivatedAbility(source, Alice, costs: [sacrifice]);
        var sacrificed = _game.Record<PermanentSacrificedEvent>();

        await _game.ActivateAsync(Alice, ability);

        source.Zone.Should().Be(Majik.Core.Zones.ZoneType.Graveyard);
        sacrificed.Should().ContainSingle().Which.SacrificedCard.Should().BeSameAs(source);
    }

    [Fact]
    public void SetChosenTargets_ReplacesExisting_AndNullEmpties()
    {
        var ability = Ability();

        ability.SetChosenTargets([new object[] { Bob }]);
        ability.SetChosenTargets([new object[] { Alice }, new object[] { Bob }]);
        ability.ChosenTargets.Should().HaveCount(2);

        ability.SetChosenTargets(null!);
        ability.ChosenTargets.Should().BeEmpty();
    }
}
