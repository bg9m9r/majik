using FluentAssertions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Api.BotReplay;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Bot;
using ManaCost = Majik.Core.ValueObjects.ManaCost;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class TriggeredManaAbilitiesInAGameTests
{
    [Theory]
    [InlineData("Utopia Sprawl")]
    [InlineData("Fertile Ground")]
    [InlineData("Overgrowth")]
    public async Task EnchantedForest_CanPayForLeatherbackBaloth(string name)
    {
        using var game = new TestGame();
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Enter(game.Alice, name);
        aura.AttachedTo.Should().BeSameAs(forest);
        var other = (Permanent)game.Place(game.Alice, "Forest");
        forest.IsTapped.Should().BeFalse();
        other.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();

        var baloth = game.Place(game.Alice, "Leatherback Baloth", ZoneType.Hand);
        (await game.CastAsync(game.Alice, baloth)).Should().BeTrue();
        game.Services.Stack.GetAll().Should().ContainSingle();
        await game.ResolveAsync();
        baloth.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sprawl_ResolvesImmediatelyForTheLandsController(bool opponentOwnsAura)
    {
        using var game = new TestGame(carol: new());
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Enter(opponentOwnsAura ? game.Bob : game.Alice, "Utopia Sprawl");
        aura.AttachedTo.Should().BeSameAs(forest);

        var ability = forest.Abilities.OfType<IManaAbility>().Single();
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(forest, ability)))
            .Should().BeTrue();

        game.Alice.ManaPool.Green.Should().Be(2);
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
        game.Carol.ManaPool.IsEmpty.Should().BeTrue();
        game.Services.Triggers.PendingCount.Should().Be(0);
        game.Services.Stack.GetAll().Should().BeEmpty();
    }

    [Fact]
    public async Task OrdinaryTapTriggerWaitsAndTheManaAbilityCannotBeQueued()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Forest");
        var aura = game.Enter(game.Alice, "Overgrowth");
        game.Enter(game.Bob, "Manabarbs");

        var manaTrigger = aura.Abilities.OfType<TriggeredManaAbility>().Single();
        Action queue = () => game.Services.Triggers.EnqueuePending(manaTrigger);
        queue.Should().Throw<InvalidOperationException>().WithMessage("*605.4a*");

        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            land, land.Abilities.OfType<IManaAbility>().Single()));
        game.Alice.ManaPool.Green.Should().Be(3);
        game.Services.Triggers.PendingCount.Should().Be(1);
        game.Services.Stack.GetAll().Should().BeEmpty();
        game.Alice.LifeTotal.Should().Be(20);
        await game.ResolveAsync();
        game.Alice.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task ForestsZeroManaActivationDoesNotTriggerOvergrowthOrManabarbs()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Forest");
        game.Enter(game.Alice, "Overgrowth");
        game.Enter(game.Bob, "Manabarbs");
        var empty = new ManaAbility(land, game.Alice, ManaCost.Zero);
        land.AddAbility(empty);

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, empty))).Should().BeTrue();
        land.IsTapped.Should().BeTrue();
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    [Fact]
    public async Task FertileGroundLetsTheLandsControllerChooseEvenWhenAnOpponentControlsIt()
    {
        using var game = new TestGame(carol: new());
        var land = (Permanent)game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Enter(game.Bob, "Fertile Ground");
        aura.AttachedTo.Should().BeSameAs(land);
        game.Script(game.Alice).QueueMode(2); // {U}

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            land, land.Abilities.OfType<IManaAbility>().Single()))).Should().BeTrue();

        game.Alice.ManaPool.Green.Should().Be(1);
        game.Alice.ManaPool.Blue.Should().Be(1);
        game.Alice.ManaPool.Units.Single(u => u.Source == aura.Ref).Color
            .Should().Be(Majik.Core.ValueObjects.ManaColor.Blue);
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualPaymentKeepsItsChosenSurplus(bool replay)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var forest = game.Place(alice, "Forest");
        var aura = game.Enter(game.Bob, "Fertile Ground");
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("{G}")], alice, ManaSpendContext.None);
        var request = new PaymentRequest(cost, context, null);
        var agent = new RemoteAgent(alice, id => id == forest.InstanceId ? forest : null);
        var view = game.Context();
        var pending = agent.ChoosePaymentAsync(view, request);
        var prompt = agent.PendingPayload!.ManaPayment!;
        var blue = prompt.Units!.Single(u => u.Mana == "{U}");
        var option = prompt.Abilities!.Single(a => a.UnitKeys.Contains(blue.Key));
        var green = prompt.Units!.Single(u => u.SourceId == forest.InstanceId);
        agent.Submit(new ChooseManaCommand([], Plan: new PaymentPlanDto(
            [new ManaAbilityUseDto(option.PermanentId, option.Ability)],
            [new UnitAssignmentDto(green.Key, "{G}")], null)) { PlayerId = alice.Id });
        var answer = await pending;
        if (replay)
        {
            var json = JsonSerializer.Serialize(BotDecisionCodec.EncodePayment(answer));
            answer = BotDecisionCodec.DecodePayment(JsonSerializer.Deserialize<BotDecisionPayload>(json)!, view, request);
        }

        var receipt = await Payment.ExecuteAsync(cost, answer.Plan!, context, view);
        receipt.Paid.Should().BeTrue();
        var remaining = alice.ManaPool.Units.Should().ContainSingle().Subject;
        remaining.Source.Should().Be(aura.Ref);
        remaining.Color.Should().Be(Majik.Core.ValueObjects.ManaColor.Blue);
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task RecordedOutputBeforeCompactionKeepsEachAurasColor()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var forest = game.Place(alice, "Forest");
        var first = game.Enter(game.Bob, "Fertile Ground");
        var second = game.Enter(game.Bob, "Fertile Ground");
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("G")], alice, ManaSpendContext.None);
        var request = new PaymentRequest(cost, context, null);

        // Old recordings number the full product in G,W,U,B,R order.
        // Index 10 chose U from the first Aura and G from the second.
        var use = ManaAbilityUse.Of(forest, 0) with { Output = 10 };
        var plan = request.PlanWith([use]);
        (await Payment.ExecuteAsync(cost, plan, context, game.Context())).Paid.Should().BeTrue();
        alice.ManaPool.Units.Should().ContainSingle(u => u.Source == ((Card)first).Ref && u.Color == Majik.Core.ValueObjects.ManaColor.Blue);
        alice.ManaPool.Units.Should().ContainSingle(u => u.Source == ((Card)second).Ref && u.Color == Majik.Core.ValueObjects.ManaColor.Green);
    }

    [Fact]
    public void ColoredBonusesCannotOfferMatterReshaperOnTheBotsMainPhase()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.SetTurn(alice);
        game.Place(alice, "Forest");
        game.Enter(game.Bob, "Fertile Ground");
        game.Enter(game.Bob, "Fertile Ground");
        var reshaper = game.Place(alice, "Matter Reshaper", ZoneType.Hand);
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("{2}{C}")], alice, ManaSpendContext.None);

        using var budget = ManaPaymentResolver.WithSearchBudget(3);
        OfferedPriorityActions.For(game.Context()).OfType<PriorityAction.CastSpell>()
            .Should().NotContain(c => c.Card == reshaper);
        Payment.IsPayable(cost, context).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoFertileGroundsPayTwoBlueWithOneForest(bool botPays)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var forest = (Permanent)game.Place(alice, "Forest");
        game.Enter(game.Bob, "Fertile Ground");
        game.Enter(game.Bob, "Fertile Ground");
        var ballista = game.Place(alice, "Walking Ballista", ZoneType.Hand);
        var bot = new BotPlayerAgent(alice, new BotConfig("generic", PrioritySearchEnabled: false));
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("{U}{U}")], alice, ManaSpendContext.None);
        var view = game.Context();
        using var budget = ManaPaymentResolver.WithSearchBudget(3);
        PriorityLegalActions.PotentialMana(alice, game.Services.Effects).Should().Be(3);
        (await bot.ChooseXAsync(view, ballista)).Should().Be(1);

        var request = new PaymentRequest(cost, context, null);
        PaymentAnswer answer;
        if (botPays)
        {
            answer = await bot.ChoosePaymentAsync(view, request);
            answer.IsCancelled.Should().BeFalse();
            request.Proposal.Should().NotBeNull();
        }
        else
        {
            var agent = new RemoteAgent(alice, id => id == forest.InstanceId ? forest : null);
            var pending = agent.ChoosePaymentAsync(view, request);
            var prompt = agent.PendingPayload!.ManaPayment!;
            var blueKeys = prompt.Units!.Where(u => u.Mana == "{U}").Select(u => u.Key).ToHashSet();
            var option = prompt.Abilities!.Should().ContainSingle(a => a.UnitKeys.Count(blueKeys.Contains) == 2).Subject;
            var assignments = option.UnitKeys.Where(blueKeys.Contains).Select(k => new UnitAssignmentDto(k, "{U}")).ToArray();
            agent.Submit(new ChooseManaCommand([], Plan: new PaymentPlanDto(
                [new ManaAbilityUseDto(option.PermanentId, option.Ability)], assignments, null)) { PlayerId = alice.Id });
            answer = await pending;
            answer.Plan.Should().NotBeNull();
        }

        var receipt = await Payment.ExecuteAsync(cost, answer.Plan ?? request.Proposal!, context, view);
        receipt.Paid.Should().BeTrue();
        forest.IsTapped.Should().BeTrue();
        alice.ManaPool.Units.Should().ContainSingle().Which.Source.Should().Be(forest.Ref);
        alice.ManaPool.Green.Should().Be(1);
    }

    [Fact]
    public void EveryIndividuallyPayableSignetIsListedForManualPayment()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var signets = Enumerable.Range(0, 9).Select(_ => game.Place(alice, "Azorius Signet")).ToList();
        game.AddMana(alice, "C");
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("WU")], alice, ManaSpendContext.None);
        var request = new PaymentRequest(cost, context, null);

        request.Options.Sources.Select(o => o.Source).Should().BeEquivalentTo(signets);
    }

    [Fact]
    public async Task FilterLandCanPayWithTheLastDistributionOfFiveBonuses()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var mire = (Permanent)game.Place(alice, "Twilight Mire");
        for (var i = 0; i < 5; i++) game.Enter(game.Bob, "Fertile Ground");
        game.AddMana(alice, "B");
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("GGRRRRR")], alice, ManaSpendContext.None);
        var request = new PaymentRequest(cost, context, null);

        // Each of the Mire's four abilities has 126 color distributions
        // for five identical bonuses, with one concrete witness for each.
        request.Abilities.Count.Should().Be(4 * 126);
        Payment.IsPayable(cost, context).Should().BeTrue();
        var plan = request.Proposal;
        plan.Should().NotBeNull();
        (await Payment.ExecuteAsync(cost, plan!, context, game.Context())).Paid.Should().BeTrue();
        mire.IsTapped.Should().BeTrue();
        alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Market Festival", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Market Festival", 2)]
    public async Task MarketFestivalOffersMixedOutputToTheLandsController()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Place(game.Bob, "Market Festival", ZoneType.Hand);
        game.SetTurn(game.Bob);
        game.AddMana(game.Bob, "{3}{G}");
        (await game.CastAsync(game.Bob, aura, land)).Should().BeTrue();
        await game.ResolveAsync();
        aura.AttachedTo.Should().BeSameAs(land);
        game.SetTurn(game.Alice);
        game.Script(game.Alice).QueueMode(2); // G, W, U, B, R; the third pair is {U}{G}.

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            land, land.Abilities.OfType<IManaAbility>().Single()))).Should().BeTrue();

        game.Alice.ManaPool.Green.Should().Be(2);
        game.Alice.ManaPool.Blue.Should().Be(1);
        game.Alice.ManaPool.Units.Count(u => u.Source == aura.Ref).Should().Be(2);
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    [Theory]
    [InlineData("Island", 1, 1)]
    [InlineData("Snow-Covered Island", 0, 0)]
    [InlineData("Snow-Covered Island", 2, 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snowfall", 2)]
    public async Task SnowfallBonusIsOptionalAndPaysOnlyCumulativeUpkeep(string name, int choice, int bonus)
    {
        using var game = new TestGame(format: Majik.Core.Rules.GameFormat.Legacy);
        var land = (Permanent)game.Place(game.Alice, name);
        var snowfall = game.Enter(game.Bob, "Snowfall");
        game.Script(game.Alice).QueueMode(choice);

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            land, land.Abilities.OfType<IManaAbility>().Single()))).Should().BeTrue();

        game.Alice.SpendablePool(ManaSpendContext.None).Blue.Should().Be(1);
        game.Alice.SpendablePool(ManaSpendContext.ForCumulativeUpkeep).Blue.Should().Be(1 + bonus);
        game.Alice.ManaPool.Units.Count(u => u.Source == snowfall.Ref).Should().Be(bonus);
        game.Services.Triggers.PendingCount.Should().Be(0);
        if (bonus == 0) return;

        var context = new PaymentContext(game.Alice, game.Services.Effects, game.Services.EventBus);
        var parts = new[] { new ManaCostCost("{U}{U}") };
        Payment.PayFromPool(TotalCost.Of(parts, game.Alice, ManaSpendContext.None), context).Paid.Should().BeFalse();
        Payment.PayFromPool(TotalCost.Of(parts, game.Alice, ManaSpendContext.ForCumulativeUpkeep), context)
            .Paid.Should().BeTrue();
    }

    [Fact]
    public async Task RestrictedManaCanProduceAnUnrestrictedBonusThatPaysForANoncreature()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Ancient Ziggurat");
        var aura = (Permanent)game.Enter(game.Bob, "Overgrowth");
        aura.AttachedTo.Should().BeSameAs(land);
        var spell = game.Place(game.Alice, "Giant Growth", ZoneType.Hand);
        var creature = game.Place(game.Alice, "Runeclaw Bear");

        (await game.CastAsync(game.Alice, spell, creature)).Should().BeTrue();
        land.IsTapped.Should().BeTrue();
        game.Alice.ManaPool.Units.Should().ContainSingle(u => u.Source == land.Ref && u.Restriction != null);
        game.Alice.ManaPool.Units.Should().ContainSingle(u => u.Source == aura.Ref && u.Restriction == null);
    }

    [Fact]
    public async Task BotChoosesAndPaysTheLargerXWithTheManaBonus()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.Place(alice, "Forest");
        game.Enter(alice, "Overgrowth");
        game.Place(alice, "Forest");
        var bot = new BotPlayerAgent(alice, new BotConfig("generic", PrioritySearchEnabled: false));
        game.SetAgent(alice, bot);
        var spell = game.Place(alice, "Walking Ballista", ZoneType.Hand);
        Majik.Core.Api.PriorityLegalActions.PotentialMana(alice, game.Services.Effects).Should().Be(4);
        new ManaPaymentResolver(game.Services.Effects).CanAutoPay(alice, ManaCost.Parse("{4}")).Should().BeTrue();
        (await bot.ChooseXAsync(game.Context(), spell)).Should().Be(2);
        var log = new Majik.Core.Decisions.DecisionLog();
        log.Attach(game.Game);

        (await game.CastAsync(alice, spell)).Should().BeTrue();
        log.Entries.Single(e => e.Decision.Context.Reason == Majik.Core.Decisions.DecisionReason.X)
            .Answer.Should().Be(2);
        game.SetAgent(alice, game.Script(alice));
        await game.ResolveAsync();
        spell.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)spell).Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(2);
        alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Overabundance", 1)]
    public async Task ReversingAPaymentTakesBackOverabundancesManaDamageAndTriggers(bool reverse)
    {
        using var game = new TestGame(format: Majik.Core.Rules.GameFormat.Legacy);
        var alice = game.Alice;
        var land = (Permanent)game.Place(alice, "Forest");
        game.SetTurn(game.Bob);
        var overabundance = game.Place(game.Bob, "Overabundance", ZoneType.Hand);
        game.AddMana(game.Bob, "1RG");
        (await game.CastAsync(game.Bob, overabundance)).Should().BeTrue();
        await game.ResolveAsync();
        overabundance.Zone.Should().Be(ZoneType.Battlefield);
        game.SetTurn(alice);

        game.Enter(game.Bob, "Manabarbs");
        game.Enter(game.Bob, "Exquisite Blood");
        var cost = TotalCost.Of([new ManaCostCost("{G}{G}"), new PayLifeCost(reverse ? 20 : 0)], alice, ManaSpendContext.None);
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var plan = Payment.Propose(cost, context);
        plan.Should().NotBeNull();

        var receipt = await Payment.ExecuteAsync(cost, plan!, context, game.Context());
        receipt.Paid.Should().Be(!reverse);
        receipt.Reversed.Should().Be(reverse);
        land.IsTapped.Should().Be(!reverse);
        alice.ManaPool.IsEmpty.Should().BeTrue();
        alice.LifeTotal.Should().Be(reverse ? 20 : 19);
        alice.WasDealtDamageThisTurn.Should().Be(!reverse);
        game.Services.Triggers.PendingCount.Should().Be(reverse ? 0 : 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WakeAddsExactlyOneTypeOfTheOriginalReplacedProduction(bool sphere)
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Simic Growth Chamber");
        game.Enter(game.Alice, "Overgrowth");
        game.Enter(game.Alice, "Mirari's Wake");
        if (sphere) game.Enter(game.Bob, "Damping Sphere");
        else game.Script(game.Alice).QueueMode(0); // {U} comes before {G} in the offered types.

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            land, land.Abilities.OfType<IManaAbility>().Single()))).Should().BeTrue();

        game.Alice.ManaPool.Green.Should().Be(sphere ? 2 : 3);
        game.Alice.ManaPool.Blue.Should().Be(sphere ? 0 : 2);
        game.Alice.ManaPool.Colorless.Should().Be(sphere ? 2 : 0);
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    [Fact]
    public async Task TappingACreatureForDrumsCostDoesNotTriggerTheCub()
    {
        using var game = new TestGame();
        var cub = (Permanent)game.Place(game.Alice, "Badgermole Cub");
        var drum = (Permanent)game.Place(game.Alice, "Springleaf Drum");
        var ability = drum.Abilities.OfType<IManaAbility>().First();

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(drum, ability))).Should().BeTrue();

        cub.IsTapped.Should().BeTrue();
        drum.IsTapped.Should().BeTrue();
        game.Alice.ManaPool.Total.Should().Be(1);
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    // #4240 inventory. Match the event in the trigger clause, including quoted
    // or temporary triggers. A comma inside a list of land types is allowed.
    private static readonly Regex ManaTrigger = new(
        @"\b[Ww]hen(?:ever)? (?<opponent>an opponent )?(?:[^,.\n]|,(?= [A-Z]))*?"
        + @"(?:\b(?:taps? [^.\n]+?|is tapped) for (?:mana\b|\{[WUBRGC]\})"
        + @"|\b(?:activates? (?:a|an|the) mana ability|mana ability (?:is activated|resolves)|mana is added))(?<effect>[^.\n]*)",
        RegexOptions.CultureInvariant);

    private static readonly Regex AddsMana = new(@"\badds? (?:[^,.\n]*?\bmana\b|(?:an additional )?\{[WUBRGC]\})");

    [Fact]
    public void InventoryBindingsUseTheImmediateManaAbility()
    {
        using var game = new TestGame();
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var ownTap = new ManaAbilityActivatedEvent(forest.Abilities.OfType<IManaAbility>().Single(),
            game.Alice, ManaCost.Parse("{G}"));
        var inventory = new List<string>();
        foreach (var row in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            var faces = row.Faces.Count == 0 ? [new CardEntityFace(row.Name, OracleText: row.OracleText)] : row.Faces;
            var triggers = faces.Select(face => (face.Name, Matches: ManaTrigger.Matches(face.OracleText ?? "")
                .Select(m => (Adds: AddsMana.IsMatch(m.Groups["effect"].Value), Opponent: m.Groups["opponent"].Success))
                .ToArray())).ToArray();
            var manaFaces = triggers.Where(face => face.Matches.Any(m => m.Adds)).ToArray();
            if (manaFaces.Length == 0) continue;
            inventory.AddRange(manaFaces.Select(face => face.Name));

            var card = game.Game.CreateCard(game.Alice, row.Name);
            var ordinary = ((Card)card).AbilitiesOfEveryFace.OfType<TriggeredAbility>().Where(t => t is not TriggeredManaAbility
                && t.Condition.EventType == typeof(ManaAbilityActivatedEvent)).ToArray();
            var printedOrdinary = triggers.SelectMany(face => face.Matches).Where(m => !m.Adds).ToArray();
            ordinary.Length.Should().BeLessThanOrEqualTo(printedOrdinary.Length,
                "{0}'s mana triggers must resolve immediately (CR 605.4a)", row.Name);
            if (printedOrdinary.All(m => m.Opponent))
                ordinary.Should().NotContain(t => t.Condition.Matches(ownTap, t),
                    "only an opponent's mana activation can queue an ordinary trigger for {0}", row.Name);
        }
        inventory.Should().Contain(["Market Festival", "Snowfall", "Forsaken Monument", "Molten Tide", "Sasaya's Essence"]);
        inventory.Should().NotContain(["Manabarbs", "Mana Reflection", "Elemental Resonance", "Pygmy Hippo"]);
    }

    [Fact]
    public async Task ManaFromARitualCanTriggerAManaAbilityAndTheBonusKeepsItsRestriction()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Wastes");
        var restriction = SpendRestriction.CumulativeUpkeepOnly;
        var trigger = new TriggeredManaAbility(source, game.Alice, ManaTriggerEvent.Added,
            static (_, mana) => mana.Source is Card { Name: "Dark Ritual" },
            static (_, _) => [ManaCost.Zero, ManaCost.Parse("{U}{G}")], restriction: restriction);
        source.AddAbility(trigger);
        game.Services.Triggers.RegisterTriggeredAbility(trigger);

        var ritual = game.Place(game.Alice, "Dark Ritual", ZoneType.Hand);
        game.AddMana(game.Alice, "B");
        game.Script(game.Alice).QueueMode(1);

        (await game.CastAsync(game.Alice, ritual)).Should().BeTrue();
        await game.ResolveAsync();

        game.Alice.ManaPool.Black.Should().Be(3);
        game.Alice.ManaPool.Blue.Should().Be(1);
        game.Alice.ManaPool.Green.Should().Be(1);
        game.Alice.SpendablePool(ManaSpendContext.None).Total.Should().Be(3);
        game.Alice.SpendablePool(ManaSpendContext.ForCumulativeUpkeep).Total.Should().Be(5);
        game.Alice.ManaPool.Units.Where(u => u.Source == source.Ref).Should().AllSatisfy(u =>
            u.Restriction.Should().BeSameAs(restriction));
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    [Fact]
    public async Task TheBonusCanFeedAFilterLandsActivationCost()
    {
        using var game = new TestGame();
        var ziggurat = (Permanent)game.Place(game.Alice, "Ancient Ziggurat");
        var filter = (Permanent)game.Place(game.Alice, "Twilight Mire");
        var aura = (Permanent)game.Enter(game.Alice, "Overgrowth");
        aura.AttachedTo.Should().BeSameAs(ziggurat);
        var victim = game.Place(game.Bob, "Runeclaw Bear");
        var spell = game.Place(game.Alice, "Murder", ZoneType.Hand);

        (await game.CastAsync(game.Alice, spell, victim)).Should().BeTrue();

        ziggurat.IsTapped.Should().BeTrue();
        filter.IsTapped.Should().BeTrue();
        var left = game.Alice.ManaPool.Units.Should().ContainSingle().Subject;
        left.Source.Should().Be(ziggurat.Ref);
        left.Restriction.Should().NotBeNull();
    }

    [Fact]
    public async Task CopiedWakeUsesItsCurrentControllerAndSuppression()
    {
        using var game = new TestGame();
        var original = (Permanent)game.Place(game.Bob, "Mirari's Wake");
        var copy = (Permanent)game.Place(game.Alice, "Sol Ring");
        var first = (Permanent)game.Place(game.Alice, "Forest");
        var second = (Permanent)game.Place(game.Alice, "Forest");
        Majik.Core.Effects.CopyEffects.RegisterCopy(game.Services.Effects, copy, original);

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            first, first.Abilities.OfType<IManaAbility>().Single()))).Should().BeTrue();
        game.Alice.ManaPool.Green.Should().Be(2, "only the copy is controlled by Alice");

        game.Services.Triggers.AddSourceSuppression(copy, source => ReferenceEquals(copy, source));
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(
            second, second.Abilities.OfType<IManaAbility>().Single()))).Should().BeTrue();
        game.Alice.ManaPool.Green.Should().Be(3, "the copy was suppressed for the second tap");
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
    }
}
