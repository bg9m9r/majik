using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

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
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly ZoneService _zones;
    private readonly TriggerManager _triggers;
    private readonly StackResolver _resolver;
    private readonly StateBasedActions _sba;
    private readonly PriorityManager _priority;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public LoyaltyAbilityDispatchTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        _zones = new ZoneService(_bus);
        _triggers = new TriggerManager(_stack, _bus);
        _resolver = new StackResolver(_bus, _zones);
        _sba = new StateBasedActions(_bus, _zones, _triggers);
        _priority = new PriorityManager(new List<Player> { _alice, _bob }, _stack, _bus, _triggers);
    }

    private TurnDriver NewDriver(IPlayerAgent aliceAgent, IPlayerAgent bobAgent)
        => new(
            players: new[] { _alice, _bob },
            agents: new Dictionary<Player, IPlayerAgent>
            {
                [_alice] = aliceAgent,
                [_bob] = bobAgent,
            },
            stack: _stack,
            zoneService: _zones,
            triggerManager: _triggers,
            stackResolver: _resolver,
            stateBasedActions: _sba,
            priorityManager: _priority,
            combatFlow: new CombatFlow(_bus, _sba),
            eventBus: _bus);

    private static void SeedLibrary(Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            var c = NamedCardFactory.Create("Mountain", p);
            p.Zones.Library.AddCard(c);
            c.SetZone(ZoneType.Library);
        }
    }

    [Fact]
    public async Task PlusOne_ActivatedThroughTurn_RaisesLoyalty_AndResolvesEffect()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var tokenCreated = false;
        var pw = new Planeswalker("Test Walker", "{2}{U}", 3);
        pw.ChangeOwner(_alice);
        pw.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(pw);
        pw.SetZone(ZoneType.Battlefield);
        pw.AddAbility(new LoyaltyAbility(pw, +1, () => tokenCreated = true));

        var alice = new LoyaltyActivatingAgent(pw, loyaltyChange: +1);
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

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
        pw.ChangeOwner(_alice);
        pw.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(pw);
        pw.SetZone(ZoneType.Battlefield);
        pw.AddAbility(new LoyaltyAbility(pw, -2, () => { }));

        var alice = new LoyaltyActivatingAgent(pw, loyaltyChange: -2);
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

        pw.Loyalty.Should().Be(2, "−2 lowers loyalty 4 -> 2");
    }

    [Fact]
    public async Task LilianaMinus2_PromptsForTargetPlayer_ChosenPlayerSacrifices()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var liliana = LilianaOfTheVeilFactory.Create(_alice);
        liliana.ChangeOwner(_alice);
        liliana.ChangeController(_alice);
        liliana.AddLoyalty(0); // ensure at base loyalty 3 (>= 2 for the −2).
        _alice.Zones.Battlefield.AddCard(liliana);
        liliana.SetZone(ZoneType.Battlefield);

        // Bob has a creature to sacrifice.
        var victim = new Creature("Tarmogoyf", "{1}{G}", 4, 5);
        victim.ChangeOwner(_bob);
        victim.ChangeController(_bob);
        _bob.Zones.Battlefield.AddCard(victim);
        victim.SetZone(ZoneType.Battlefield);

        // Agent activates the −2 and chooses Bob as the target player.
        var alice = new LoyaltyActivatingAgent(liliana, loyaltyChange: -2)
        { TargetChoice = _bob };
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

        liliana.Loyalty.Should().Be(1, "−2 lowers loyalty 3 -> 1");
        _bob.Zones.Graveyard.GetCards().Should().Contain(victim,
            "the chosen target player sacrificed a creature");
    }

    [Fact]
    public async Task KothPlus1_PromptsForTargetMountain_ChosenMountainUntaps()
    {
        SeedLibrary(_alice, 5);
        SeedLibrary(_bob, 5);

        var koth = KothOfTheHammerFactory.Create(_alice);
        koth.ChangeOwner(_alice);
        koth.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(koth);
        koth.SetZone(ZoneType.Battlefield);

        // Two Mountains; the agent will choose the second one. They are
        // re-tapped by the agent just before it activates the +1 (the turn's
        // untap step would otherwise have untapped both) so the resolution-time
        // untap of the CHOSEN Mountain is observable.
        var mtn1 = (Land)NamedCardFactory.Create("Mountain", _alice);
        mtn1.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(mtn1);
        mtn1.SetZone(ZoneType.Battlefield);

        var mtn2 = (Land)NamedCardFactory.Create("Mountain", _alice);
        mtn2.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(mtn2);
        mtn2.SetZone(ZoneType.Battlefield);

        var alice = new LoyaltyActivatingAgent(koth, loyaltyChange: +1)
        {
            TargetChoice = mtn2,
            BeforeActivation = () => { mtn1.Tap(); mtn2.Tap(); },
        };
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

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
        var sac = new Creature("Sakura-Tribe Elder", "{1}{G}", 1, 1);
        sac.ChangeOwner(_alice);
        sac.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(sac);
        sac.SetZone(ZoneType.Battlefield);

        var grist = GristFactory.Create(
            _alice,
            zones: _zones,
            sacrificeResolver: () => new[] { sac },
            destroyTargetResolver: null);
        grist.ChangeOwner(_alice);
        grist.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(grist);
        grist.SetZone(ZoneType.Battlefield);

        // Bob controls two creatures; the agent will choose the second to destroy.
        var decoy = new Creature("Llanowar Elves", "{G}", 1, 1);
        decoy.ChangeOwner(_bob);
        decoy.ChangeController(_bob);
        _bob.Zones.Battlefield.AddCard(decoy);
        decoy.SetZone(ZoneType.Battlefield);

        var victim = new Creature("Tarmogoyf", "{1}{G}", 4, 5);
        victim.ChangeOwner(_bob);
        victim.ChangeController(_bob);
        _bob.Zones.Battlefield.AddCard(victim);
        victim.SetZone(ZoneType.Battlefield);

        var alice = new LoyaltyActivatingAgent(grist, loyaltyChange: -2)
        { TargetChoice = victim };
        var driver = NewDriver(alice, new PassAgent());
        // CR 603.12 — the destroy is a reflexive trigger, queued on the game's
        // trigger manager (GameDriver registers it; a bare TurnDriver does not).
        using var registry = TriggerManagerRegistry.PushScope();
        TriggerManagerRegistry.Set(_triggers);

        await driver.RunTurnAsync(_alice, turnNumber: 2);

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
        var libTop = NamedCardFactory.Create("Mountain", _bob);
        var libSecond = NamedCardFactory.Create("Mountain", _bob);
        _bob.Zones.Library.AddCard(libTop); libTop.SetZone(ZoneType.Library);
        _bob.Zones.Library.AddCard(libSecond); libSecond.SetZone(ZoneType.Library);

        var teferi = TeferiHeroOfDominariaFactory.Create(_alice, _triggers);
        teferi.ChangeOwner(_alice);
        teferi.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(teferi);
        teferi.SetZone(ZoneType.Battlefield);

        // Bob controls two nonland permanents; the agent chooses the SECOND.
        var decoy = new Creature("Llanowar Elves", "{G}", 1, 1);
        decoy.ChangeOwner(_bob);
        decoy.ChangeController(_bob);
        _bob.Zones.Battlefield.AddCard(decoy);
        decoy.SetZone(ZoneType.Battlefield);

        var victim = new Creature("Tarmogoyf", "{1}{G}", 4, 5);
        victim.ChangeOwner(_bob);
        victim.ChangeController(_bob);
        _bob.Zones.Battlefield.AddCard(victim);
        victim.SetZone(ZoneType.Battlefield);

        var alice = new LoyaltyActivatingAgent(teferi, loyaltyChange: -3)
        { TargetChoice = victim };
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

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

        var teferi = TeferiHeroOfDominariaFactory.Create(_alice, _triggers);
        teferi.ChangeOwner(_alice);
        teferi.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(teferi);
        teferi.SetZone(ZoneType.Battlefield);

        // Three lands; the agent chooses two of them. They are re-tapped just
        // before activation (the untap step would otherwise have untapped them)
        // so the next-end-step untap of the CHOSEN lands is observable.
        var land1 = (Land)NamedCardFactory.Create("Island", _alice);
        land1.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(land1);
        land1.SetZone(ZoneType.Battlefield);

        var land2 = (Land)NamedCardFactory.Create("Plains", _alice);
        land2.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(land2);
        land2.SetZone(ZoneType.Battlefield);

        var land3 = (Land)NamedCardFactory.Create("Swamp", _alice);
        land3.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(land3);
        land3.SetZone(ZoneType.Battlefield);

        var alice = new LoyaltyActivatingAgent(teferi, loyaltyChange: +1)
        {
            TargetChoices = new object[] { land1, land2 },
            BeforeActivation = () => { land1.Tap(); land2.Tap(); land3.Tap(); },
        };
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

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

        var teferi = TeferiHeroOfDominariaFactory.Create(_alice, _triggers);
        teferi.ChangeOwner(_alice);
        teferi.ChangeController(_alice);
        _alice.Zones.Battlefield.AddCard(teferi);
        teferi.SetZone(ZoneType.Battlefield);

        // A land that exists only AFTER the +1 — it is added to the battlefield
        // (tapped) by a side-effect that runs once the +1 ability has resolved.
        var lateLand = (Land)NamedCardFactory.Create("Island", _alice);
        lateLand.ChangeController(_alice);

        var alice = new EndStepChoosesLateLandAgent(teferi, lateLand, _alice);
        var driver = NewDriver(alice, new PassAgent());

        await driver.RunTurnAsync(_alice, turnNumber: 2);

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
                _lateLand.SetZone(ZoneType.Battlefield);
                _lateLand.Tap();
            }

            return Task.FromResult(PriorityAction.Pass);
        }

        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default)
        {
            // The end-step delayed trigger's land prompt: choose the late land if
            // it is among the offered candidates (it only exists post-+1).
            if (request.CandidateGatherer != null)
            {
                var candidates = request.CandidateGatherer(ctx);
                if (candidates.Contains(_lateLand))
                    return Task.FromResult<IReadOnlyList<object>>(new object[] { _lateLand });
            }
            return Task.FromResult<IReadOnlyList<object>>(System.Array.Empty<object>());
        }
    }

    /// <summary>Agent that passes every priority window and declines all choices.</summary>
    private class PassAgent : IPlayerAgent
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
        public Task<ManaPayment> ChooseManaSourcesAsync(GameContext ctx, Majik.Core.ValueObjects.ManaCost cost, CancellationToken ct = default)
            => Task.FromResult(ManaPayment.Empty);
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
