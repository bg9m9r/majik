using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Spells;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// #3667 — every chosen target is checked against its request for every seat
/// kind (CR 601.2c / 602.2b / 115.1): an illegal one makes the cast or
/// activation illegal, and it is reversed (CR 732.1). In the gate game Burn vs
/// Dimir Midrange (seed 1) the bot aimed Counterspell at a triggered ability
/// on top of the stack; the engine accepted it, Counterspell did nothing and
/// the spell it was meant for resolved.
/// </summary>
public class TargetChoiceLegalityTests
{
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly SpellCastFlow _flow;
    private readonly StackResolver _resolver;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public TargetChoiceLegalityTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        var zones = new ZoneService(_bus);
        _flow = new SpellCastFlow(_stack, zones, _bus);
        _resolver = new StackResolver(_bus, zones);
    }

    private GameContext Ctx(Player self) =>
        new(self, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private Spell BobsSpell(string name, string cost)
    {
        var card = new Instant(name, cost) { Owner = _bob, Controller = _bob };
        var spell = new Spell(card, _bob);
        _stack.Push(spell);
        return spell;
    }

    private TriggeredAbility BobsTrigger(Action onResolve)
    {
        var source = new Creature("Monastery Swiftspear", "{R}", 1, 2)
        { Owner = _bob, Controller = _bob, Zone = ZoneType.Battlefield };
        var trigger = new TriggeredAbility(source, _bob, Triggers.OnEnterBattlefieldSelf(source),
            effects: new IEffect[] { new Effect("prowess", onResolve) });
        _stack.Push(trigger);
        return trigger;
    }

    private Instant InAlicesHand(Instant card)
    {
        card.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(card);
        return card;
    }

    [Fact]
    public async Task Counterspell_AimedAtATriggeredAbility_IsIllegal_AndTheCastIsReversed()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var trigger = BobsTrigger(() => { });
        var counterspell = InAlicesHand(CounterspellFactory.Create(_alice));
        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { trigger });
        agent.QueueMana(ManaPayment.Empty);

        var cast = () => _flow.CastAsync(_alice, counterspell,
            CounterspellFactory.BuildSpellDefinition(o => o, _stack), agent, Ctx(_alice));

        await cast.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*triggered ability of Monastery Swiftspear is not a legal target for 'target spell'*CR 601.2c*");
        counterspell.Zone.Should().Be(ZoneType.Hand, "the illegal cast is reversed (CR 732.1)");
        _stack.GetAll().Should().HaveCount(2, "nothing was put on or taken off the stack").And.ContainInOrder(bolt, trigger);
    }

    [Fact]
    public async Task HeuristicBot_WithATriggerOnTopOfAnOpponentsSpell_AimsCounterspellAtTheSpell()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        BobsTrigger(() => { });
        var counterspell = InAlicesHand(CounterspellFactory.Create(_alice));

        var chosen = await TargetCollection.CollectAsync(
            CounterspellFactory.BuildSpellDefinition(o => o, _stack).TargetRequests,
            counterspell, Ctx(_alice), new HeuristicBotAgent(), throwOnInsufficient: true);

        chosen.Should().ContainSingle().Which.Should().Equal(new object[] { bolt });
    }

    [Fact]
    public void HeuristicBot_WithOnlyItsOwnSpellOnTheStack_FindsNoTargetForCounterspell()
    {
        var own = new Spell(new Instant("Opt", "{U}") { Owner = _alice, Controller = _alice }, _alice);
        _stack.Push(own);
        var definition = CounterspellFactory.BuildSpellDefinition(o => o, _stack);

        TargetFeasibility.HasLegalTargets(definition, Ctx(_alice)).Should().BeTrue("its own spell is a legal target");
        TargetPoolDefaults.HasOpposingStackTarget(definition, Ctx(_alice))
            .Should().BeFalse("a bot does not propose countering its own spell");
    }

    // #4299 — CR 701.5b: an uncounterable spell is a legal target, but a bot never chooses to counter it.
    [Fact]
    public void Bot_DoesNotProposeACounterspell_WhenTheOnlyOpposingSpellCantBeCountered()
    {
        var spell = BobsSpell("Isamaru, Hound of Konda", "{W}");
        ((Spell)spell).CannotBeCountered = true;
        var definition = CounterspellFactory.BuildSpellDefinition(o => o, _stack);

        TargetFeasibility.HasLegalTargets(definition, Ctx(_alice)).Should().BeTrue("it is a legal target");
        TargetPoolDefaults.HasOpposingStackTarget(definition, Ctx(_alice))
            .Should().BeFalse("countering a spell that can't be countered changes nothing");
    }

    [Fact]
    public async Task Bot_AimsACounterspellAtTheCounterableSpell_NotAtTheUncounterableOneOnTop()
    {
        var counterable = BobsSpell("Shock", "{R}");
        var uncounterable = BobsSpell("Isamaru, Hound of Konda", "{W}");
        ((Spell)uncounterable).CannotBeCountered = true;
        var counterspell = InAlicesHand(CounterspellFactory.Create(_alice));

        var chosen = await TargetCollection.CollectAsync(
            CounterspellFactory.BuildSpellDefinition(o => o, _stack).TargetRequests,
            counterspell, Ctx(_alice), new HeuristicBotAgent(), throwOnInsufficient: true);

        chosen.Should().ContainSingle().Which.Should().Equal(new object[] { counterable });
    }

    [Fact]
    public async Task ConsignToMemory_TargetingATriggeredAbility_IsLegal_AnnouncesIt_AndCountersIt()
    {
        var ran = false;
        var trigger = BobsTrigger(() => ran = true);
        var consign = InAlicesHand(ConsignToMemoryFactory.Create(_alice));
        var announced = new List<TargetsChosenEvent>();
        _bus.Subscribe<TargetsChosenEvent>(announced.Add);
        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { trigger });
        agent.QueueMana(ManaPayment.Empty);

        await _flow.CastAsync(_alice, consign,
            ConsignToMemoryFactory.BuildSpellDefinition(o => o, _stack), agent, Ctx(_alice));

        announced.Should().ContainSingle("CR 115.1 — an ability is a target, and its choice is announced")
            .Which.Targets.OfType<Target>().Should().ContainSingle(tg => tg.TargetType == TargetType.Ability && tg.TargetObject == (object)trigger);
        _resolver.ResolveTop(_stack);
        _stack.GetAll().Should().NotContain(trigger, "the triggered ability is countered (CR 701.6b)");
        ran.Should().BeFalse();
    }

    [Fact]
    public void ConsignToMemory_PoolOffersTriggeredAbilitiesAndColorlessSpells_Only()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var stone = new Spell(new Artifact("Mind Stone", "{2}") { Owner = _bob, Controller = _bob }, _bob);
        _stack.Push(stone);
        var trigger = BobsTrigger(() => { });

        TargetCandidateService.GatherCandidates("target triggered ability or colorless spell", Ctx(_alice), _alice)
            .Should().Equal(new object[] { stone, new Majik.Core.Stack.StackEntry(trigger, trigger.Id) }, "an ability is offered as its stack entry (CR 113.7, #4200)")
            .And.NotContain(bolt);
    }

    [Fact]
    public void SpellSnare_PoolHoldsOnlySpellsWithManaValueTwo()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var helix = BobsSpell("Lightning Helix", "{R}{W}");
        var cancel = BobsSpell("Cancel", "{1}{U}{U}");

        TargetCandidateService.GatherCandidates("target spell with mana value 2", Ctx(_alice), _alice)
            .Should().ContainSingle().Which.Should().BeSameAs(helix);
        TargetCandidateService.IsLegalChoice(bolt, "target spell with mana value 2", _alice).Should().BeFalse();
        TargetCandidateService.IsLegalChoice(cancel, "target spell with mana value 2", _alice).Should().BeFalse();
    }

    [Fact]
    public void AControllerRider_AppliesOnlyWhenItQualifiesTheSpellOrAbility()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var own = new Spell(new Instant("Opt", "{U}") { Owner = _alice, Controller = _alice }, _alice);
        _stack.Push(own);
        var bobsTrigger = BobsTrigger(() => { });

        // Spellstutter Sprite: "you control" qualifies the Faeries, not the spell.
        TargetCandidateService.IsLegalChoice(bolt,
            "target spell with mana value less than or equal to the number of Faeries you control", _alice)
            .Should().BeTrue();
        // Nimble Obstructionist: the rider is the ability's own.
        TargetCandidateService.IsLegalChoice(bobsTrigger, "target activated or triggered ability you don't control", _alice)
            .Should().BeTrue();
        TargetCandidateService.IsLegalChoice(bobsTrigger, "target activated or triggered ability you don't control", _bob)
            .Should().BeFalse();
        TargetCandidateService.IsLegalChoice(own, "target spell an opponent controls", _alice).Should().BeFalse();
    }

    [Fact]
    public async Task AnActivation_AimedAtAnObjectOfTheWrongKind_IsIllegal_UnderRule602_2b()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var request = new TargetRequest("any target", 1, 1, Array.Empty<object>());
        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { bolt });

        var activate = () => TargetCollection.CollectAsync(new[] { request }, card: null, Ctx(_alice), agent,
            throwOnInsufficient: true, verb: "activate");

        await activate.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Cannot activate *the spell Lightning Bolt is not a legal target for 'any target' (CR 602.2b).");
    }

    [Fact]
    public async Task ATrigger_AimedAtAnObjectOfTheWrongKind_DropsThatChoice()
    {
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var request = new TargetRequest("target creature", 0, 1, Array.Empty<object>());
        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { bolt });

        var chosen = await TargetCollection.CollectAsync(new[] { request }, card: null, Ctx(_alice), agent);

        chosen.Should().ContainSingle().Which.Should().BeEmpty("a spell is not a creature (CR 603.3d leaves the trigger without that target)");
    }

    private T OnBobsBattlefield<T>(T permanent) where T : Permanent
    {
        permanent.SetOwner(_bob);
        permanent.SetController(_bob);
        permanent.SetZone(ZoneType.Battlefield);
        _bob.Zones.Battlefield.AddCard(permanent);
        return permanent;
    }

    private Task<List<IReadOnlyList<object>>> CastWith(TargetRequest request, object pick, string verb = "cast",
        ICard? card = null, object? labelSource = null)
    {
        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { pick });
        if (verb == "cast" && card == null) card = InAlicesHand(new Instant("Test Spell", "{R}") { Owner = _alice });
        return TargetCollection.CollectAsync(new[] { request }, card, Ctx(_alice), agent,
            throwOnInsufficient: true, labelSource: labelSource, verb: verb, chooser: _alice);
    }

    // #3667 review: a scripted or bot seat's pick must be one of the request's
    // live pool, as a remote seat's must, not only of the right kind.

    [Fact]
    public async Task TargetLand_GivenACreature_WhenTheRequestsOwnPoolIsTheForest_IsIllegal()
    {
        var forest = OnBobsBattlefield(new Land("Forest"));
        var bears = OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var request = new TargetRequest("target land", 1, 1, new object[] { forest });

        var cast = () => CastWith(request, bears);

        await cast.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Grizzly Bears is not a legal target for 'target land' (CR 601.2c).");
    }

    [Fact]
    public async Task TargetCreature_GivenALand_IsIllegal()
    {
        OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var forest = OnBobsBattlefield(new Land("Forest"));

        var cast = () => CastWith(new TargetRequest("target creature", 1, 1, Array.Empty<object>()), forest);

        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Forest is not a legal target*");
    }

    [Fact]
    public async Task TargetNonblackCreature_GivenALand_IsIllegal()
    {
        OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var forest = OnBobsBattlefield(new Land("Forest"));

        var cast = () => CastWith(new TargetRequest("target nonblack creature", 1, 1, Array.Empty<object>()), forest);

        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Forest is not a legal target*");
    }

    [Fact]
    public async Task AnyTarget_GivenALand_IsIllegal()
    {
        var forest = OnBobsBattlefield(new Land("Forest"));

        var cast = () => CastWith(new TargetRequest("any target", 1, 1, Array.Empty<object>()), forest);

        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Forest is not a legal target*");
    }

    [Fact]
    public async Task AnotherTargetCreature_GivenTheSourceItself_OnAnActivation_IsIllegal()
    {
        var source = OnBobsBattlefield(new Creature("Viashino Pyromancer", "{1}{R}", 2, 1));
        OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        var activate = () => CastWith(new TargetRequest("another target creature", 1, 1, Array.Empty<object>()),
            source, verb: "activate", card: null, labelSource: source);

        await activate.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Cannot activate *Viashino Pyromancer is not a legal target for 'another target creature' (CR 602.2b).");
    }

    // The synthesized pools behind the pool-membership check (#3667 review).

    [Fact]
    public void AGraveyardCardPool_KeepsTheNamedTypesAndGraveyard()
    {
        Card InGraveyard(Player p, Card c) { c.SetOwner(p); c.SetZone(ZoneType.Graveyard); p.Zones.Graveyard.AddCard(c); return c; }
        var ritual = InGraveyard(_alice, new Instant("Desperate Ritual", "{1}{R}"));
        InGraveyard(_alice, new Land("Wooded Foothills"));
        InGraveyard(_bob, new Instant("Lightning Bolt", "{R}"));

        TargetCandidateService.GatherCandidates("target instant or sorcery card in your graveyard", Ctx(_alice), _alice)
            .Should().Equal(new object[] { ritual }, "a land is not an instant or sorcery card, and Bob's graveyard is not Alice's");
        TargetCandidateService.GatherCandidates("target card in a graveyard", Ctx(_alice), _alice).Should().HaveCount(3);
    }

    [Fact]
    public void SpellTypeLists_AndSpellOrPermanent_Pools()
    {
        var stone = new Spell(new Artifact("Mind Stone", "{2}") { Owner = _bob, Controller = _bob }, _bob);
        _stack.Push(stone);
        var bolt = BobsSpell("Lightning Bolt", "{R}");
        var goyf = OnBobsBattlefield(new Creature("Tarmogoyf", "{1}{G}", 2, 3));
        var forest = OnBobsBattlefield(new Land("Forest"));

        TargetCandidateService.GatherCandidates("target artifact or creature spell", Ctx(_alice), _alice)
            .Should().Equal(new object[] { stone });
        TargetCandidateService.GatherCandidates("target spell or creature", Ctx(_alice), _alice)
            .Should().BeEquivalentTo(new object[] { stone, bolt, goyf }, o => o.IgnoringCyclicReferences())
            .And.NotContain(forest);
    }

    [Fact]
    public void APermanentAnOpponentControls_IsAPermanentPool_NotAPlayer()
    {
        var bears = OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        TargetCandidateService.GatherCandidates("target permanent an opponent controls", Ctx(_alice), _alice)
            .Should().Equal(new object[] { bears });
        TargetCandidateService.GatherCandidates("target opponent", Ctx(_alice), _alice)
            .Should().Equal(new object[] { _bob });
    }

    [Fact]
    public async Task HeuristicBot_DoesNotChooseACounterMode_WithNoOpposingSpellOnTheStack()
    {
        BobsTrigger(() => { });
        var bot = new HeuristicBotAgent();

        var mode = await bot.ChooseModeAsync(Ctx(_alice), new[] { "Counter target spell", "Destroy target creature" },
            new[] { BotIntent.Counter, BotIntent.Removal });

        mode.Should().Be(1, "a triggered ability is not a spell (Drown in the Loch, gate)");
    }

    [Fact]
    public async Task ATrigger_WhoseSeatPicksAnIllegalTargetAmongLegalOnes_IsAskedAgain_AndUsesTheLegalAnswer()
    {
        var bears = OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var forest = OnBobsBattlefield(new Land("Forest"));
        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { forest });
        agent.QueueTargets(new object[] { bears });
        var faults = new List<string>();
        void Record(Exception e, string c) { if (c.Contains("Test Trigger")) faults.Add(c); }
        EngineDiagnostics.Reported += Record;
        try
        {
            var chosen = await TargetCollection.CollectAsync(
                new[] { new TargetRequest("target creature", 1, 1, Array.Empty<object>()) },
                card: null, Ctx(_alice), agent, labelSource: new Creature("Test Trigger", "{1}", 1, 1), chooser: _alice);

            chosen.Should().ContainSingle().Which.Should().Equal(new object[] { bears },
                "CR 603.3d — a trigger with a legal target gets one: the seat is asked again");
            faults.Should().BeEmpty();
        }
        finally { EngineDiagnostics.Reported -= Record; }
    }

    [Fact]
    public async Task ATrigger_WhoseSeatPicksAnIllegalTargetTwice_IsReported_AndGetsALegalTarget()
    {
        var bears = OnBobsBattlefield(new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var forest = OnBobsBattlefield(new Land("Forest"));
        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { forest });
        agent.QueueTargets(new object[] { forest });
        var faults = new List<string>();
        void Record(Exception e, string c) { if (c.Contains("Second Trigger")) faults.Add(c); }
        EngineDiagnostics.Reported += Record;
        try
        {
            var chosen = await TargetCollection.CollectAsync(
                new[] { new TargetRequest("target creature", 1, 1, Array.Empty<object>()) },
                card: null, Ctx(_alice), agent, labelSource: new Creature("Second Trigger", "{1}", 1, 1), chooser: _alice);

            chosen.Should().ContainSingle().Which.Should().Equal(new object[] { bears });
            faults.Should().ContainSingle("a seat answering illegally twice is an engine-visible defect");
        }
        finally { EngineDiagnostics.Reported -= Record; }
    }
}
