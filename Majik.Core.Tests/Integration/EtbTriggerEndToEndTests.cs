using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Integration;

/// <summary>
/// End-to-end: Soul-Warden analog. A creature with "When ~ enters the
/// battlefield, you gain 1 life" enters → trigger fires → enqueued → drained
/// at next priority → resolves → life increases.
/// </summary>
public class EtbTriggerEndToEndTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void SoulWarden_GainsLifeOnSelfEnter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var zones = _game.Services.Zones;
        var alice = _game.Alice;
        var bob = _game.Bob;
        var priority = _game.Services.Priority;
        var resolver = _game.Services.Resolver;

        var warden = _game.Place(alice, new Creature("Soul Warden", "W", 1, 1) { Owner = alice }, ZoneType.Hand);
        var etb = new TriggeredAbility(
            warden, alice,
            Triggers.OnEnterBattlefieldSelf(warden),
            effects: new IEffect[] { new Effect("gain 1 life", () => alice.GainLife(1)) });
        warden.AddAbility(etb);
        triggers.BindCard(warden);

        // Cast resolves → card moves to battlefield via ZoneService.
        zones.MoveCardTo(warden, ZoneType.Battlefield, controller: alice);

        // Trigger should have been queued by TriggerManager via SubscribeAll.
        triggers.PendingCount.Should().Be(1);
        alice.LifeTotal.Should().Be(20);

        // Next time a player would receive priority, drain occurs.
        priority.InitializeForPhase(alice);

        triggers.PendingCount.Should().Be(0);
        stack.Count.Should().Be(1);

        // Both players pass priority — resolver pops + resolves.
        resolver.ResolveTop(stack);

        alice.LifeTotal.Should().Be(21);
        stack.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void TwoSoulWardens_ApnapOrderedOntoStack()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var zones = _game.Services.Zones;
        var alice = _game.Alice;
        var bob = _game.Bob;
        var priority = _game.Services.Priority;

        // Both players control a Soul Warden analog that triggers on ANY
        // creature entering the battlefield.
        var aliceWarden = MakeAnyEtbLifeGainer("Alice Warden", alice);
        var bobWarden = MakeAnyEtbLifeGainer("Bob Warden", bob);
        _game.Place(alice, aliceWarden);
        _game.Place(bob, bobWarden);
        triggers.BindCard(aliceWarden);
        triggers.BindCard(bobWarden);

        // A third creature enters.
        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2) { Owner = alice }, ZoneType.Hand);
        zones.MoveCardTo(bear, ZoneType.Battlefield, controller: alice);

        triggers.PendingCount.Should().Be(2);

        // Drain — active player (Alice) trigger goes on stack first → Bob's on top.
        priority.InitializeForPhase(alice);

        stack.Count.Should().Be(2);
        var top = stack.Top!;
        ((ITriggeredAbility)top).Controller.Should().BeSameAs(bob,
            because: "APNAP push order leaves the NAP's trigger on top, so it resolves first");
    }

    private static Creature MakeAnyEtbLifeGainer(string name, Player controller)
    {
        var card = new Creature(name, "W", 1, 1) { Owner = controller };
        var ability = new TriggeredAbility(
            card, controller,
            Triggers.OnAnyCreatureEntersBattlefield(),
            effects: new IEffect[] { new Effect("gain 1", () => controller.GainLife(1)) });
        card.AddAbility(ability);
        return card;
    }
}
