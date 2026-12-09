using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Payments;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// CR 720.1 — while a player controls another, the controller makes the
/// choices. Engine code that looked the controlled player's agent up itself
/// skipped that; asking the game's channel does not (#4611).
/// </summary>
public sealed class ControlledPlayerChoicesTests
{
    [Fact]
    public void TheLegendRuleChoice_OfAControlledPlayer_IsMadeByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var first = game.Place(bob, "Thalia, Guardian of Thraben");
        var second = game.Place(bob, "Thalia, Guardian of Thraben");
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        game.Script(alice).QueueChoice(_ => [second]);
        game.Script(bob).QueueChoice(_ => [first]);

        game.CheckStateBasedActions();

        second.Zone.Should().Be(ZoneType.Battlefield, "Alice chooses what Bob keeps");
        first.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>A cost asked while something resolves: the controller of the
    /// payer says whether it is paid.</summary>
    [Fact]
    public async Task WhetherAControlledPlayerPays_IsSaidByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var controller = new Paying();
        var controlled = new Paying();
        game.SetAgent(alice, controller);
        game.SetAgent(bob, controlled);
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        using var scope = game.Game.EnterScope();

        var paid = await ResolutionPayment.TryPayAsync(
            PaymentOffer.LoseUnless(bob, ManaCost.Zero, source: null),
            ResolutionContext.For(alice, agent: null, game: null, chosenTargets: null, CancellationToken.None));

        paid.Should().BeTrue();
        controller.Asked.Should().Be(1);
        controlled.Asked.Should().Be(0);
    }

    /// <summary>A card's own pick: Mistbreath Elder used to look up the
    /// controlled player's agent itself (#5172).</summary>
    [Fact]
    public async Task WhichCreatureAControlledPlayerReturns_IsChosenByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        game.Place(bob, "Mistbreath Elder");
        var bears = game.Place(bob, "Grizzly Bears");
        var elves = game.Place(bob, "Llanowar Elves");
        var controller = new Returning(elves);
        var controlled = new Returning(bears);
        game.SetAgent(alice, controller);
        game.SetAgent(bob, controlled);
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        game.SetTurn(bob, StepStateType.Upkeep);

        await game.BeginStepAsync(StepStateType.Upkeep);
        await game.ResolveAsync();

        elves.Zone.Should().Be(ZoneType.Hand, "Alice chooses what Bob returns");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        controlled.Asked.Should().Be(0);
    }

    /// <summary>Fact or Fiction: the controller of the target opponent
    /// separates the piles (CR 720.1, 700.3; #5172).</summary>
    [Fact]
    public void TheFactOrFictionSplitOfAControlledOpponent_IsMadeByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        for (var i = 0; i < 5; i++)
        {
            var card = new Sorcery($"Card{i}", "{1}");
            card.SetOwner(alice);
            game.Place(alice, card, ZoneType.Library);
        }
        var controller = new Splitting(takeAll: true);
        var controlled = new Splitting(takeAll: false);
        game.SetAgent(alice, controller);
        game.SetAgent(bob, controlled);
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        using var scope = game.Game.EnterScope();

        var effects = FactOrFictionFactory.BuildDefinition(alice, raw => raw).EffectFactory(new ChosenSpellParams(
            ModeIndex: null, X: null, Targets: new IReadOnlyList<object>[] { new object[] { bob } },
            Mana: PaymentPlan.Empty));
        foreach (var effect in effects) effect.Execute();

        controlled.Asked.Should().Be(0, "Bob's own agent does not separate the piles");
        controller.Asked.Should().Be(5, "Alice puts each card in pile A for Bob");
        alice.Zones.Hand.Count.Should().Be(5, "Alice, as caster, takes pile A");
    }

    /// <summary>Phyrexian Obliterator: the controller of the source's
    /// controller chooses what is sacrificed (CR 720.1; #5172).</summary>
    [Fact]
    public async Task WhatAControlledPlayerSacrificesToPhyrexianObliterator_IsChosenByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var obliterator = game.Place(alice, "Phyrexian Obliterator");
        var blaster = game.Place(bob, "Grizzly Bears");
        var elves = game.Place(bob, "Llanowar Elves");
        var controller = new Returning(elves);
        var controlled = new Returning(blaster);
        game.SetAgent(alice, controller);
        game.SetAgent(bob, controlled);
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();

        game.Services.EventBus.Publish(new DamageDealtEvent(
            sourceCard: blaster, sourcePlayer: null, targetCard: obliterator, targetPlayer: null,
            amount: 1, damageType: DamageType.Combat));
        await game.ResolveAsync();

        elves.Zone.Should().Be(ZoneType.Graveyard, "Alice chooses what Bob sacrifices");
        blaster.Zone.Should().Be(ZoneType.Battlefield);
        controlled.Asked.Should().Be(0);
        controller.Asked.Should().Be(1);
    }

    private sealed class Splitting(bool takeAll) : StubAgent, IPlayerAgent
    {
        public int Asked { get; private set; }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default) =>
            Task.FromResult(PriorityAction.Pass);

        public Task<ICard?> ChooseFromPileAsync(
            Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, bool optional, BotIntent intent,
            CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(takeAll ? candidates[0] : null);
        }

        public Task<bool> ChooseYesNoAsync(GameContext? ctx, string question, string? sourceCardName,
            CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    private sealed class Returning(ICard pick) : StubAgent, IPlayerAgent
    {
        public int Asked { get; private set; }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default) =>
            Task.FromResult(PriorityAction.Pass);

        public Task<ICard?> ChooseFromBattlefieldAsync(
            Player chooser, IReadOnlyList<ICard> candidates, bool optional, BotIntent intent, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult<ICard?>(pick);
        }
    }

    private sealed class Paying : StubAgent, IPlayerAgent
    {
        public int Asked { get; private set; }

        public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(true);
        }
    }
}
