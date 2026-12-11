using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Costs;

public sealed class RepeatableManaPaymentProbes
{
    [Fact]
    public async Task MetalcraftIsCheckedAtEachActivationBeforeAnythingIsPaid()
    {
        using var game = new TestGame();
        var petal = (Permanent)game.Place(game.Alice, "Lotus Petal");
        var opal = (Permanent)game.Place(game.Alice, "Mox Opal");
        game.Place(game.Alice, "Ornithopter");
        var cost = TotalCost.OfMana(ManaCost.Parse("{2}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var refused = Payment.PlanWith(cost, context, [ManaAbilityUse.Of(petal, 0), ManaAbilityUse.Of(opal, 0)]);
        Payment.Validate(cost, refused, context).IsValid.Should().BeFalse();
        (await Payment.ExecuteAsync(cost, refused, context, game.Context())).Paid.Should().BeFalse();
        petal.Zone.Should().Be(ZoneType.Battlefield);
        opal.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(0);

        var plan = Payment.PlanFrom(cost, context, [petal, opal]);
        plan.Activations.Select(a => a.Source).Should().Equal(opal.Ref, petal.Ref);
        (await Payment.ExecuteAsync(cost, plan, context, game.Context())).Paid.Should().BeTrue();
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 3)]
    public async Task TreasureReadsItsMultiplierAtItsOwnActivation(bool treasureFirst, int demand)
    {
        using var game = new TestGame();
        var dragon = game.Place(game.Alice, "Goldspan Dragon");
        var altar = game.Place(game.Alice, "Phyrexian Altar");
        var gold = TokenFactory.CreatePredefined(PredefinedToken.Gold, game.Alice)[0];
        var treasure = TokenFactory.CreateTreasure(game.Alice);
        var cost = TotalCost.OfMana(ManaCost.Parse(demand.ToString()), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var sacrifice = ManaAbilityUse.Of(altar, 0) with { CostObjects = [dragon] };
        var coins = ManaAbilityUse.Of(gold, 0);
        var doubled = ManaAbilityUse.Of(treasure, 0);
        var plan = Payment.PlanWith(cost, context, treasureFirst ? [coins, doubled, sacrifice] : [sacrifice, coins, doubled]);

        (await Payment.ExecuteAsync(cost, plan, context, game.Context())).Paid.Should().BeTrue();
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public void PayingLifeForAColorRequiresTheArtifactToStillBePresent()
    {
        using var game = new TestGame();
        var petal = game.Place(game.Alice, "Lotus Petal");
        var spire = game.Place(game.Alice, "Spire of Industry");
        var abilities = spire.Abilities.OfType<ManaAbility>().ToList();
        var colored = abilities.FindIndex(a => a.ManaGenerated.Green == 1);
        var cost = TotalCost.OfMana(ManaCost.Parse("{G}{G}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var green = petal.Abilities.OfType<ManaAbility>().ToList().FindIndex(a => a.ManaGenerated.Green == 1);
        var petalUse = ManaAbilityUse.Of(petal, green);
        var spireUse = ManaAbilityUse.Of(spire, colored);
        Payment.Validate(cost, Payment.PlanWith(cost, context, [petalUse, spireUse]), context).IsValid.Should().BeFalse();
        Payment.Validate(cost, Payment.PlanWith(cost, context, [spireUse, petalUse]), context).IsValid.Should().BeTrue();
        abilities.Should().ContainSingle(a => a.ExtraCost == null && a.ManaGenerated == ManaCost.Parse("{C}"));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task ACountedCreatureStopsProducingManaAfterItIsSacrificed(int demand, bool payable)
    {
        using var game = new TestGame();
        var altar = game.Place(game.Alice, "Phyrexian Altar");
        var elf = game.Place(game.Alice, "Llanowar Elves");
        var archdruid = game.Place(game.Alice, "Elvish Archdruid");
        var cost = TotalCost.OfMana(ManaCost.Parse($"{{{demand}}}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var plan = Payment.PlanWith(cost, context, [
            ManaAbilityUse.Of(altar, 0) with { CostObjects = [elf] }, ManaAbilityUse.Of(archdruid, 0)]);
        Payment.Validate(cost, plan, context).IsValid.Should().Be(payable);
        (await Payment.ExecuteAsync(cost, plan, context, game.Context())).Paid.Should().Be(payable);
        elf.Zone.Should().Be(payable ? ZoneType.Graveyard : ZoneType.Battlefield);
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public void ExertReservesTheLandButLeavesItOnTheBattlefield()
    {
        using var game = new TestGame();
        var arena = (Permanent)game.Place(game.Alice, "Arena of Glory");
        game.AddMana(game.Alice, "R");
        var exert = arena.Abilities.OfType<ManaAbility>().Single(a => a.ExtraCost?.Mana != null);
        var after = ManaPaymentState.Start(game.Alice).Advance(exert, ManaSpendContext.None).Single().After;
        after.IsUnavailable(arena).Should().BeTrue();
        var present = ManaRead.Battlefield(arena, cards => cards.Contains(arena));
        ((ManaRead<bool>)present.Target!).In(after).Should().BeTrue();
    }

    [Fact]
    public void ColorsAreReadAfterThePermanentProvidingRedLeaves()
    {
        using var game = new TestGame();
        var cantor = game.Place(game.Alice, "Wild Cantor");
        var tender = game.Place(game.Alice, "Bloom Tender");
        var cost = TotalCost.OfMana(ManaCost.Parse("{W}{R}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var white = ManaAbilityUse.Of(cantor, 0);
        var vivid = ManaAbilityUse.Of(tender, 0);
        Payment.Validate(cost, Payment.PlanWith(cost, context, [white, vivid]), context).IsValid.Should().BeFalse();
        Payment.Validate(cost, Payment.PlanWith(cost, context, [vivid, white]), context).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ACallbackOnlyPowerReadMayPrecedeButCannotFollowACounterPayment()
    {
        using var game = new TestGame();
        var marwyn = game.Place(game.Alice, "Marwyn, the Nurturer");
        var prism = (Permanent)game.Place(game.Alice, "Pentad Prism");
        prism.Counters.Add(CounterType.Charge, 1);
        var cost = TotalCost.OfMana(ManaCost.Parse("{2}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var counter = ManaAbilityUse.Of(prism, 0);
        var power = ManaAbilityUse.Of(marwyn, 0);
        Payment.Validate(cost, Payment.PlanWith(cost, context, [counter, power]), context).IsValid.Should().BeFalse();
        Payment.Validate(cost, Payment.PlanWith(cost, context, [power, counter]), context).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ACounterPaymentCanEnableAPreviouslyUnavailableAbility()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Gemstone Caverns");
        source.AddAbility(new ManaAbility(source, game.Alice, ManaCost.Parse("G"), ManaRead.Cost(() => true),
            ManaAbilityCosts.PlacesCounter(CounterType.Luck, "Put a luck counter on it",
                _ => source.Counters.Add(CounterType.Luck)), tapsAsCost: false) { OnceEachTurnLine = "Place a counter" });
        var cost = TotalCost.OfMana(ManaCost.Parse("{G}{W}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        var plan = Payment.Propose(cost, context);
        plan.Should().NotBeNull();
        (await Payment.ExecuteAsync(cost, plan!, context, game.Context())).Paid.Should().BeTrue();
        source.Counters.Count(CounterType.Luck).Should().Be(1);
    }

    [Fact]
    public async Task TheSameCreatureMayTapAndThenSacrificeItselfForMana()
    {
        using var game = new TestGame();
        var cantor = (Permanent)game.Place(game.Alice, "Wild Cantor");
        var mantle = (Permanent)game.Place(game.Alice, "Paradise Mantle");
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, mantle.Abilities.OfType<EquipActivatedAbility>().Single(), cantor)).Should().BeTrue();
        await game.ResolveAsync();

        var context = PaymentContext.For(game.Alice);
        var available = new ManaAvailability(context);
        var cost = TotalCost.OfMana(ManaCost.Parse("{U}{B}"), ManaSpendContext.None);
        available.Potential.Should().Be(2);
        Payment.IsPayable(cost, context).Should().BeTrue();
        Payment.Propose(cost, context).Should().BeNull();
        var plan = Payment.PlanFrom(cost, context, [cantor]);
        (await Payment.ExecuteAsync(cost, plan, context, game.Context())).Paid.Should().BeTrue();
        cantor.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void AManualOfferCanUseAnyOfThirtyLandsToFeedARefractor()
    {
        using var game = new TestGame();
        var lands = new[] { "Plains", "Island", "Swamp", "Mountain", "Forest", "Wastes" }
            .SelectMany(name => Enumerable.Range(0, 5).Select(_ => game.Place(game.Alice, name))).ToArray();
        var refractor = game.Place(game.Alice, "Energy Refractor");
        var resolver = new ManaPaymentResolver();

        var options = resolver.OptionsFor(game.Alice, ManaCost.Parse("{U}{U}"), ManaSpendContext.None,
            exclude: null, autoAvailable: true);

        options.Sources.Select(source => source.Source).Should().BeEquivalentTo(lands.Append(refractor));
        game.Alice.ManaPool.Total.Should().Be(0);
        lands.OfType<Permanent>().Should().OnlyContain(land => !land.IsTapped);
    }

    [Fact]
    public void AltarWithTwoCreaturesOffersBlackAndGreen()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Phyrexian Altar");
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Alice, "Grizzly Bears");

        var offered = Offers(game, "{B}{G}");

        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Battlefield);
        game.Alice.ManaPool.Total.Should().Be(0);
        offered.Should().BeTrue();
    }

    [Fact]
    public void TwoAltarsCannotReuseOneCreature()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Phyrexian Altar");
        game.Place(game.Alice, "Phyrexian Altar");
        game.Place(game.Alice, "Grizzly Bears");

        Offers(game, "{B}{G}").Should().BeFalse();
    }

    [Fact]
    public void TwoPrismCountersOfferBlueAndBlack()
    {
        using var game = new TestGame();
        var prism = (Permanent)game.Place(game.Alice, "Pentad Prism");
        prism.Counters.Add(CounterType.Charge, 2);

        var offered = Offers(game, "{U}{B}");

        prism.Counters.Count(CounterType.Charge).Should().Be(2);
        game.Alice.ManaPool.Total.Should().Be(0);
        offered.Should().BeTrue();
    }

    [Fact]
    public void TwoIsletsCannotReuseOneLife()
    {
        using var game = new TestGame();
        game.Alice.SetLifeTotal(1);
        game.Place(game.Alice, "Fiery Islet");
        game.Place(game.Alice, "Fiery Islet");

        var offered = Offers(game, "{U}{R}");

        game.Alice.LifeTotal.Should().Be(1);
        offered.Should().BeFalse();
    }

    [Fact]
    public void WallOfRootsOffersOneGreenWithinItsTurnLimit()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Wall of Roots");

        Offers(game, "{G}").Should().BeTrue();
        Offers(game, "{G}{G}").Should().BeFalse();
    }

    [Fact]
    public async Task APrismPaymentExecutesTwoUsesOfOneSource()
    {
        using var game = new TestGame();
        var prism = (Permanent)game.Place(game.Alice, "Pentad Prism");
        prism.Counters.Add(CounterType.Charge, 2);
        var total = TotalCost.OfMana(ManaCost.Parse("{U}{B}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);

        var plan = Payment.Propose(total, context);

        plan.Should().NotBeNull();
        plan!.Activations.Select(use => use.Source).Should().Equal(prism.Ref, prism.Ref);
        var receipt = await Payment.ExecuteAsync(total, plan, context, game.Context());
        receipt.Paid.Should().BeTrue();
        receipt.Spent.Select(unit => unit.Color).Should().BeEquivalentTo([ManaColor.Blue, ManaColor.Black]);
        prism.Counters.Count(CounterType.Charge).Should().Be(0);
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task ManualAltarCastAsksForEachSacrificeWithTheRemainingCreatures()
    {
        using var game = new TestGame();
        var altar = game.Place(game.Alice, "Phyrexian Altar");
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Alice, "Grizzly Bears");
        var kept = game.Place(game.Alice, "Grizzly Bears");
        var target = game.Place(game.Bob, "Grizzly Bears");
        var spell = game.Place(game.Alice, "Abrupt Decay", ZoneType.Hand);
        var script = game.Script(game.Alice);
        script.QueueMana(request =>
        {
            request.Proposal.Should().BeNull();
            return request.AnswerFrom([altar]);
        });
        script.QueueChoice(candidates =>
        {
            candidates.Should().Contain(first);
            return [first];
        });
        script.QueueChoice(candidates =>
        {
            candidates.Should().NotContain(first).And.Contain(second);
            return [second];
        });

        (await game.CastAsync(game.Alice, spell, target)).Should().BeTrue();
        await game.ResolveAsync();

        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
        kept.Zone.Should().Be(ZoneType.Battlefield);
        target.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task ACreatureCanTapForManaBeforeBeingSacrificedForMana()
    {
        using var game = new TestGame();
        var altar = game.Place(game.Alice, "Phyrexian Altar");
        var elf = game.Place(game.Alice, "Llanowar Elves");
        var context = PaymentContext.For(game.Alice);
        var total = TotalCost.OfMana(ManaCost.Parse("{B}{G}"), ManaSpendContext.None);

        var plan = Payment.PlanFrom(total, context, [altar, elf]);

        plan.Activations.Select(use => use.Source).Should().Equal(elf.Ref, altar.Ref);
        (await Payment.ExecuteAsync(total, plan, context, game.Context())).Paid.Should().BeTrue();
        elf.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task AltarCannotSacrificeTheOnlyCreatureForBothItsManaAndTheSpellsCost()
    {
        using var game = new TestGame();
        var altar = game.Place(game.Alice, "Phyrexian Altar");
        var first = game.Place(game.Alice, "Grizzly Bears");
        var spell = game.Place(game.Alice, "Village Rites", ZoneType.Hand);

        (await game.CastAsync(game.Alice, spell)).Should().BeFalse();
        first.Zone.Should().Be(ZoneType.Battlefield);

        var second = game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueManaFrom(altar);
        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void ACreatureReservedForConvokeIsNotAnAltarsSacrifice()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Phyrexian Altar");
        var creature = game.Place(game.Alice, "Grizzly Bears");
        var total = TotalCost.OfMana(ManaCost.Parse("{W}"), ManaSpendContext.None.Withholding([creature]));

        Payment.IsPayable(total, PaymentContext.For(game.Alice)).Should().BeFalse();

        game.Place(game.Alice, "Grizzly Bears");
        Payment.IsPayable(total, PaymentContext.For(game.Alice)).Should().BeTrue();
    }

    [Fact]
    public async Task ConvokeAndTheAltarMustUseDifferentCreatures()
    {
        using var game = new TestGame();
        var altar = game.Place(game.Alice, "Phyrexian Altar");
        var left = game.Place(game.Alice, "Plains");
        var right = game.Place(game.Alice, "Plains");
        var first = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var spell = game.Place(game.Alice, "Conclave Tribunal", ZoneType.Hand);

        (await game.CastAsync(game.Alice, spell)).Should().BeFalse();
        first.IsTapped.Should().BeFalse();
        first.Zone.Should().Be(ZoneType.Battlefield);

        var second = game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueChoice(_ => [first]);
        game.Script(game.Alice).QueueManaFrom(left, right, altar);
        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        first.IsTapped.Should().BeTrue();
        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void NeutralFilterRevisitsArePruned()
    {
        using var game = new TestGame();
        var filter = game.Place(game.Alice, new Artifact("Mana converter", ""));
        foreach (var color in new[] { "G", "R" })
        {
            filter.AddAbility(new ManaAbility(filter, game.Alice, ManaCost.Parse(color),
                () => true, ManaAbilityCosts.PayMana(ManaCost.Parse("{1}")), tapsAsCost: false));
        }
        game.AddMana(game.Alice, "G");

        Offers(game, "{U}").Should().BeFalse();
        game.Alice.ManaPool.Green.Should().Be(1);
        ManaPaymentResolver.LastSearchStates.Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public void AReplenishingFilterBoundsXWithoutLimitingAFixedCost()
    {
        using var game = new TestGame();
        var filter = game.Place(game.Alice, new Artifact("Mana converter", ""));
        filter.AddAbility(new ManaAbility(filter, game.Alice, ManaCost.Parse("{G}{G}"),
            () => true, ManaAbilityCosts.PayMana(ManaCost.Parse("{1}")), tapsAsCost: false));
        game.AddMana(game.Alice, "G");
        var available = new ManaAvailability(PaymentContext.For(game.Alice));

        available.Potential.Should().Be(256);
        available.CanPayWithAnySource(ManaCost.Parse("{257}"), ManaSpendContext.None).Should().BeTrue();
        game.Alice.ManaPool.Green.Should().Be(1);
    }

    [Fact]
    public async Task OneCardCannotBeDiscardedForTwoManaActivations()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, new Artifact("Discard for mana", ""));
        foreach (var color in new[] { "U", "B" })
        {
            var cost = new DiscardACardCost();
            source.AddAbility(new ManaAbility(source, game.Alice, ManaCost.Parse(color),
                ManaRead.Cost(() => cost.CanPay(game.Alice)), ManaAbilityCosts.Pays(cost), tapsAsCost: false));
        }
        var first = game.Place(game.Alice, "Forest", ZoneType.Hand);
        Offers(game, "{U}{B}").Should().BeFalse();

        var second = game.Place(game.Alice, "Forest", ZoneType.Hand);
        var available = new ManaAvailability(PaymentContext.For(game.Alice));
        // Potential is an upper bound across modes. The exact check spends each card once.
        available.Potential.Should().BeInRange(2, 4);
        available.CanPayWithAnySource(ManaCost.Parse("{3}"), ManaSpendContext.None).Should().BeFalse();
        var costToPay = TotalCost.OfMana(ManaCost.Parse("{U}{B}"), ManaSpendContext.None);
        var context = PaymentContext.For(game.Alice);
        Payment.Propose(costToPay, context).Should().BeNull();
        var plan = Payment.PlanFrom(costToPay, context, [source]);
        (await Payment.ExecuteAsync(costToPay, plan, context, game.Context())).Paid.Should().BeTrue();
        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Theory]
    [InlineData(5503)]
    [InlineData(5512)]
    public void SmallBoardsAgreeWithExhaustiveActivationSequences(int seed)
    {
        var random = new System.Random(seed);
        string[] colors = ["U", "B", "G"];
        for (var sample = 0; sample < 36; sample++)
        {
            using var game = new TestGame();
            var altars = random.Next(3);
            var counters = random.Next(3);
            var bodies = random.Next(3);
            var islets = random.Next(3);
            var life = random.Next(1, 3);
            var elves = random.Next(2) != 0;
            var wall = random.Next(2) != 0;
            var spell = Enumerable.Range(0, random.Next(1, 5)).Select(_ => colors[random.Next(colors.Length)]).ToArray();
            game.Alice.SetLifeTotal(life);
            for (var i = 0; i < altars; i++) game.Place(game.Alice, "Phyrexian Altar");
            for (var i = 0; i < bodies; i++) game.Place(game.Alice, "Grizzly Bears");
            for (var i = 0; i < islets; i++) game.Place(game.Alice, "Fiery Islet");
            if (counters > 0)
                ((Permanent)game.Place(game.Alice, "Pentad Prism")).Counters.Add(CounterType.Charge, counters);
            if (elves) game.Place(game.Alice, "Llanowar Elves");
            if (wall) game.Place(game.Alice, "Wall of Roots");

            var target = spell.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
            var budget = new Dictionary<string, int> { ["U"] = 0, ["B"] = 0, ["G"] = 0 };
            var expected = Try(counters, bodies, islets, life, elves, elves, wall, wall);
            Offers(game, string.Concat(spell)).Should().Be(expected, $"seed {seed}, sample {sample}");

            bool Try(int charge, int bears, int isletsLeft, int lifeLeft,
                bool elfExists, bool elfCanTap, bool wallExists, bool wallCanActivate)
            {
                if (target.All(p => budget[p.Key] >= p.Value)) return true;
                foreach (var color in colors)
                {
                    if (budget[color] >= target.GetValueOrDefault(color)) continue;
                    budget[color]++;
                    var pays =
                        (charge > 0 && Try(charge - 1, bears, isletsLeft, lifeLeft, elfExists, elfCanTap, wallExists, wallCanActivate))
                        || (color == "U" && isletsLeft > 0 && lifeLeft > 0
                            && Try(charge, bears, isletsLeft - 1, lifeLeft - 1, elfExists, elfCanTap, wallExists, wallCanActivate))
                        || (color == "G" && elfExists && elfCanTap
                            && Try(charge, bears, isletsLeft, lifeLeft, true, false, wallExists, wallCanActivate))
                        || (color == "G" && wallExists && wallCanActivate
                            && Try(charge, bears, isletsLeft, lifeLeft, elfExists, elfCanTap, true, false))
                        || (altars > 0 && bears > 0
                            && Try(charge, bears - 1, isletsLeft, lifeLeft, elfExists, elfCanTap, wallExists, wallCanActivate))
                        || (altars > 0 && elfExists
                            && Try(charge, bears, isletsLeft, lifeLeft, false, false, wallExists, wallCanActivate))
                        || (altars > 0 && wallExists
                            && Try(charge, bears, isletsLeft, lifeLeft, elfExists, elfCanTap, false, false));
                    budget[color]--;
                    if (pays) return true;
                }
                return false;
            }
        }
    }

    private static bool Offers(TestGame game, string cost) =>
        Payment.IsPayable(
            TotalCost.OfMana(ManaCost.Parse(cost), ManaSpendContext.None),
            PaymentContext.For(game.Alice));
}
