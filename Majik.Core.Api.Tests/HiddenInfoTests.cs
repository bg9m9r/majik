using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

public class HiddenInfoTests
{
    [Fact]
    public void SpectatorView_RevealsAllHands()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        SeedHand(alice, "AliceSecret");
        SeedHand(bob, "BobSecret");

        var dto = StateSnapshotter.Snapshot(
            Guid.NewGuid(), 1, StepStateType.PreCombatMain, alice,
            new[] { alice, bob }, game.Services.Stack,
            viewer: null);

        dto.Players.Single(p => p.Name == "Alice").Hand.Cards[0].Name.Should().Be("AliceSecret");
        dto.Players.Single(p => p.Name == "Bob").Hand.Cards[0].Name.Should().Be("BobSecret");
    }

    [Fact]
    public void AliceView_HidesBobsHand_RevealsOwn()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        SeedHand(alice, "AliceSecret");
        SeedHand(bob, "BobSecret");

        var dto = StateSnapshotter.Snapshot(
            Guid.NewGuid(), 1, StepStateType.PreCombatMain, alice,
            new[] { alice, bob }, game.Services.Stack,
            viewer: alice);

        dto.Players.Single(p => p.Name == "Alice").Hand.Cards[0].Name.Should().Be("AliceSecret");
        dto.Players.Single(p => p.Name == "Bob").Hand.Cards[0].Name.Should().Be("(hidden)");
    }

    [Fact]
    public void Library_AlwaysHidden_EvenToOwner()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var c = new Card("LibSecret", "");
        game.Place(alice, c, ZoneType.Library);

        var dto = StateSnapshotter.Snapshot(
            Guid.NewGuid(), 1, StepStateType.PreCombatMain, alice,
            new[] { alice }, game.Services.Stack,
            viewer: alice);

        dto.Players[0].Library.Cards.Should().ContainSingle()
            .Which.Name.Should().Be("(hidden)");
    }

    [Fact]
    public void Battlefield_PublicEvenWithViewer()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = bob, Controller = bob };
        game.Place(bob, bear);

        var dto = StateSnapshotter.Snapshot(
            Guid.NewGuid(), 1, StepStateType.PreCombatMain, alice,
            new[] { alice, bob }, game.Services.Stack,
            viewer: alice);

        dto.Players.Single(p => p.Name == "Bob").Battlefield.Cards[0].Name.Should().Be("Bear");
    }

    private static void SeedHand(Player player, string name)
    {
        var c = new Card(name, "");
        c.SetOwner(player);
        player.Game!.Place(player, c, ZoneType.Hand);
    }
}
