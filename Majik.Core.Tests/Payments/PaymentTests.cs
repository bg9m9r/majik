using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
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

        var receipt = Payment.Execute(cost, plan!, Context);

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

        var receipt = Payment.Execute(cost, plan, Context);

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

        var receipt = Payment.Execute(cost, plan, Context);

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
        var receipt = Payment.Execute(cost, plan, Context);

        receipt.Paid.Should().BeTrue();
        receipt.Spent.Should().Equal(spendTheRiderMana ? withRider : plain);
        Alice.ManaPool.Units.Should().Equal(spendTheRiderMana ? plain : withRider);
        instant.PendingCastUncounterable.Should().Be(spendTheRiderMana);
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
        var cost = TotalCost.ForCast(spell, Alice, ctx.AllPlayers, additional: additional);
        var plan = Payment.PlanFrom(cost, Context, [mountain]);

        var act = () => flow.CastAsync(Alice, spell,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()), new ScriptedAgent(), ctx,
            additionalCosts: additional, payment: CastPayment.Of(cost, plan, Context));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*mana payment failed*");
        bear.Zone.Should().Be(ZoneType.Battlefield, "the sacrifice was not paid");
        mountain.IsTapped.Should().BeFalse("nothing was activated");
        spell.Zone.Should().Be(ZoneType.Hand);
    }
}
