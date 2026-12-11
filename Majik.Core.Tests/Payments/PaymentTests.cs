using Majik.TestSupport.Blocking;
using Majik.Core.Decisions;
using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Payments;

/// <summary>
/// #4599 — CR 601.2f-h: a cost is paid through one plan. <see cref="Payment.Validate"/>
/// judges a plan and changes nothing; <see cref="Payment.Execute"/> pays a
/// plan only after it has judged it, so a plan that does not pay leaves every
/// part of the cost unpaid; the plan names the ability of each source and the
/// unit that pays each symbol.
/// </summary>
public sealed class PaymentTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private PaymentContext Context => PaymentContext.For(Alice);

    private static TotalCost Mana(string cost) => TotalCost.OfMana(ManaCost.Parse(cost), ManaSpendContext.None);

    private Permanent Land(string name) => (Permanent)_game.Place(Alice, name);

    private static PaymentPlan Activating(params ManaAbilityUse[] uses) => new([.. uses], [], []);

    [Fact]
    public void TheProposal_IsAPlanValidateAccepts_AndExecutePaysIt()
    {
        var forest = Land("Forest");
        var mountain = Land("Mountain");
        var cost = Mana("{1}{G}");

        var plan = Payment.Propose(cost, Context);

        plan.Should().NotBeNull();
        Payment.Validate(cost, plan!, Context).IsValid.Should().BeTrue();
        forest.IsTapped.Should().BeFalse("judging a plan pays nothing");
        mountain.IsTapped.Should().BeFalse();
        Alice.ManaPool.Total.Should().Be(0);

        var receipt = Payment.ExecuteAsync(cost, plan!, Context).Sync();

        receipt.Paid.Should().BeTrue();
        receipt.Spent.Should().HaveCount(2);
        forest.IsTapped.Should().BeTrue();
        mountain.IsTapped.Should().BeTrue();
        Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public void APlanThatDoesNotPay_IsRefused_AndExecutePaysNothing()
    {
        // CR 601.2h — a Mountain's {R} does not pay {G}.
        var mountain = Land("Mountain");
        var cost = Mana("{G}");
        var use = ManaAbilityUse.Of(mountain, 0);
        var red = Payment.Offers(cost, Context).Single().Makes.Single();
        var plan = new PaymentPlan([use], [new UnitAssignment(red, CostSymbol.Of(ManaColor.Green))], []);

        var check = Payment.Validate(cost, plan, Context);
        check.IsValid.Should().BeFalse();
        check.Text.Should().Contain("does not pay");

        var receipt = Payment.ExecuteAsync(cost, plan, Context).Sync();

        receipt.Paid.Should().BeFalse();
        receipt.Check.IsValid.Should().BeFalse("the plan was judged before anything was paid");
        mountain.IsTapped.Should().BeFalse("an unvalidated plan activates nothing");
        Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public void APlanThatNamesASourceTwice_IsRefused()
    {
        var forest = Land("Forest");
        var use = ManaAbilityUse.Of(forest, 0);

        var check = Payment.Validate(Mana("{G}{G}"), Activating(use, use), Context);

        check.IsValid.Should().BeFalse();
        check.Text.Should().Contain("named twice");
    }

    [Fact]
    public void APlanThatNamesAnotherPlayersSource_IsRefused()
    {
        // CR 605.3a — a player activates the mana abilities of what they control.
        var theirs = (Permanent)_game.Place(Bob, "Forest");

        var check = Payment.Validate(Mana("{G}"), Activating(ManaAbilityUse.Of(theirs, 0)), Context);

        check.IsValid.Should().BeFalse();
        check.Text.Should().Contain("not yours");
        theirs.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void APlanThatSpendsManaThePayerWouldNotHave_IsRefused()
    {
        var forest = Land("Forest");
        var green = Payment.Offers(Mana("{G}"), Context).Single().Makes.Single();
        // The Forest's {G} is named, but the Forest is not activated.
        var plan = new PaymentPlan([], [new UnitAssignment(green, CostSymbol.Of(ManaColor.Green))], []);

        var check = Payment.Validate(Mana("{G}"), plan, Context);

        check.IsValid.Should().BeFalse();
        check.Text.Should().Contain("would not have");
        forest.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void ThePlan_NamesWhichAbilityOfASource_IsUsed()
    {
        // Karplusan Forest: "{T}: Add {C}" or "{T}: Add {R} or {G}. This land
        // deals 1 damage to you." Either pays {1}; the engine proposes the free
        // one, and the player may name the other (#4384's class: the ability
        // is the player's choice, CR 605.3a).
        var painland = Land("Karplusan Forest");
        var cost = Mana("{1}");
        var offers = Payment.Offers(cost, Context);
        offers.Should().HaveCountGreaterThan(1, "the land has more than one mana ability");

        var proposal = Payment.Propose(cost, Context)!;
        var proposed = offers.Single(o => o.Use == proposal.Activations.Single());
        proposed.Ability.ManaGenerated.Colorless.Should().Be(1, "the proposal uses the ability with no further cost");

        var red = offers.First(o => o.Ability.ManaGenerated.Red == 1);
        var plan = Payment.PlanWith(cost, Context, [red.Use]);
        Payment.Validate(cost, plan, Context).IsValid.Should().BeTrue();

        var receipt = Payment.ExecuteAsync(cost, plan, Context).Sync();

        receipt.Paid.Should().BeTrue();
        receipt.Spent.Single().Color.Should().Be(ManaColor.Red);
        painland.IsTapped.Should().BeTrue();
        Alice.LifeTotal.Should().Be(19, "the ability the player named deals its damage");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThePlan_NamesWhichUnitPaysASymbol(bool spendTheRiderMana)
    {
        // CR 106.6, 601.2h — Boseiju's {C} ("if that mana is spent on an
        // instant or sorcery spell, that spell can't be countered") and a
        // Wastes' {C} both float. Which one pays the instant's {1} is the
        // player's choice (#4455's class).
        var boseiju = _game.Place(Alice, BoseijuWhoSheltersAllFactory.Create(Alice));
        var wastes = Land("Wastes");
        var activator = new ManaAbilityActivator(_game.Services.EventBus);
        activator.ActivateManaAbility(boseiju.Abilities.OfType<IManaAbility>().Single(), Alice);
        activator.ActivateManaAbility(wastes.Abilities.OfType<IManaAbility>().First(), Alice);
        var withRider = Alice.ManaPool.Units.Single(u => u.Rider is not null);
        var plain = Alice.ManaPool.Units.Single(u => u.Rider is null);
        var instant = _game.Place(Alice, new Instant("Test Instant", "{1}"), ZoneType.Hand);
        var cost = TotalCost.OfMana(ManaCost.Parse("{1}"), ManaSpendContext.ForSpell(new ProspectiveSpell(instant, Alice)), instant);
        var plan = new PaymentPlan([], [new UnitAssignment(spendTheRiderMana ? withRider : plain, CostSymbol.Generic)], []);

        Payment.Validate(cost, plan, Context).IsValid.Should().BeTrue();
        var receipt = Payment.ExecuteAsync(cost, plan, Context).Sync();

        receipt.Paid.Should().BeTrue();
        receipt.Spent.Should().Equal(spendTheRiderMana ? withRider : plain);
        Alice.ManaPool.Units.Should().Equal(spendTheRiderMana ? plain : withRider);
        instant.PendingCastUncounterable.Should().Be(spendTheRiderMana);
    }

    public static TheoryData<string> ManaBearingAdditionalCosts => new()
    {
        "kicker", "offspring", "buyback", "multikicker", "splice",
    };

    private IAdditionalCost ManaBearing(string kind, ICard spell) => kind switch
    {
        "kicker" => new KickerAdditionalCost(spell, ManaCost.Parse("{2}")),
        "offspring" => new OffspringAdditionalCost(spell, ManaCost.Parse("{2}")),
        "buyback" => new BuybackAdditionalCost(spell, ManaCost.Parse("{2}")),
        "multikicker" => new MultikickerAdditionalCost(spell, ManaCost.Parse("{1}"), times: 2),
        _ => new SpliceOntoArcaneCost(spell, _game.Place(Alice, "Desperate Ritual", ZoneType.Hand),
            ManaCost.Parse("{2}"), _ => Array.Empty<IEffect>()),
    };

    [Theory]
    [MemberData(nameof(ManaBearingAdditionalCosts))]
    public void AnAdditionalCostsMana_IsInTheTotal_AndTheCostPaysNoneOfItItself(string kind)
    {
        // CR 601.2f, 118.8 — the total is the mana cost plus the additional
        // costs; paying it is one payment (601.2h), so the cost that added
        // the mana does not also take it from the pool.
        var spell = _game.Place(Alice, new Instant("Test Arcane", "{R}"), ZoneType.Hand);
        ((Card)spell).AddSubtype(CardSubtype.Arcane);
        var extra = ManaBearing(kind, spell);

        var cost = TotalCost.ForCast(spell, Alice, [Alice, Bob], additional: [extra]);

        cost.Mana.ToBraceString().Should().Be("{2}{R}");
        extra.CanPay(Alice).Should().BeTrue("whether the mana can be paid is the payment's question");
        Alice.AddManaToPool(ManaCost.Parse("{2}"));
        extra.Pay(Alice).Should().BeTrue();
        Alice.ManaPool.Total.Should().Be(2, "the cost paid no mana itself");
    }

    [Fact]
    public async Task ACastWithAnAdditionalManaCost_PaysItFromLands_InOnePayment()
    {
        // CR 601.2f-h — the kicker's mana comes from the same payment as the
        // mana cost, so untapped lands pay it (601.2g); it need not float.
        var lands = new[] { Land("Mountain"), Land("Mountain"), Land("Mountain") };
        var spell = _game.Place(Alice, new Sorcery("Test Kicked", "{R}"), ZoneType.Hand);
        ((Card)spell).SetPrintedCastCosts(ManaCost.Parse("{2}"), evoke: null);
        var flow = new SpellCastFlow(_game.Services.Stack, _game.Services.Zones, _game.Services.EventBus);
        var ctx = new GameContext(Alice, new[] { Alice, Bob }, Alice, 1, StepStateType.PreCombatMain, _game.Services.Stack);

        await flow.CastAsync(Alice, spell, SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()), new ScriptedAgent(), ctx,
            additionalCosts: [new KickerAdditionalCost(spell, ManaCost.Parse("{2}"))],
            payment: CastPayment.InFlow(Context));

        spell.Zone.Should().Be(ZoneType.Stack);
        lands.Should().OnlyContain(l => l.IsTapped);
        Alice.ManaPool.Total.Should().Be(0);
        ((Card)spell).WasKicked.Should().BeTrue();
    }

    [Fact]
    public async Task AKickedSpellCastAtPriority_PaysTheOneTotalFromLands()
    {
        // The game's own dispatch, the way a player or the bot casts: {R} and
        // the kicker {4} are one payment from untapped lands (CR 601.2f-h).
        var lands = Enumerable.Range(0, 5).Select(_ => Land("Mountain")).ToList();
        var spell = (Card)_game.Place(Alice,
            new Creature("Test Kicked", manaCost: "{R}", power: 1, toughness: 1), ZoneType.Hand);
        spell.SetPrintedCastCosts(ManaCost.Parse("{4}"), evoke: null);

        var cast = await _game.ActAsync(Alice, new PriorityAction.CastSpell(
            spell, [], AdditionalCosts: [new KickerAdditionalCost(spell, ManaCost.Parse("{4}"))]));

        cast.Should().BeTrue(string.Join(" | ", _game.Script(Alice).ActionsReversed));
        lands.Should().OnlyContain(l => l.IsTapped);
        Alice.ManaPool.Total.Should().Be(0);
        spell.WasKicked.Should().BeTrue();
    }

    [Fact]
    public async Task ACastWhosePlanDoesNotPay_IsRefusedBeforeItsOtherCostsArePaid()
    {
        // #4457's class — the spell's additional cost (sacrifice a creature)
        // is not paid when the mana of the plan does not pay: the plan is
        // judged before anything is paid, and the cast is reversed (CR 732.1).
        var bear = _game.Place(Alice, new Creature("Bear", "{1}{G}", 2, 2));
        var mountain = Land("Mountain");
        var spell = _game.Place(Alice, new Sorcery("Test Offering", "{G}"), ZoneType.Hand);
        var flow = new SpellCastFlow(_game.Services.Stack, _game.Services.Zones, _game.Services.EventBus);
        var ctx = new GameContext(Alice, new[] { Alice, Bob }, Alice, 1, StepStateType.PreCombatMain, _game.Services.Stack);
        var additional = new IAdditionalCost[] { new SacrificeCreatureCost(bear) };
        var agent = new ScriptedAgent();
        agent.QueueManaFrom(mountain);

        var act = () => flow.CastAsync(Alice, spell,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()) with { AdditionalCosts = additional }, agent, ctx,
            payment: CastPayment.Asked(Context));

        // The plan is refused where every answer is judged (#4610), and a seat
        // with no proposal to fall back on backs out.
        await act.Should().ThrowAsync<CastCancelledException>();
        _game.Services.Decisions.IllegalAnswers(SeatKind.Bot).Should().Be(1);
        bear.Zone.Should().Be(ZoneType.Battlefield, "the sacrifice was not paid");
        mountain.IsTapped.Should().BeFalse("nothing was activated");
        spell.Zone.Should().Be(ZoneType.Hand);
    }
}
