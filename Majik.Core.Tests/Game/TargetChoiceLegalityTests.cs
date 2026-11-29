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
            .Should().BeEquivalentTo(new object[] { stone, trigger }, o => o.WithStrictOrdering().IgnoringCyclicReferences())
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
}
