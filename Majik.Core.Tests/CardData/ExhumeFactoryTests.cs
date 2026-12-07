using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="ExhumeFactory"/>.
///
/// Exhume — Sorcery {1}{B} (Urza's Saga):
///   "Each player returns a creature card from their graveyard to the
///    battlefield."
/// </summary>
public class ExhumeFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void Exhume_Identity()
    {
        // Not in the card data, so TestGame cannot build it by name: factory calls.
        var c = ExhumeFactory.Create(_alice);

        c.Name.Should().Be("Exhume");
        c.Should().BeOfType<Sorcery>();
        c.ManaCost.Should().Be("{1}{B}");
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void Exhume_DispatchesViaNamedCardFactory()
    {
        var c = NamedCardFactory.Create("Exhume", _alice);

        c.Should().BeOfType<Sorcery>();
        c.Name.Should().Be("Exhume");
        c.ManaCost.Should().Be("{1}{B}");
    }

    [Fact]
    public void Exhume_Resolve_CasterOnly_ReturnsFirstCreatureCard()
    {
        var alice = _game.Alice;

        // Instant + Creature in graveyard — only the creature is eligible.
        var bolt = new Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(alice);
        _game.Place(alice, bolt, ZoneType.Graveyard);

        var giant = new Creature("Hill Giant", "{3}{R}", 3, 3);
        giant.SetOwner(alice);
        _game.Place(alice, giant, ZoneType.Graveyard);

        foreach (var effect in ExhumeFactory.BuildResolveEffect(alice))
        {
            effect.Execute();
        }

        giant.Zone.Should().Be(ZoneType.Battlefield,
            "the creature is returned to the battlefield under its owner's control");
        alice.Zones.Battlefield.GetCards().Should().Contain(giant);
        giant.Controller.Should().BeSameAs(alice);

        bolt.Zone.Should().Be(ZoneType.Graveyard,
            "non-creature cards are not eligible");
    }

    [Fact]
    public void Exhume_Resolve_EachPlayerReturnsTheirOwnCreature()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;

        var aliceGiant = new Creature("Hill Giant", "{3}{R}", 3, 3);
        aliceGiant.SetOwner(alice);
        _game.Place(alice, aliceGiant, ZoneType.Graveyard);

        var bobBear = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bobBear.SetOwner(bob);
        _game.Place(bob, bobBear, ZoneType.Graveyard);

        // Resolve through a live GameContext so "each player" reads
        // ctx.Game.AllPlayers (the production path) — both players return.
        ContextResolve.ResolveEffects(
            ExhumeFactory.BuildResolveEffect(alice), alice, alice, bob);

        aliceGiant.Zone.Should().Be(ZoneType.Battlefield);
        alice.Zones.Battlefield.GetCards().Should().Contain(aliceGiant);
        aliceGiant.Controller.Should().BeSameAs(alice,
            "each player returns to their OWN battlefield (printed wording)");

        bobBear.Zone.Should().Be(ZoneType.Battlefield);
        bob.Zones.Battlefield.GetCards().Should().Contain(bobBear);
        bobBear.Controller.Should().BeSameAs(bob,
            "Bob's creature returns under Bob's control");
    }

    [Fact]
    public void Exhume_Resolve_EmptyGraveyard_SkipsPlayer()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;

        // Only Bob has a creature in their graveyard.
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bear.SetOwner(bob);
        _game.Place(bob, bear, ZoneType.Graveyard);
        // With no agent, asking Alice to pick from an empty graveyard would
        // throw; a script would answer it and hide a missing skip.
        AgentRegistry.Remove(alice);

        var act = () => ContextResolve.ResolveEffects(
            ExhumeFactory.BuildResolveEffect(alice), alice, alice, bob);

        act.Should().NotThrow("empty graveyard → that player is skipped");

        alice.Zones.Battlefield.GetCards().Should().BeEmpty(
            "Alice has no creature card to return");
        bob.Zones.Battlefield.GetCards().Should().Contain(bear,
            "Bob still returns his creature");
    }

    [Fact]
    public void Exhume_Resolve_RoutesThroughZoneService_PublishesCardMovedEvent()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var zones = _game.Services.Zones;

        var movedEvents = new List<CardMovedEvent>();
        bus.Subscribe<CardMovedEvent>(movedEvents.Add);

        var giant = new Creature("Hill Giant", "{3}{R}", 3, 3);
        giant.SetOwner(alice);
        _game.Place(alice, giant, ZoneType.Graveyard);

        foreach (var effect in ExhumeFactory.BuildResolveEffect(alice, zoneService: zones))
        {
            effect.Execute();
        }

        movedEvents.Should().ContainSingle(
            e => ReferenceEquals(e.Card, giant)
                 && e.FromZone == ZoneType.Graveyard
                 && e.ToZone == ZoneType.Battlefield,
            "graveyard → battlefield routes through ZoneService so ETB triggers fire (CR 603.6a)");
    }
}
