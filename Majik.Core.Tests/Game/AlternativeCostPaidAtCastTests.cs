using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 601.2h — an alternative cost's non-mana part (a pitched card, a
/// sacrificed permanent, life) is paid as the spell is cast, not when it
/// resolves; one that can no longer be paid makes the cast illegal and it is
/// reversed with nothing paid (CR 732.1). Issue 3605.
/// </summary>
public class AlternativeCostPaidAtCastTests
{
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly SpellCastFlow _flow;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public AlternativeCostPaidAtCastTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        _flow = new SpellCastFlow(_stack, new Majik.Core.Services.ZoneService(_bus), _bus);
    }

    private T InHand<T>(Player p, T card) where T : Card
    {
        card.SetOwner(p);
        card.ChangeController(p);
        card.SetZone(ZoneType.Hand);
        p.Zones.Hand.AddCard(card);
        return card;
    }

    private Majik.Core.Spells.Spell BobsBolt()
    {
        var bolt = new Instant("Lightning Bolt", "{R}") { Owner = _bob, Controller = _bob };
        var spell = new Majik.Core.Spells.Spell(bolt, _bob);
        _stack.Push(spell);
        return spell;
    }

    private GameContext OnBobsTurn() =>
        new(_alice, new[] { _alice, _bob }, _bob, 1, StepStateType.PreCombatMain, _stack);

    [Fact]
    public async Task ThePitchedCardIsExiled_WhenTheSpellIsCast_BeforeItResolves()
    {
        var fon = InHand(_alice, ForceOfNegationFactory.Create(_alice));
        var opt = InHand(_alice, new Instant("Opt", "{U}"));
        var target = BobsBolt();
        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)target });
        agent.QueueMana(ManaPayment.Empty);

        await _flow.CastAsync(_alice, fon, ForceOfNegationFactory.BuildDefinition(o => o, _stack), agent, OnBobsTurn(),
            alternativeCost: new PitchAlternativeCost(ManaColor.Blue, opt));

        fon.Zone.Should().Be(ZoneType.Stack, "the spell is cast and has not resolved");
        opt.Zone.Should().Be(ZoneType.Exile, "CR 601.2h — the pitch is paid as the spell is cast");
        _alice.Zones.Hand.GetCards().Should().NotContain(opt);
    }

    [Fact]
    public async Task AnAlternativeCostThatCanNoLongerBePaid_ReversesTheCast_WithNothingPaid()
    {
        var fon = InHand(_alice, ForceOfNegationFactory.Create(_alice));
        var opt = InHand(_alice, new Instant("Opt", "{U}"));
        var target = BobsBolt();
        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)target });
        agent.QueueMana(ManaPayment.Empty);
        var cost = new UnpayableAtCast(new PitchAlternativeCost(ManaColor.Blue, opt));

        var cast = () => _flow.CastAsync(_alice, fon, ForceOfNegationFactory.BuildDefinition(o => o, _stack), agent,
            OnBobsTurn(), alternativeCost: cost);

        (await cast.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("can no longer be paid");
        fon.Zone.Should().Be(ZoneType.Hand, "CR 732.1 — the illegal cast is reversed");
        opt.Zone.Should().Be(ZoneType.Hand, "nothing was paid");
        cost.Paid.Should().BeFalse();
        _stack.GetAll().Should().ContainSingle().Which.Should().BeSameAs(target);
    }

    [Fact]
    public async Task ForceOfWillsPitch_IsLegal_OnItsCastersOwnTurn_AndPaysTheLifeAtCast()
    {
        var fow = InHand(_alice, ForceOfWillFactory.Create(_alice));
        var opt = InHand(_alice, new Instant("Opt", "{U}"));
        var bolt = new Instant("Lightning Bolt", "{R}") { Owner = _alice, Controller = _alice };
        var target = new Majik.Core.Spells.Spell(bolt, _alice);
        _stack.Push(target);
        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)target });
        agent.QueueMana(ManaPayment.Empty);
        var ownTurn = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(_alice, fow, ForceOfWillFactory.BuildDefinition(o => o, _stack), agent, ownTurn,
            alternativeCost: new PitchAlternativeCost(ManaColor.Blue, opt, lifeCost: 1, onlyIfNotYourTurn: false));

        fow.Zone.Should().Be(ZoneType.Stack);
        opt.Zone.Should().Be(ZoneType.Exile);
        _alice.LifeTotal.Should().Be(19);
    }

    /// <summary>Wraps a real cost but reports its non-mana part as unpayable,
    /// as when the chosen card has left the hand mid-cast.</summary>
    private sealed class UnpayableAtCast(IAlternativeCost inner) : IAlternativeCost
    {
        public bool Paid { get; private set; }
        public string Description => inner.Description;
        public ManaCost AlternativeManaCost => inner.AlternativeManaCost;
        public bool CanCastFor(ICard card, Player caster) => inner.CanCastFor(card, caster);
        public void OnResolved(ICard card, Player caster) => inner.OnResolved(card, caster);
        public bool CanPayAtCast(ICard card, Player caster) => false;
        public void PayAtCast(ICard card, Player caster) => Paid = true;
    }

    // ── Each alternative-cost shape in a built-in deck pays at cast ──

    private Instant ASpellInHand() => InHand(_alice, new Instant("Test Spell", "{5}"));

    private async Task CastWith(Instant spell, IAlternativeCost cost)
    {
        var agent = new ScriptedAgent();
        agent.QueueMana(ManaPayment.Empty);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);
        await _flow.CastAsync(_alice, spell, SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>()),
            agent, ctx, alternativeCost: cost);
        spell.Zone.Should().Be(ZoneType.Stack, "the spell is cast and has not resolved");
    }

    [Fact]
    public async Task Evoke_WithAPitchedCard_ExilesItAtCast()
    {
        // Solitude, Subtlety, Endurance: evoke by exiling a card of the colour.
        var spell = ASpellInHand();
        var pitched = InHand(_alice, new Instant("Swords to Plowshares", "{W}"));

        await CastWith(spell, new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitched));

        pitched.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task Delve_ExilesTheChosenGraveyardCardsAtCast()
    {
        // Tasigur, the Golden Fang.
        var spell = ASpellInHand();
        var chosen = new[] { new Instant("A", "{1}"), new Instant("B", "{1}") };
        foreach (var c in chosen)
        {
            c.SetOwner(_alice); c.ChangeController(_alice); c.SetZone(ZoneType.Graveyard);
            _alice.Zones.Graveyard.AddCard(c);
        }

        await CastWith(spell, new DelveAlternativeCost(ManaCost.Parse("{2}"), chosen));

        chosen.Should().OnlyContain(c => c.Zone == ZoneType.Exile);
    }

    [Fact]
    public async Task PhyrexianMana_PaysTheLifeAtCast()
    {
        // Dismember, Mutagenic Growth.
        var spell = ASpellInHand();

        await CastWith(spell, PhyrexianManaAlternativeCost.ForPrintedCost(ManaCost.Parse("{B/P}{B/P}")));

        _alice.LifeTotal.Should().Be(16, "CR 601.2h — 2 life for each Phyrexian pip, paid as the spell is cast");
    }

    [Fact]
    public async Task ExileACardWithManaValueX_ExilesItAtCast()
    {
        // Disrupting Shoal, Nourishing Shoal.
        var spell = ASpellInHand();
        var pitched = InHand(_alice, new Instant("Green Card", "{2}{G}"));

        await CastWith(spell, new ExileGreenMVXAlternativeCost(ManaColor.Green, 3, pitched));

        pitched.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task ExileTwoColouredCards_ExilesBothAtCast()
    {
        // Allosaurus Rider, Soul Spike.
        var spell = ASpellInHand();
        var first = InHand(_alice, new Instant("Green One", "{G}"));
        var second = InHand(_alice, new Instant("Green Two", "{G}"));

        await CastWith(spell, new ExileTwoColoredCardsAlternativeCost(ManaColor.Green, first, second));

        first.Zone.Should().Be(ZoneType.Exile);
        second.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task SacrificeANontokenBlueCreature_SacrificesItAtCast()
    {
        // Flare of Denial.
        var spell = ASpellInHand();
        var creature = new Creature("Blue Creature", "{1}{U}", power: 1, toughness: 1);
        creature.SetOwner(_alice); creature.ChangeController(_alice); creature.SetZone(ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(creature);

        await CastWith(spell, new SacrificeNontokenBlueCreatureAlternativeCost(creature));

        creature.Zone.Should().Be(ZoneType.Graveyard);
    }
}
