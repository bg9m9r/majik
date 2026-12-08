using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Game;

/// <summary>
/// End-to-end gameplay tests for planeswalker loyalty abilities (CR 606):
/// driving a real <see cref="TurnDriver.RunTurnAsync"/> turn, the active
/// player's agent activates a loyalty ability in its main phase; the loyalty
/// cost is paid as it goes on the stack, the effect resolves off the stack,
/// targets are prompted and the CHOSEN object is affected.
/// </summary>
public class LoyaltyAbilityDispatchTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Task RunTurnAsync(IPlayerAgent aliceAgent, IPlayerAgent bobAgent)
    {
        _game.SetAgent(_alice, aliceAgent);
        _game.SetAgent(_bob, bobAgent);
        return _game.RunTurnAsync(_alice, turn: 2);
    }

    private void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            _game.Place(p, "Mountain", ZoneType.Library);
        }
    }

    [Fact]
    public async Task PlusOne_ActivatedThroughTurn_RaisesLoyalty_AndResolvesEffect()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var tokenCreated = false;
        var pw = new Planeswalker("Test Walker", "{2}{U}", 3);
        _game.Place(_alice, pw);
        pw.AddAbility(new LoyaltyAbility(pw, +1, () => tokenCreated = true));

        var alice = new LoyaltyActivatingAgent(pw, loyaltyChange: +1);
        await RunTurnAsync(alice, new PassAgent());

        pw.Loyalty.Should().Be(4, "+1 raises loyalty 3 -> 4 (paid as it went on the stack)");
        tokenCreated.Should().BeTrue("the effect resolved off the stack");
        pw.LoyaltyAbilityActivatedThisTurn.Should().BeTrue("once-per-turn flag set");
        _stack.IsEmpty.Should().BeTrue("the loyalty ability resolved and left the stack");
    }

    [Fact]
    public async Task MinusAbility_ActivatedThroughTurn_LowersLoyalty()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var pw = new Planeswalker("Test Walker", "{2}{U}", 4);
        _game.Place(_alice, pw);
        pw.AddAbility(new LoyaltyAbility(pw, -2, () => { }));

        var alice = new LoyaltyActivatingAgent(pw, loyaltyChange: -2);
        await RunTurnAsync(alice, new PassAgent());

        pw.Loyalty.Should().Be(2, "−2 lowers loyalty 4 -> 2");
    }

    [Fact]
    public async Task LilianaMinus2_PromptsForTargetPlayer_ChosenPlayerSacrifices()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var liliana = (Planeswalker)_game.Place(_alice, "Liliana of the Veil");
        liliana.AddLoyalty(0); // ensure at base loyalty 3 (>= 2 for the −2).

        // Bob has a creature to sacrifice.
        var victim = _game.Place(_bob, new Creature("Tarmogoyf", "{1}{G}", 4, 5));

        // Agent activates the −2 and chooses Bob as the target player.
        var alice = new LoyaltyActivatingAgent(liliana, loyaltyChange: -2)
        { TargetChoice = _bob };
        await RunTurnAsync(alice, new PassAgent());

        liliana.Loyalty.Should().Be(1, "−2 lowers loyalty 3 -> 1");
        _bob.Zones.Graveyard.GetCards().Should().Contain(victim,
            "the chosen target player sacrificed a creature");
    }

    [Fact]
    public async Task KothPlus1_PromptsForTargetMountain_ChosenMountainUntaps()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var koth = (Planeswalker)_game.Place(_alice, "Koth of the Hammer");

        // Two Mountains; the agent will choose the second one. They are
        // re-tapped by the agent just before it activates the +1 (the turn's
        // untap step would otherwise have untapped both) so the resolution-time
        // untap of the CHOSEN Mountain is observable.
        var mtn1 = (Land)_game.Place(_alice, "Mountain");

        var mtn2 = (Land)_game.Place(_alice, "Mountain");

        var alice = new LoyaltyActivatingAgent(koth, loyaltyChange: +1)
        {
            TargetChoice = mtn2,
            BeforeActivation = () => { mtn1.Tap(); mtn2.Tap(); },
        };
        await RunTurnAsync(alice, new PassAgent());

        koth.Loyalty.Should().Be(4, "+1 raises loyalty 3 -> 4");
        mtn2.IsTapped.Should().BeFalse("the CHOSEN Mountain untapped");
        mtn1.IsTapped.Should().BeTrue("the non-chosen Mountain stayed tapped");
    }

    [Fact]
    public async Task GristMinus2_PromptsForDestroyTarget_ChosenPermanentIsDestroyed()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        // Alice controls a creature to sacrifice (supplied via the resolver —
        // "you may sacrifice" is a choice, not a target).
        var sac = _game.Place(_alice, new Creature("Sakura-Tribe Elder", "{1}{G}", 1, 1));

        var grist = GristFactory.Create(
            _alice,
            zones: _game.Services.Zones,
            sacrificeResolver: () => new[] { sac },
            destroyTargetResolver: null);
        _game.Place(_alice, grist);

        // Bob controls two creatures; the agent will choose the second to destroy.
        var decoy = _game.Place(_bob, new Creature("Llanowar Elves", "{G}", 1, 1));

        var victim = _game.Place(_bob, new Creature("Tarmogoyf", "{1}{G}", 4, 5));

        var alice = new LoyaltyActivatingAgent(grist, loyaltyChange: -2)
        { TargetChoice = victim };
        // CR 603.12 — the destroy is a reflexive trigger, queued on the game's
        // trigger manager.
        await RunTurnAsync(alice, new PassAgent());

        grist.Loyalty.Should().Be(1, "−2 lowers loyalty 3 -> 1");
        _alice.Zones.Graveyard.GetCards().Should().Contain(sac, "the chosen creature was sacrificed");
        _bob.Zones.Graveyard.GetCards().Should().Contain(victim, "the CHOSEN target was destroyed");
        _bob.Zones.Battlefield.GetCards().Should().Contain(decoy, "the non-chosen creature survived");
    }

    [Fact]
    public async Task TeferiMinus3_PromptsForTargetNonlandPermanent_ChosenGoesThirdFromTop()
    {
        SeedLibrary(_alice, 5);
        // Bob's library: two cards on top so "third from the top" is observable.
        var libTop = _game.Place(_bob, "Mountain", ZoneType.Library);
        var libSecond = _game.Place(_bob, "Mountain", ZoneType.Library);

        var teferi = (Planeswalker)_game.Place(_alice, "Teferi, Hero of Dominaria");

        // Bob controls two nonland permanents; the agent chooses the SECOND.
        var decoy = _game.Place(_bob, new Creature("Llanowar Elves", "{G}", 1, 1));

        var victim = _game.Place(_bob, new Creature("Tarmogoyf", "{1}{G}", 4, 5));

        var alice = new LoyaltyActivatingAgent(teferi, loyaltyChange: -3)
        { TargetChoice = victim };
        await RunTurnAsync(alice, new PassAgent());

        teferi.Loyalty.Should().Be(1, "−3 lowers loyalty 4 -> 1");
        _bob.Zones.Battlefield.GetCards().Should().Contain(decoy, "the non-chosen permanent survived");
        _bob.Zones.Battlefield.GetCards().Should().NotContain(victim, "the CHOSEN permanent left the battlefield");

        // The CHOSEN permanent is third from the top of its OWNER's library.
        var lib = _bob.Zones.Library.GetCards().ToList();
        lib[0].Should().BeSameAs(libTop);
        lib[1].Should().BeSameAs(libSecond);
        lib[2].Should().BeSameAs(victim, "the chosen nonland permanent is third from the top");
    }

    [Fact]
    public async Task TeferiPlus1_PromptsForUpToTwoLands_ChosenLandsUntapAtNextEndStep()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var teferi = (Planeswalker)_game.Place(_alice, "Teferi, Hero of Dominaria");

        // Three lands; the agent chooses two of them. They are re-tapped just
        // before activation (the untap step would otherwise have untapped them)
        // so the next-end-step untap of the CHOSEN lands is observable.
        var land1 = (Land)_game.Place(_alice, "Island");

        var land2 = (Land)_game.Place(_alice, "Plains");

        var land3 = (Land)_game.Place(_alice, "Swamp");

        var alice = new LoyaltyActivatingAgent(teferi, loyaltyChange: +1)
        {
            TargetChoices = new object[] { land1, land2 },
            BeforeActivation = () => { land1.Tap(); land2.Tap(); land3.Tap(); },
        };
        await RunTurnAsync(alice, new PassAgent());

        teferi.Loyalty.Should().Be(5, "+1 raises loyalty 4 -> 5");
        teferi.Abilities.OfType<DelayedTriggeredAbility>().Should()
            .ContainSingle("the +1 scheduled a delayed untap trigger");
        // The end step has passed inside the turn; the delayed trigger resolved.
        land1.IsTapped.Should().BeFalse("the first CHOSEN land untapped at the end step");
        land2.IsTapped.Should().BeFalse("the second CHOSEN land untapped at the end step");
        land3.IsTapped.Should().BeTrue("the non-chosen land stayed tapped");
    }

    [Fact]
    public async Task TeferiPlus1_LandChoiceIsDeferredToTheEndStep_LandPlayedAfterPlus1IsEligible()
    {
        // The deferral pay-down: the "up to two lands" choice locks in AT THE
        // END STEP (CR 603.3 + CR 603.7), not at +1 resolution. A land that
        // enters AFTER the +1 resolves but before the end step must therefore be
        // a legal choice for the untap — proving the choice is not captured early.
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var teferi = (Planeswalker)_game.Place(_alice, "Teferi, Hero of Dominaria");

        // A land that exists only AFTER the +1 — it is added to the battlefield
        // (tapped) by a side-effect that runs once the +1 ability has resolved.
        var lateLand = (Land)_game.Game.CreateCard(_alice, "Island");
        lateLand.ChangeController(_alice);

        var alice = new EndStepChoosesLateLandAgent(teferi, lateLand, _alice);
        await RunTurnAsync(alice, new PassAgent());

        teferi.Loyalty.Should().Be(5, "+1 raises loyalty 4 -> 5");
        lateLand.Zone.Should().Be(ZoneType.Battlefield,
            "the land entered after the +1 resolved");
        lateLand.IsTapped.Should().BeFalse(
            "a land that entered after +1 resolution was a legal end-step choice and untapped");
    }

    // -----------------------------------------------------------------------
    // Test agents.
    // -----------------------------------------------------------------------

    /// <summary>Agent that activates a specific loyalty ability the first time
    /// it is offered a priority window where it is legal, supplies a chosen
    /// target, then passes for the rest of the turn.</summary>
    private sealed class LoyaltyActivatingAgent : PassAgent
    {
        private readonly Planeswalker _walker;
        private readonly int _loyaltyChange;
        private bool _activated;

        public object? TargetChoice { get; init; }

        /// <summary>Multi-target choice (e.g. Teferi +1 "up to two lands"). When
        /// set, takes precedence over <see cref="TargetChoice"/>.</summary>
        public IReadOnlyList<object>? TargetChoices { get; init; }

        /// <summary>Side-effect run once, immediately before the activation is
        /// proposed (e.g. re-tap lands the untap step cleared).</summary>
        public System.Action? BeforeActivation { get; init; }

        public LoyaltyActivatingAgent(Planeswalker walker, int loyaltyChange)
        {
            _walker = walker;
            _loyaltyChange = loyaltyChange;
        }

        public override Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        {
            if (!_activated
                && ReferenceEquals(ctx.ActivePlayer, _walker.Controller)
                && ctx.CurrentPhase is { } phase && phase.IsMain()
                && ctx.Stack.Count == 0)
            {
                var ability = _walker.Abilities.OfType<LoyaltyAbility>()
                    .FirstOrDefault(a => a.LoyaltyChange == _loyaltyChange && a.CanActivate());
                if (ability != null)
                {
                    _activated = true;
                    BeforeActivation?.Invoke();
                    return Task.FromResult<PriorityAction>(
                        new PriorityAction.ActivateLoyaltyAbility(ability, System.Array.Empty<object>()));
                }
            }
            return Task.FromResult(PriorityAction.Pass);
        }

        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default)
        {
            if (TargetChoices != null)
                return Task.FromResult<IReadOnlyList<object>>(TargetChoices);
            if (TargetChoice != null)
                return Task.FromResult<IReadOnlyList<object>>(new[] { TargetChoice });
            return Task.FromResult<IReadOnlyList<object>>(System.Array.Empty<object>());
        }
    }

    /// <summary>Agent for the deferred-timing test: activates Teferi's +1 in the
    /// main phase; once the +1 has RESOLVED (the loyalty rose), drops a fresh
    /// tapped land onto the battlefield; then at the end-step target prompt picks
    /// that late land. Proves the land choice is made at the end step, not at +1
    /// resolution.</summary>
    private sealed class EndStepChoosesLateLandAgent : PassAgent
    {
        private readonly Planeswalker _teferi;
        private readonly Land _lateLand;
        private readonly Player _controller;
        private bool _activated;
        private bool _landDropped;

        public EndStepChoosesLateLandAgent(Planeswalker teferi, Land lateLand, Player controller)
        {
            _teferi = teferi;
            _lateLand = lateLand;
            _controller = controller;
        }

        public override Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        {
            if (!_activated
                && ReferenceEquals(ctx.ActivePlayer, _teferi.Controller)
                && ctx.CurrentPhase is { } phase && phase.IsMain()
                && ctx.Stack.Count == 0)
            {
                var ability = _teferi.Abilities.OfType<LoyaltyAbility>()
                    .FirstOrDefault(a => a.LoyaltyChange == +1 && a.CanActivate());
                if (ability != null)
                {
                    _activated = true;
                    return Task.FromResult<PriorityAction>(
                        new PriorityAction.ActivateLoyaltyAbility(ability, System.Array.Empty<object>()));
                }
            }

            // After the +1 has resolved (loyalty rose, stack empty), introduce a
            // brand-new tapped land that did NOT exist at +1 resolution time.
            if (_activated && !_landDropped && _teferi.Loyalty == 5 && ctx.Stack.Count == 0
                && _lateLand.Zone != ZoneType.Battlefield)
            {
                _landDropped = true;
                _controller.Zones.Battlefield.AddCard(_lateLand);
                _lateLand.Tap();
            }

            return Task.FromResult(PriorityAction.Pass);
        }

        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default)
        {
            // The end-step delayed trigger's land prompt: choose the late land if
            // it is among the offered candidates (it only exists post-+1).
            // #3982 — the prompt offers its gathered, filtered pool as LegalCandidates.
            if (request.LegalCandidates.Contains(_lateLand))
                return Task.FromResult<IReadOnlyList<object>>(new object[] { _lateLand });
            return Task.FromResult<IReadOnlyList<object>>(System.Array.Empty<object>());
        }
    }

    /// <summary>Agent that passes every priority window and declines all choices.</summary>
    private class PassAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        public virtual Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => Task.FromResult(PriorityAction.Pass);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => Task.FromResult(MulliganDecision.Keep);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ICard>>(System.Array.Empty<ICard>());
        public virtual Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<object>>(System.Array.Empty<object>());
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null, CancellationToken ct = default) => Task.FromResult(0);
        public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
            => Task.FromResult(mine);
        public Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
            => Task.FromResult(PaymentAnswer.Proposed);
        public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
            => Task.FromResult(CombatPlan.None);
        public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
            => Task.FromResult(BlockPlan.None);
        public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new ScryAction.ScryDecision(ToBottom: System.Array.Empty<ICard>(), TopOrder: peeked.ToList()));
        public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new SurveilAction.SurveilDecision(ToGraveyard: System.Array.Empty<ICard>(), TopOrder: peeked.ToList()));
    }
}
