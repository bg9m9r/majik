using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.Factories;
using Majik.Core.Costs;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Effects;
using Majik.Core.Targeting;
using Majik.Core.Stack;
using Majik.Core.Game;
using Majik.Core.Game.Offering;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Payments;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

public sealed class FilteredObjectCostProbeTests
{
    [Fact]
    public async Task TwoOccurrencesOfTheSameCostCanBePaidWithSeparateCards()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Outlet", "{1}"));
        var discard = DiscardFilteredCost.CreatureCard();
        var ability = new ActivatedAbility(source, payer, costs: [discard, discard]);
        source.AddAbility(ability);
        var a = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var b = game.Place(payer, "Runeclaw Bear", ZoneType.Hand);
        var events = game.Record<DiscardedEvent>();
        game.SetTurn(payer);
        new OfferDryRun(game.Context(payer), game.Services.Effects).WhyNotActivate(ability).Should().BeNull();
        (await game.ActivateAsync(payer, ability)).Should().BeTrue();
        a.Zone.Should().Be(ZoneType.Graveyard);
        b.Zone.Should().Be(ZoneType.Graveyard);
        events.Should().HaveCount(2).And.OnlyContain(e => ReferenceEquals(e.Source, source));
        var paid = ((StackActivation)game.Services.Stack.Top!).PaidObjects;
        paid.Select(part => part.PartIndex).Should().Equal(0, 1);
        paid.SelectMany(part => part.Objects).Select(o => o.Object).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public async Task CannotTapTheOnlyManaCreatureForBothTheManaAndTheTapCost()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Outlet", "{1}"));
        var elf = game.Place(payer, "Llanowar Elves");
        game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var ability = new ActivatedAbility(source, payer, costs: [
            new ManaCostCost(ManaCost.Parse("{G}")), DiscardFilteredCost.CreatureCard(),
            new TapCreaturesWithTotalPowerCost(source, 1)]);
        source.AddAbility(ability);
        game.SetTurn(payer, turn: 2);
        var offer = new OfferDryRun(game.Context(payer), game.Services.Effects);
        offer.WhyNotActivate(ability).Should().NotBeNull("the one Elf cannot tap twice");
        var forest = game.Place(payer, "Forest");
        offer = new OfferDryRun(game.Context(payer), game.Services.Effects);
        offer.WhyNotActivate(ability).Should().BeNull("the Forest can supply the mana");
        var total = TotalCost.Of(ability.Costs, payer, Majik.Core.Mana.ManaSpendContext.ForAbilityCost(source));
        var sources = Payment.Offers(total, PaymentContext.For(payer));
        sources.Should().Contain(offer => ReferenceEquals(offer.Source, forest));
        sources.Should().NotContain(offer => ReferenceEquals(offer.Source, elf));
        game.Script(payer).QueueManaFrom(forest);
        (await game.ActivateAsync(payer, ability)).Should().BeTrue();
        ((Permanent)elf).IsTapped.Should().BeTrue();
    }

    [Fact]
    public void OneOrdinarySacrificeStopsAtTheFirstEligiblePermanent()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        for (int i = 0; i < 12; i++) game.Place(payer, new Artifact($"Artifact {i}", "{1}"));
        int visits = 0;
        var cost = new SacrificeFilteredCost(permanent =>
        {
            visits++;
            return permanent.HasType(CardType.Artifact);
        }, "sacrifice an artifact");
        var total = TotalCost.Of([cost], payer, Majik.Core.Mana.ManaSpendContext.None);
        Payment.IsPayable(total, PaymentContext.For(payer)).Should().BeTrue();
        visits.Should().Be(1);
    }

    [Fact]
    public async Task TwoFilteredDiscardsNeedTwoDifferentCards()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Discard outlet", "{2}"));
        var ability = new ActivatedAbility(source, payer,
            costs: [DiscardFilteredCost.CreatureCard(), DiscardFilteredCost.CreatureCard()]);
        source.AddAbility(ability);
        var first = game.Place(payer, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        game.SetTurn(payer);
        var offer = new OfferDryRun(game.Context(payer), game.Services.Effects);

        offer.WhyNotActivate(ability).Should().NotBeNull();
        (await game.ActivateAsync(payer, ability)).Should().BeFalse();
        first.Zone.Should().Be(ZoneType.Hand);

        var second = game.Place(payer, new Creature("Runeclaw Bear", "{1}{G}", 2, 2), ZoneType.Hand);
        offer.WhyNotActivate(ability).Should().BeNull();
        (await game.ActivateAsync(payer, ability)).Should().BeTrue();
        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ADiscardPromptKeepsTheOnlyCardThatPaysALaterPart()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Discard outlet", "{2}"));
        var ability = new ActivatedAbility(source, payer,
            costs: [DiscardFilteredCost.CreatureCard(), new DiscardFilteredCost(ObjectFilter.Named("Craw Wurm"))]);
        source.AddAbility(ability);
        var wurm = game.Place(payer, "Craw Wurm", ZoneType.Hand);
        var bears = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var elf = game.Place(payer, "Llanowar Elves", ZoneType.Hand);
        game.SetTurn(payer);
        game.Script(payer).QueueChoice(options =>
        {
            options.Should().BeEquivalentTo(new object[] { bears, elf });
            return [elf];
        });

        (await game.ActivateAsync(payer, ability)).Should().BeTrue();
        wurm.Zone.Should().Be(ZoneType.Graveyard);
        elf.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task ManaAbilityDiscardingTwoLeavesTheCardForTheAbilityItFunds()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var outlet = game.Place(payer, new Artifact("Mana outlet", "{1}"));
        var creatureCost = new DiscardFilteredCost(ObjectFilter.Is(CardType.Creature), 2);
        outlet.AddAbility(new ManaAbility(outlet, payer, ManaCost.Parse("{G}"), () => creatureCost.CanPay(payer),
            ManaAbilityCosts.Pays(creatureCost)));
        var source = game.Place(payer, new Artifact("Discard outlet", "{2}"));
        var ability = new ActivatedAbility(source, payer, costs: [
            new ManaCostCost(ManaCost.Parse("{G}")), new DiscardFilteredCost(ObjectFilter.Named("Craw Wurm")),
        ]);
        source.AddAbility(ability);
        var wurm = game.Place(payer, new Creature("Craw Wurm", "{4}{G}{G}", 6, 4), ZoneType.Hand);
        var bears = game.Place(payer, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        game.SetTurn(payer);
        var offer = new OfferDryRun(game.Context(payer), game.Services.Effects);

        offer.WhyNotActivate(ability).Should().NotBeNull();
        var elf = game.Place(payer, new Creature("Llanowar Elves", "{G}", 1, 1), ZoneType.Hand);
        offer.WhyNotActivate(ability).Should().BeNull();
        var discards = game.Record<DiscardedEvent>();
        game.Script(payer).QueueManaFrom(outlet);

        (await game.ActivateAsync(payer, ability)).Should().BeTrue();
        foreach (var card in new[] { wurm, bears, elf }) card.Zone.Should().Be(ZoneType.Graveyard);
        discards.Should().HaveCount(3);
        discards.Should().OnlyContain(e => ReferenceEquals(e.Source, ReferenceEquals(e.Card, wurm) ? source : outlet));
        var activation = (StackActivation)game.Services.Stack.Top!;
        activation.PaidObjects.Should().ContainSingle().Which.Objects.Should().ContainSingle()
            .Which.View.Name.Should().Be("Craw Wurm");
    }

    [Fact]
    public async Task GildedGooseUsesItsSourceAndPayerForTheFoodCost()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var goose = game.Place(payer, "Gilded Goose");
        var food = TokenFactory.CreateFood(payer, game.Services.Zones);
        game.SetTurn(payer, turn: 2);
        var mana = goose.Abilities.OfType<GildedGooseManaAbility>().First();
        var part = (IObjectSelectionCost)mana.SacrificeChoice;
        var expected = new SacrificePayment(payer, new(goose, IsCost: true));
        var events = game.Record<PermanentSacrificedEvent>();

        mana.CanActivate().Should().BeTrue();
        part.Selection.PaymentBy(payer).Should().Be(expected);
        (await game.ActAsync(payer, new PriorityAction.ActivateManaAbility(goose, mana))).Should().BeTrue();

        part.Selection.PaymentBy(payer).Should().Be(expected);
        events.Should().ContainSingle(e => ReferenceEquals(e.SacrificedCard, food)
            && ReferenceEquals(e.SacrificingPlayer, payer) && e.Cause == expected.Cause);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManaAbilityCannotChooseOrPayAfterItsSourceLeaves(bool mustDiscard)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var outlet = game.Place(payer, new Artifact("Outlet", "{1}"));
        var first = game.Place(payer, new Land("Red well"));
        var second = game.Place(payer, new Land("Green well"));
        if (mustDiscard)
        {
            second.AddAbility(new ManaAbility(second, payer, ManaCost.Parse("{G}"),
                ManaRead.Cost(() => !second.IsTapped), ManaAbilityCosts.Pays(new DiscardACardCost())));
            game.Place(payer, "Island", ZoneType.Hand);
        }
        else second.AddAbility(new ManaAbility(second, payer, ManaCost.Parse("{G}")));

        var firstResolved = false;
        first.AddAbility(new ManaAbility(first, payer, ManaCost.Parse("{R}"), () => !first.IsTapped,
            _ =>
            {
                firstResolved = true;
                game.Services.Zones.Sacrifice(second, payer, new(first, IsCost: true));
            }) { CostSacrificesOrDiscards = true });
        var ability = new ActivatedAbility(outlet, payer, costs: [
            new ManaCostCost(ManaCost.Parse("{R}{G}")), DiscardFilteredCost.CreatureCard()]);
        outlet.AddAbility(ability);
        var bears = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        game.SetTurn(payer);
        game.Script(payer).QueueManaFrom(first, second);

        (await game.ActivateAsync(payer, ability)).Should().BeFalse();
        firstResolved.Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public void TotalPowerFeasibilityOn120Tokens()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Power outlet", "{1}"));
        var spec = new TokenFactory.TokenSpec("Goblin", 1, 1, [CardSubtype.Goblin], null, [ManaColor.Red]);
        for (var i = 0; i < 120; i++) TokenFactory.CreateOnBattlefield(spec, payer, game.Services.Zones);
        game.SetTurn(payer);
        var offer = new OfferDryRun(game.Context(payer), game.Services.Effects);

        CanPay(12, 60).Should().BeTrue();
        CanPay(61, 60).Should().BeFalse();
        CanPay(119, null, reserveCreature: true).Should().BeTrue();
        CanPay(120, null, reserveCreature: true).Should().BeFalse();

        bool CanPay(int threshold, int? maximum, bool reserveCreature = false)
        {
            var context = new CostContext(source, payer);
            var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "creatures with enough total power",
                new ObjectCostGroup(MinimumTotalPower: threshold, Range: new(maximum))).Bind(context);
            var other = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "a creature").Bind(context);
            var ability = new ActivatedAbility(source, payer, costs: reserveCreature ? [cost, other] : [cost]);
            source.AddAbility(ability);
            return offer.WhyNotActivate(ability) is null;
        }
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void TwoOverlappingPowerGroupsShare120Tokens(int secondThreshold, bool payable)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Power outlet", "{1}"));
        var token = new TokenFactory.TokenSpec("Goblin", 1, 1, [CardSubtype.Goblin], null, [ManaColor.Red]);
        for (var i = 0; i < 120; i++) TokenFactory.CreateOnBattlefield(token, payer, game.Services.Zones);
        game.SetTurn(payer);
        var costs = new[] { 60, secondThreshold }.Select(power =>
            new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "creatures with enough total power",
                new ObjectCostGroup(MinimumTotalPower: power, Range: new())).Bind(new CostContext(source, payer)));
        var total = TotalCost.Of(costs, payer, Majik.Core.Mana.ManaSpendContext.ForAbilityCost(source));
        Payment.IsPayable(total, PaymentContext.For(payer)).Should().Be(payable);
    }

    [Fact]
    public async Task ATotalPowerPromptLeavesTheOnlyCreatureThatPaysALaterPart()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = game.Place(payer, new Artifact("Power outlet", "{1}"));
        var context = new CostContext(source, payer);
        var group = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "creatures with total power 4 or greater",
            new ObjectCostGroup(MinimumTotalPower: 4, Range: new(2))).Bind(context);
        var named = new CostDef.Sacrifice(ObjectFilter.Named("Craw Wurm"), 1, "a creature named Craw Wurm").Bind(context);
        var ability = new ActivatedAbility(source, payer, costs: [group, named]);
        source.AddAbility(ability);
        var wurm = game.Place(payer, "Craw Wurm");
        var bears = game.Place(payer, "Grizzly Bears");
        var bear = game.Place(payer, "Runeclaw Bear");
        game.SetTurn(payer);
        game.Script(payer).QueueChoice(options =>
        {
            options.Should().BeEquivalentTo(new object[] { bears, bear });
            return [bears];
        });

        (await game.ActivateAsync(payer, ability)).Should().BeTrue();
        foreach (var card in new[] { wurm, bears, bear }) card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ErebossEmissary_OnlyAcceptsCreatureCardsInHand()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Erebos's Emissary", "{3}{B}", 3, 3)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.Discard(1, ObjectFilter.Is(CardType.Creature))),
                Seq.Of<TargetSpec>(),
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.Of(2)),
                TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var unrelated = game.Place(alice, new Artifact("Mind Stone", "{2}"), ZoneType.Hand);
        game.SetTurn(alice);

        new OfferDryRun(game.Context(alice), game.Services.Effects).WhyNotActivate(AbilityOf(source)).Should().NotBeNull();
        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeFalse();
        unrelated.Zone.Should().Be(ZoneType.Hand);

        var creature = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        new OfferDryRun(game.Context(alice), game.Services.Effects).WhyNotActivate(AbilityOf(source)).Should().BeNull();
        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();
        await game.ResolveAsync();

        creature.Zone.Should().Be(ZoneType.Graveyard);
        unrelated.Zone.Should().Be(ZoneType.Hand);
        source.GetEffectivePower().Should().Be(5);
    }

    [Fact]
    public async Task SlaughterPriestOfMogis_ExcludesTheCopiedSourceOnlyFromTheCreatureBranch()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var alice = game.Alice;
        var bob = game.Bob;
        var definition = CardDefinition.Creature("Slaughter-Priest of Mogis", "{B}{R}", 2, 2)
            .Activated(c => c.Mana("{2}").Sacrifice(
                    (ObjectFilter.Is(CardType.Creature) & ObjectFilter.Other) | ObjectFilter.Is(CardType.Enchantment),
                    "another creature or an enchantment"),
                _ => { }, EffectDef.Grant(new Affected.ThisObject(), "First strike"));
        var original = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var copy = TokenFactory.CreateCopies(original, alice, 1, game.Services.Zones).Single();
        var carolsBear = game.Place(game.Carol, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var dave = game.Players[3];
        var davesBear = game.Place(dave, new Creature("Runeclaw Bear", "{1}{G}", 2, 2));
        game.Services.Effects.Register(ControlEffects.Gain(copy, bob));
        game.SetTurn(bob);
        game.AddMana(bob, "CC");

        (await game.ActivateAsync(bob, AbilityOf(copy))).Should().BeFalse();

        var bobsOmen = game.Place(bob, new Enchantment("Omen of the Sea", "{1}{U}"));
        (await game.ActivateAsync(bob, AbilityOf(copy))).Should().BeTrue();
        await game.ResolveAsync();

        bobsOmen.Zone.Should().Be(ZoneType.Graveyard);
        copy.HasEffectiveKeyword("First strike").Should().BeTrue();
        foreach (var survivor in new[] { original, carolsBear, davesBear })
            survivor.Zone.Should().Be(ZoneType.Battlefield);
        // The enchantment branch does not exclude the source.
        game.Services.Effects.Register(TypeEffects.AddType(copy, CardType.Enchantment));
        game.AddMana(bob, "CC");
        var sacrifices = game.Record<PermanentSacrificedEvent>();
        (await game.ActivateAsync(bob, AbilityOf(copy))).Should().BeTrue();
        sacrifices.Should().ContainSingle().Which.SacrificedCard.Should().BeSameAs(copy);
    }

    [Fact]
    public async Task HedronDetonator_RequiresTwoArtifacts()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var filter = ObjectFilter.Is(CardType.Artifact);
        var definition = CardDefinition.Creature("Hedron Detonator", "{2}{R}", 2, 3)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.TapSelf(), new CostDef.Sacrifice(filter, 2, "two artifacts")),
                Seq.Of<TargetSpec>(),
                new EffectDef.ExileTopForPlay(1),
                TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var first = game.Place(alice, new Artifact("Chromatic Star", "{1}"));
        var nearMiss = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeFalse();
        source.IsTapped.Should().BeFalse();

        var second = game.Place(alice, new Artifact("Chromatic Sphere", "{1}"));
        var batches = game.Record<CardsMovedTogetherEvent>();
        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();

        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
        nearMiss.Zone.Should().Be(ZoneType.Battlefield);
        source.IsTapped.Should().BeTrue();
        batches.Should().ContainSingle().Which.Moves.Moves.Should().HaveCount(2);
    }

    [Fact]
    public void TwoArtifactsRejectDuplicateNominationBeforeMoving()
    {
        using var game = new TestGame();
        var first = game.Place(game.Alice, new Artifact("Mind Stone", "{2}"));
        var second = game.Place(game.Alice, new Artifact("Sol Ring", "{1}"));
        var cost = SacrificeFilteredCost.TwoArtifacts();
        cost.ChoosePermanents([first, first]);

        Action pay = () => cost.Pay(game.Alice);

        pay.Should().Throw<Majik.Core.Domain.Exceptions.InvalidPlayerActionException>();
        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task TwoDiscardedCardsLeaveTogether()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Sphinx of the Chimes", "{4}{U}{U}", 5, 6)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.Discard(2, !ObjectFilter.Is(CardType.Land))),
                Seq.Of<TargetSpec>(), new EffectDef.ExileTopForPlay(1), TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        game.Place(alice, new Artifact("Mind Stone", "{2}"), ZoneType.Hand);
        game.Place(alice, "Forest", ZoneType.Hand);
        game.SetTurn(alice);
        var batches = game.Record<CardsMovedTogetherEvent>();

        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();

        batches.Should().ContainSingle().Which.Moves.Moves.Should().HaveCount(2);
    }

    [Fact]
    public async Task ReplacedDiscardStillPays()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Erebos's Emissary", "{3}{B}", 3, 3)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.Discard(1, ObjectFilter.Is(CardType.Creature))),
                Seq.Of<TargetSpec>(),
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.Of(2)),
                TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var card = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        game.Services.Zones.Replacements!.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => ReferenceEquals(move.Card, card) && move.ToZone == ZoneType.Graveyard,
            (move, _) => move with { ToZone = ZoneType.Exile }));
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();
        await game.ResolveAsync();

        card.Zone.Should().Be(ZoneType.Exile);
        source.GetEffectivePower().Should().Be(5);
    }

    [Fact]
    public async Task FailingLaterCostReversesAFilteredSacrifice()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Creature("Hedron Detonator", "{2}{R}", 2, 3));
        var first = game.Place(alice, new Artifact("Chromatic Star", "{1}"));
        var second = game.Place(alice, new Artifact("Chromatic Sphere", "{1}"));
        var filter = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Artifact), 2, "two artifacts");
        var sacrifice = filter.Bind(new CostContext(source, alice));
        var ability = new ActivatedAbility(source, alice, costs: [sacrifice, new FailingCost()]);
        source.AddAbility(ability);
        game.SetTurn(alice);
        var before = first.Ref;

        (await game.ActivateAsync(alice, ability)).Should().BeFalse();

        first.Zone.Should().Be(ZoneType.Battlefield);
        first.Ref.Should().Be(before);
        second.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Stack.Top.Should().BeNull();
    }

    [Fact]
    public async Task DoomCannonReadsEachSourcesOwnChoice()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Doom Cannon probe", "{6}", 3, 3)
            .Activated(c => c.Sacrifice(ObjectFilter.Is(CardType.Creature) & ObjectFilter.OfChosenCreatureType,
                "a creature of the chosen type"), _ => { },
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(1)));
        var original = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        new CreatureTypeChoice(original).Choose("Elf");
        var copy = TokenFactory.CreateCopies(original, alice, 1, game.Services.Zones).Single();
        var elf = game.Place(alice, "Elvish Mystic", ZoneType.Battlefield);
        var goblin = game.Place(alice, "Goblin Guide", ZoneType.Battlefield);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, AbilityOf(copy))).Should().BeFalse();

        new CreatureTypeChoice(copy).Choose("Goblin");
        (await game.ActivateAsync(alice, AbilityOf(copy))).Should().BeTrue();
        goblin.Zone.Should().Be(ZoneType.Graveyard);
        elf.Zone.Should().Be(ZoneType.Battlefield);
        await game.ResolveAsync();
        (await game.ActivateAsync(alice, AbilityOf(original))).Should().BeTrue();
        elf.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task PaidViewSurvivesSubsequentMovesAndAnAbilityCopy()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Artifact("Witch's Oven", "{1}"));
        var creature = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var reference = creature.Ref;
        game.Services.Effects.Register(PtEffects.PumpUntilEndOfTurn(creature, 3, 3));
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "a creature")
            .Bind(new CostContext(source, alice));
        var reads = new List<PaidObject>();
        var ability = new ActivatedAbility(source, alice, costs: [cost],
            effects: [Effect.WithContext("read the sacrificed creature", ctx => reads.Add(ctx.PaidObjects.Single().Objects.Single()))]);
        source.AddAbility(ability);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();
        game.Services.Zones.MoveCard(creature, ZoneType.Graveyard, ZoneType.Hand);
        game.Services.Zones.MoveCard(creature, ZoneType.Hand, ZoneType.Battlefield, alice);
        OntoTheStack.CopyActivation(game.Services.Stack, (StackActivation)game.Services.Stack.Top!, alice, game.Services.EventBus);
        await game.ResolveAsync();

        reads.Should().HaveCount(2).And.OnlyContain(paid => paid.Object == reference && paid.View.Power == 5);
        creature.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task SeparateSlotsAndDifferentNamesOfferOnlyChoicesThatCanFinishTheGroup()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Artifact("Transmutation Font", "{5}"));
        var artifact = game.Place(alice, new Artifact("Walking Ballista", "{X}{X}"));
        var artifactCreature = game.Place(alice, new Creature("Walking Ballista", "{X}{X}", 1, 1));
        var viable = game.Place(alice, new Artifact("Mind Stone", "{2}"));
        game.Services.Effects.Register(TypeEffects.AddType(artifactCreature, CardType.Artifact));
        var group = new ObjectCostGroup([ObjectFilter.Is(CardType.Artifact), ObjectFilter.Is(CardType.Creature)],
            CostNames.Different);
        var cost = new CostDef.Sacrifice(ObjectFilter.Other, 2, "an artifact and a creature with different names", group)
            .Bind(new CostContext(source, alice));
        var ability = new ActivatedAbility(source, alice, costs: [cost]);
        source.AddAbility(ability);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();

        viable.Zone.Should().Be(ZoneType.Graveyard);
        artifactCreature.Zone.Should().Be(ZoneType.Graveyard);
        artifact.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task CombinedPowerGatesTheOfferAndTheBotsChoices()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Artifact("Power payment probe", "{1}"));
        var tooSmall = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var first = game.Place(alice, new Creature("Craw Wurm", "{4}{G}{G}", 6, 4));
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 2, "two creatures with total power 12",
            new ObjectCostGroup(MinimumTotalPower: 12)).Bind(new CostContext(source, alice));
        var ability = new ActivatedAbility(source, alice, costs: [cost]);
        source.AddAbility(ability);
        game.SetTurn(alice);
        var offer = new OfferDryRun(game.Context(alice), game.Services.Effects);
        offer.WhyNotActivate(ability).Should().NotBeNull();

        var second = game.Place(alice, new Creature("Colossal Dreadmaw", "{4}{G}{G}", 6, 6));
        offer.WhyNotActivate(ability).Should().BeNull();
        game.SetAgent(alice, new HeuristicBotAgent());

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();
        tooSmall.Zone.Should().Be(ZoneType.Battlefield);
        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void SuspectedIsRefusedEvenInAnAlternativeBranch()
    {
        using var game = new TestGame();
        var source = new Creature("Rune-Brand Juggler", "{B}{R}", 2, 2);
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Artifact) | ObjectFilter.Suspected, 1,
            "an artifact or a suspected creature");
        var bind = () => cost.Bind(new CostContext(source, game.Alice));

        bind.Should().Throw<NotSupportedException>().WithMessage("*suspected*#5560*");
    }

    private sealed class FailingCost : ICost
    {
        public string Description => "pay a later cost";
        public bool CanPay(Player player) => true;
        public void Pay(Player player) => throw new InvalidOperationException("Payment refused.");
    }

    private static ActivatedAbility AbilityOf(Permanent source) => source.Abilities.OfType<ActivatedAbility>().Single();
}
