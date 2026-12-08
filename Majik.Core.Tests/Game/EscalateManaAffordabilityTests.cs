using Majik.Core.Payments;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 702.121a / CR 601.2f-h — escalate's mana is part of the spell's total
/// cost, so a caster with untapped lands can choose the extra modes without
/// floating mana first. The affordability check is the one the cast path uses
/// for the base cost (floating pool, else auto-selected untapped sources),
/// applied to the base cost plus the escalate mana. The casts below pay the
/// base cost the way the TurnDriver dispatcher does: sources picked for the
/// base cost before the cast, paid at CR 601.2h.
/// </summary>
public class EscalateManaAffordabilityTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private readonly TestGame _game = new();
    private readonly SpellCastFlow _flow;
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private ZoneService _zones => _game.Services.Zones;
    private Majik.Core.Effects.ContinuousEffectsService _effects => _game.Services.Effects;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public EscalateManaAffordabilityTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    private GameContext Ctx() =>
        new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private List<Land> Lands(int n, string name = "Mountain")
    {
        var lands = new List<Land>();
        for (var i = 0; i < n; i++)
        {
            var land = (Land)_game.Place(_alice, name);
            lands.Add(land);
        }
        return lands;
    }

    private Creature Bear(Player owner)
    {
        return _game.Place(owner, new Creature("Bear", "{1}{G}", 2, 2));
    }

    /// <summary>Cast as the dispatcher does: the plan for the base cost
    /// chosen up front, paid by the flow at the CR 601.2h step.</summary>
    private Task<Spell> CastLive(ICard card, SpellDefinition def, ScriptedAgent agent)
    {
        var resolver = new ManaPaymentResolver(_effects, _bus);
        var context = resolver.Context(_alice);
        var baseCost = TotalCost.ForCast(card, _alice, new[] { _alice, _bob });
        var plan = Payment.Propose(baseCost, context);
        plan.Should().NotBeNull();
        return _flow.CastAsync(_alice, card, def, agent, Ctx(),
            payment: CastPayment.Of(baseCost, plan!, context));
    }

    private Sorcery Defiance()
    {
        return (Sorcery)_game.Place(_alice, "Collective Defiance", ZoneType.Hand);
    }

    private ScriptedAgent DefianceAgent(Creature bear)
    {
        var agent = new ScriptedAgent();
        agent.QueueModes(CollectiveDefianceFactory.ModeDamageFour, CollectiveDefianceFactory.ModeDamageThree);
        agent.QueueTargets(new object[] { bear });
        agent.QueueTargets(new object[] { _bob });
        return agent;
    }

    [Fact]
    public async Task CollectiveDefiance_WithUntappedLandsAndAnEmptyPool_CanEscalate()
    {
        var lands = Lands(4);
        var bear = Bear(_bob);

        var spell = await CastLive(Defiance(),
            CollectiveDefianceFactory.BuildDefinition(_alice, o => o), DefianceAgent(bear));

        lands.Should().OnlyContain(l => l.IsTapped, "{1}{R}{R} plus escalate {1}");
        _alice.ManaPool.Total.Should().Be(0);
        spell.Resolve();
        bear.Damage.Should().Be(4);
        _bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task CollectiveDefiance_WithOnlyTheBaseCost_IsRefusedBeforeAnythingIsPaid()
    {
        var lands = Lands(3);
        var bear = Bear(_bob);
        var cd = Defiance();

        var act = () => CastLive(cd, CollectiveDefianceFactory.BuildDefinition(_alice, o => o), DefianceAgent(bear));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Escalate*");
        lands.Should().OnlyContain(l => !l.IsTapped, "the shortfall is found before any payment (CR 601.2g)");
    }

    [Fact]
    public async Task TemplateBoundEscalate_WithUntappedLands_CanEscalate()
    {
        // Borrowed Malevolence {B}, escalate {2}: +1/+1 on one creature,
        // -1/-1 on another. Bound by ModalChooseOneTemplate.
        var lands = Lands(3, "Swamp");
        var mine = Bear(_alice);
        var theirs = Bear(_bob);
        var card = _game.Game.CreateCard(_alice, "Borrowed Malevolence");
        card.ManaCost.ToString().Should().Be("{B}");
        _game.Place(_alice, card, ZoneType.Hand);
        var def = SpellDefinitionResolverFactory.Create(Repo, effects: _effects, eventBus: _bus, zones: _zones)!(card, _alice, _stack)!;
        def.Escalate.Should().NotBeNull("the template binds escalate");
        var agent = new ScriptedAgent();
        agent.QueueModes(0, 1);
        agent.QueueTargets(new object[] { mine });
        agent.QueueTargets(new object[] { theirs });

        await CastLive(card, def, agent);

        lands.Should().OnlyContain(l => l.IsTapped, "{B} plus escalate {2}");
    }
}