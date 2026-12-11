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
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using ManaColor = Majik.Core.ValueObjects.ManaColor;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class TriggeredManaAbilitiesInAGameTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task FloatTwoManaFromATappedPrismBeforeCasting()
    {
        var table = LiveTable.Create(new(Battlefield: ["Pentad Prism"], Hand: ["Mind Stone"]), new());
        var prism = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Pentad Prism");
        var stone = table.In(table.Alice, ZoneType.Hand, "Mind Stone");
        var resolved = false;
        await table.RunAsync(table.InMain(() =>
        {
            prism.Tap();
            prism.Counters.Add(Majik.Core.Counters.CounterType.Charge, 2);
            return new PassPriorityCommand();
        }, () => new ActivateManaAbilityCommand(prism.InstanceId, "U"),
            () => new ActivateManaAbilityCommand(prism.InstanceId, "B"),
            () => { table.Alice.ManaPool.Total.Should().Be(2); return LiveTable.Cast(stone); },
            () => { resolved = stone.Zone == ZoneType.Battlefield; return null; }));
        table.Problems.Should().BeEmpty();
        resolved.Should().BeTrue();
    }

    [Fact]
    public async Task FloatTwoManaFromChannelBeforeCasting()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Forest"], Hand: ["Channel", "Mind Stone"]), new());
        var channel = table.In(table.Alice, ZoneType.Hand, "Channel");
        var stone = table.In(table.Alice, ZoneType.Hand, "Mind Stone");
        var resolved = false;
        GameCommand Activate() => new ActivateManaAbilityCommand(table.Alice.ManaPaymentPermissions.Single().InstanceId, "C");
        await table.RunAsync(table.InMain(() => LiveTable.Cast(channel), Activate, Activate,
            () => { table.Alice.ManaPool.Total.Should().Be(2); return LiveTable.Cast(stone); },
            () => { resolved = stone.Zone == ZoneType.Battlefield; return null; }));
        table.Problems.Should().BeEmpty();
        resolved.Should().BeTrue();
    }

    [Fact]
    public async Task FalseDawnWhitePaysTwilightMiresActivation()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var mire = (Permanent)game.Place(payer, "Twilight Mire");
        var spell = game.Place(payer, "White Knight", ZoneType.Hand);
        game.Services.Replacements.Register(new ReplaceColoredMana(payer, ManaColor.White));
        game.AddMana(payer, "W");
        var context = new PaymentContext(payer, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.ForCast(spell, payer, game.Game.Players);
        var request = new PaymentRequest(cost, context, spell);
        request.Proposal.Should().NotBeNull();
        mire.IsTapped.Should().BeFalse();
        payer.ManaPool.White.Should().Be(1);
        (await Payment.ExecuteAsync(cost, request.Proposal!, context, game.Context())).Paid.Should().BeTrue();
        mire.IsTapped.Should().BeTrue();
        payer.ManaPool.IsEmpty.Should().BeTrue();
    }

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
    [Trait("Category", "Benchmark")]
    public void MixedBoardSevenCardOffer()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.SetTurn(alice);
        for (var i = 0; i < 4; i++)
        {
            var forest = (Permanent)game.Place(alice, "Forest");
            ((Permanent)game.Enter(alice, "Fertile Ground")).AttachTo(forest);
            if (i < 2) ((Permanent)game.Enter(alice, "Utopia Sprawl")).AttachTo(forest);
        }
        foreach (var source in new[] { "Twilight Mire", "Fire-Lit Thicket", "Azorius Signet", "Dimir Signet", "Rakdos Signet" })
            game.Place(alice, source);
        foreach (var name in new[] { "Kitchen Finks", "Porcelain Legionnaire", "Esper Charm", "Leatherback Baloth",
                     "Matter Reshaper", "Runeclaw Bear", "Mind Stone" })
            game.Place(alice, name, ZoneType.Hand);
        var view = game.Context();
        int Offers() => OfferedPriorityActions.For(view).OfType<PriorityAction.CastSpell>().Count();
        Offers().Should().Be(7);
        if (!Benchmark.Enabled) return;
        var samples = new List<double>();
        Benchmark.Within(TimeSpan.FromMilliseconds(100), () =>
        {
            for (var i = 0; i < 50; i++) Offers().Should().Be(7);
        }, elapsed => samples.Add(elapsed.TotalMilliseconds / 50));
        output.WriteLine($"Median offer: {samples.Order().ElementAt(samples.Count / 2):F3} ms");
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

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public async Task EsperCharmPaysThroughSignets(bool botPays, bool chain, bool reverse)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.SetTurn(alice);
        var sources = new List<Card>();
        if (chain)
        {
            sources.Add(game.Place(alice, reverse ? "Dimir Signet" : "Azorius Signet"));
            sources.Add(game.Place(alice, reverse ? "Azorius Signet" : "Dimir Signet"));
        }
        else
        {
            sources.Add(game.Place(alice, "Forest"));
            game.Enter(alice, "Fertile Ground");
            game.Enter(alice, "Utopia Sprawl");
            sources.Add(game.Place(alice, "Dimir Signet"));
        }
        var spell = game.Place(alice, "Esper Charm", ZoneType.Hand);
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("WUB")], alice, ManaSpendContext.ForProspectiveCast(spell, alice));
        if (chain)
        {
            Payment.IsPayable(cost, context).Should().BeFalse("neither Signet can start the chain");
            game.AddMana(alice, "C");
        }
        var view = game.Context();
        OfferedPriorityActions.For(view).OfType<PriorityAction.CastSpell>().Should().Contain(c => c.Card == spell);
        var request = new PaymentRequest(cost, context, spell);
        PaymentAnswer answer;
        if (botPays)
        {
            var bot = new BotPlayerAgent(alice, new BotConfig("generic", PrioritySearchEnabled: false));
            answer = await bot.ChoosePaymentAsync(view, request);
        }
        else
        {
            var remote = new RemoteAgent(alice, id => sources.Find(c => c.InstanceId == id));
            var pending = remote.ChoosePaymentAsync(view, request);
            request.Options.Sources.Select(o => o.Source).Should().BeEquivalentTo(sources);
            remote.Submit(new ChooseManaCommand(sources.Select(c => c.InstanceId).ToArray()) { PlayerId = alice.Id });
            answer = await pending;
        }
        answer.IsCancelled.Should().BeFalse();
        (await Payment.ExecuteAsync(cost, answer.Plan ?? request.Proposal!, context, view)).Paid.Should().BeTrue();
        sources.Cast<Permanent>().Should().OnlyContain(p => p.IsTapped);
        alice.ManaPool.Total.Should().Be(chain ? 0 : 1);
        alice.ManaPool.Green.Should().Be(chain ? 0 : 1);
    }

    [Fact]
    public async Task HybridFilterFeedsSignetButCreatureOnlySeedCannotStartIt()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var ziggurat = game.Place(alice, "Ancient Ziggurat");
        var signet = game.Place(alice, "Azorius Signet");
        var mire = game.Place(alice, "Twilight Mire");
        var ability = ziggurat.Abilities.OfType<IManaAbility>().First(a => a.ManaGenerated.Green == 1);
        await game.ActAsync(alice, new PriorityAction.ActivateManaAbility(ziggurat, ability));
        var spell = game.Place(alice, "Esper Charm", ZoneType.Hand);
        var context = new PaymentContext(alice, game.Services.Effects, game.Services.EventBus);
        var cost = TotalCost.Of([new ManaCostCost("WUB")], alice, ManaSpendContext.ForProspectiveCast(spell, alice));
        Payment.IsPayable(cost, context).Should().BeFalse();
        new PaymentRequest(cost, context, spell).Options.Sources.Should().BeEmpty();
        game.AddMana(alice, "G");
        var request = new PaymentRequest(cost, context, spell);
        request.Options.Sources.Select(o => o.Source).Should().BeEquivalentTo([mire, signet]);
        (await Payment.ExecuteAsync(cost, request.Proposal!, context, game.Context())).Paid.Should().BeTrue();
        alice.ManaPool.Units.Should().ContainSingle().Which.Source.Should().Be(ziggurat.Ref);
    }

    [Theory]
    [InlineData("Forest", "G", 2)]
    [InlineData("Island", "U", 1)]
    [DeckValidation.Validates("Caged Sun", 3)]
    public async Task CagedSunAddsOnlyItsChosenColor(string land, string mana, int total)
    {
        var table = LiveTable.Create(new(Battlefield: [land, "Caged Sun"]), new());
        int? observed = null;
        await table.RunAsync(table.InMain(() =>
        {
            var sun = (Card)table.In(table.Alice, ZoneType.Battlefield, "Caged Sun");
            ColorChoice.Of(sun)!.Choose(Majik.Core.ValueObjects.ManaColor.Green);
            return new ActivateManaAbilityCommand(table.In(table.Alice, ZoneType.Battlefield, land).InstanceId, mana);
        }, () => { observed = table.Alice.ManaPool.Total; return null; }));
        table.Problems.Should().BeEmpty();
        observed.Should().Be(total);
    }

    [Fact]
    [DeckValidation.Validates("False Dawn", 1)]
    [DeckValidation.Validates("False Dawn", 2)]
    public async Task FalseDawnResolvesThroughTheFacadeAndRecolorsTheNextForest()
    {
        var table = LiveTable.Create(new(Battlefield: ["Plains", "Wastes", "Forest"], Hand: ["False Dawn"]), new());
        var forest = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Forest");
        var dawn = table.In(table.Alice, ZoneType.Hand, "False Dawn");
        var white = 0;
        table.ManaAnswer = _ => new ChooseManaCommand(new[] { "Plains", "Wastes" }
            .Select(n => table.In(table.Alice, ZoneType.Battlefield, n).InstanceId).ToArray());
        await table.RunAsync(table.InMain(() => LiveTable.Cast(dawn), () =>
        {
            dawn.Zone.Should().Be(ZoneType.Graveyard);
            table.Alice.Zones.Hand.Count.Should().Be(1);
            return new ActivateManaAbilityCommand(forest.InstanceId, "G");
        }, () => { white = table.Alice.ManaPool.White; return null; }));
        table.Problems.Should().BeEmpty();
        white.Should().Be(1);
    }

    [Fact]
    [DeckValidation.Validates("Caged Sun", 1)]
    [DeckValidation.Validates("Caged Sun", 2)]
    public async Task CastingCagedSunChoosesAColorAndBoostsCreaturesOfThatColor()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Forest", "Forest", "Forest", "Forest", "Forest", "Grizzly Bears"],
            Hand: ["Caged Sun"]), new(Battlefield: ["Grizzly Bears"]));
        table.PreferNames.Add("Green");
        table.Observe = p =>
        {
            if (p.ModeOptions?.FirstOrDefault(o => o.Text.Equals("Green", StringComparison.OrdinalIgnoreCase)) is { } green)
                table.ModeAnswer = green.Index;
        };
        var sun = (Card)table.In(table.Alice, ZoneType.Hand, "Caged Sun");
        var mine = (Creature)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var theirs = (Creature)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        await table.RunAsync(table.InMain(() => LiveTable.Cast(sun), () =>
        {
            ColorChoice.Of(sun)!.Chosen.Should().Be(ManaColor.Green);
            mine.GetEffectivePower().Should().Be(3);
            mine.GetEffectiveToughness().Should().Be(3);
            theirs.GetEffectivePower().Should().Be(2);
            return null;
        }));
        table.Problems.Should().BeEmpty();
    }

    private static void LandSun(LiveTable table, Permanent? sun = null, ManaColor color = ManaColor.Green)
    {
        sun ??= (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Caged Sun");
        ColorChoice.Of(sun)!.Choose(color);
        // Layer 4 and 7b of March of the Machines, then Ashaya's additional land type.
        var layers = table.Facade.ContinuousEffects;
        layers.Register(TypeEffects.AddType(sun, CardType.Creature));
        layers.Register(PtEffects.AnimatedBasePt(sun, 6, 6, untilEndOfTurn: false));
        layers.Register(TypeEffects.AddType(sun, CardType.Land));
        CurrentTypes.HasType(sun, CardType.Land).Should().BeTrue();
    }

    [Theory]
    [InlineData(false, 2, false)]
    [InlineData(false, 4, false)]
    [InlineData(true, 2, false)]
    [InlineData(false, 5, true)]
    public async Task FalseDawnsGiveCagedSunARepeatableExitAndPayForBaloth(bool auto, int greens, bool reader)
    {
        var table = LiveTable.Create(new(Battlefield: reader ? ["Forest", "Caged Sun", "Omnath, Locus of Mana"] : ["Forest", "Caged Sun"], Hand: ["Leatherback Baloth"]), new());
        if (reader) Omnath(table);
        LandSun(table);
        // Two resolved False Dawns. Sleight of Mind changed the second spell's white to green.
        table.Facade.Replacements.Register(new ReplaceColoredMana(table.Alice, ManaColor.White));
        table.Facade.Replacements.Register(new ReplaceColoredMana(table.Alice, ManaColor.Green));
        var orders = 0;
        var reached = false;
        table.Observe = prompt =>
        {
            if (prompt.ModeOptions is not { Count: > 0 } options || !options.Any(o => o.Text.Contains("then"))) return;
            var desired = ++orders <= greens ? "{G}" : "{W}";
            table.ModeAnswer = options.Single(o => o.Text.EndsWith(desired, StringComparison.Ordinal)).Index;
        };
        GameCommand Cast() => LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Leatherback Baloth"));
        await table.RunAsync(table.InMain(() =>
        {
            if (auto)
            {
                var spell = table.In(table.Alice, ZoneType.Hand, "Leatherback Baloth");
                var context = new PaymentContext(table.Alice, table.Facade.ContinuousEffects);
                var cost = TotalCost.ForCast(spell, table.Alice, table.Facade.Seats);
                var request = new PaymentRequest(cost, context, spell);
                request.Options.Sources.Should().ContainSingle().Which.Source.Name.Should().Be("Forest");
                request.Proposal.Should().NotBeNull();
                var proposal = request.Proposal!;
                proposal.Units.Select(u => u.Color).Should().BeEquivalentTo([ManaColor.Green, ManaColor.Green, ManaColor.White]);
                proposal.Activations.Single().Choices.Should().HaveCount(3);
                table.Alice.ManaPool.IsEmpty.Should().BeTrue();
            }
            return auto ? Cast() : new ActivateManaAbilityCommand(
                table.In(table.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G");
        }, () =>
        {
            if (auto) return null;
            table.Alice.ManaPool.Green.Should().Be(greens);
            table.Alice.ManaPool.White.Should().Be(1);
            return Cast();
        }, () => { reached = table.In(table.Alice, ZoneType.Battlefield, "Leatherback Baloth") != null; return null; }));
        table.Problems.Should().BeEmpty();
        reached.Should().BeTrue();
        orders.Should().Be(auto ? 0 : greens + 1);
    }

    [Theory]
    [InlineData(2, false, false)]
    [InlineData(3, false, false)]
    [InlineData(2, true, false)]
    [InlineData(2, true, true)]
    [ExpectsContainedFault] // The existing loop safety net also reports its trip to host diagnostics.
    public async Task MandatoryManaLoopDrawsForEverySeatOnlyOnCommit(int seatCount, bool secondSun, bool differentColor)
    {
        var alice = new Seat(Battlefield: secondSun ? ["Forest", "Caged Sun", "Caged Sun"] : ["Forest", "Caged Sun"]);
        var table = seatCount == 2 ? LiveTable.Create(alice, new()) : LiveTable.Create(alice, new(), new());
        using var diagnostics = EngineDiagnostics.Collect();
        var reasons = new List<string>();
        using var sub = table.Facade.Subscribe(e =>
        {
            if (e.Type == nameof(LoopSafetyNetTrippedEvent)) reasons.Add(e.Payload.GetProperty("message").GetString()!);
        });
        await table.RunAsync(table.InMain(() =>
        {
            var suns = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Caged Sun").ToList();
            LandSun(table, suns[0]);
            if (suns.Count > 1) LandSun(table, suns[1], differentColor ? ManaColor.Blue : ManaColor.Green);
            var forest = (Card)table.In(table.Alice, ZoneType.Battlefield, "Forest");
            return new ActivateManaAbilityCommand(forest.InstanceId, "G");
        }));

        table.Problems.Should().BeEmpty();
        var result = await table.Facade.FullGameTask!;
        result.Winner.Should().BeNull();
        result.Standing.Rows.Should().HaveCount(seatCount).And.OnlyContain(r => r.Place == 1 && r.Left == LeaveReason.Draw);
        foreach (var seat in table.Facade.Seats)
            table.Facade.GetStateFor(seat.Id)!.Standing!.Rows.Should().HaveCount(seatCount)
                .And.OnlyContain(r => r.Place == 1 && r.Left == "Draw");
        var reason = reasons.Should().ContainSingle().Which;
        reason.Should().Match("*mana*draw*104.4b*");
        diagnostics.Faults.Should().ContainSingle().Which.Exception.Should().BeOfType<LoopSafetyNetException>()
            .Which.Message.Should().Be(reason);
    }

    private static void Omnath(LiveTable table)
    {
        // The pool card lacks a factory. Use its printed +1/+1 per unspent green in layer 7c.
        var reader = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Omnath, Locus of Mana");
        table.Facade.ContinuousEffects.Register(PtEffects.ForEach(reader,
            Majik.Core.Layers.Quantity.Unspent(ManaColor.Green), 1, 1));
    }

    private sealed class LandWhilePowerHolds(Permanent sun, Creature omnath, int limit) : ContinuousEffect
    {
        public override Layer Layer => Layer.Type;
        public override bool AppliesTo(Creature c) => AppliesTo((Permanent)c);
        public override bool AppliesTo(Permanent p) => p == sun && omnath.GetEffectivePower() <= limit;
        public override void Apply(CreatureCharacteristics c) => c.Types.Add(CardType.Land);
        public override void Apply(PermanentCharacteristics p) => p.Types.Add(CardType.Land);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(300)]
    [InlineData(1500)]
    public async Task OmnathPowerDurationEndsTheSunChain(int moreGreen)
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Caged Sun", "Omnath, Locus of Mana"]), new());
        var sun = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Caged Sun");
        var omnath = (Creature)table.In(table.Alice, ZoneType.Battlefield, "Omnath, Locus of Mana");
        ColorChoice.Of(sun)!.Choose(ManaColor.Green);
        Omnath(table);
        int? greenAtPriority = null;
        await table.RunAsync(table.InMain(() =>
        {
            table.Facade.ContinuousEffects.Register(new LandWhilePowerHolds(sun, omnath,
                omnath.GetEffectivePower() + moreGreen));
            return new ActivateManaAbilityCommand(table.In(table.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G");
        }, () => { greenAtPriority = table.Alice.ManaPool.Green; return null; }));
        greenAtPriority.Should().Be(moreGreen + 1);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [ExpectsContainedFault]
    public async Task DeterministicSunWithOmnathStillDraws(int seats)
    {
        var alice = new Seat(Battlefield: ["Forest", "Caged Sun", "Omnath, Locus of Mana"]);
        var table = seats == 2 ? LiveTable.Create(alice, new()) : LiveTable.Create(alice, new(), new());
        LandSun(table);
        Omnath(table);
        await table.RunAsync(table.InMain(() => new ActivateManaAbilityCommand(
            table.In(table.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G")));
        var result = await table.Facade.FullGameTask!;
        table.Alice.ManaPool.Green.Should().BeGreaterThanOrEqualTo(1000);
        result.Standing.Rows.Should().HaveCount(seats).And.OnlyContain(r => r.Left == LeaveReason.Draw);
    }

    [Fact]
    public async Task AChangingManaThresholdEndsTheChainAndTheFloatingPoolPays()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Caged Sun", "Omnath, Locus of Mana"],
            Hand: ["Leatherback Baloth"]), new());
        var sun = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Caged Sun");
        ColorChoice.Of(sun)!.Choose(ManaColor.Green);
        Omnath(table);
        // The land-grant duration lapses at seven green. The last Sun event then comes from an artifact.
        LandBelow(table, sun, ManaColor.Green, 7);
        var baloth = table.In(table.Alice, ZoneType.Hand, "Leatherback Baloth");
        await table.RunAsync(table.InMain(() => new ActivateManaAbilityCommand(
            table.In(table.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G"), () =>
        {
            table.Alice.ManaPool.Green.Should().Be(7);
            return LiveTable.Cast(baloth);
        }, () => { baloth.Zone.Should().Be(ZoneType.Battlefield); return null; }));
        table.Problems.Should().BeEmpty();
    }

    private static void LandBelow(LiveTable table, Permanent sun, ManaColor color, int threshold)
    {
        var below = Majik.Core.Targeting.ObjectFilter.UnspentBelow(color, threshold);
        table.Facade.ContinuousEffects.Register(new DefinedStaticEffect(
            Majik.Core.Layers.ContinuousEffectDef.Of(Majik.Core.Targeting.Selector.SourceMatching(below),
                new Majik.Core.Layers.LayerPart.Type(Majik.Core.Layers.TypeChange.Add(types: [CardType.Land]))),
            Layer.Type, sun));
    }

    [Fact]
    public async Task AHumanKeepsChoosingEvenWhenBothColorsCurrentlyRecur()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Caged Sun", "Caged Sun"]), new());
        var suns = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Caged Sun").ToArray();
        LandSun(table, suns[0]);
        ColorChoice.Of(suns[1])!.Choose(ManaColor.White);
        LandBelow(table, suns[1], ManaColor.White, 5);
        table.Facade.Replacements.Register(new ReplaceColoredMana(table.Alice, ManaColor.White));
        table.Facade.Replacements.Register(new ReplaceColoredMana(table.Alice, ManaColor.Green));
        int orders = 0;
        table.Observe = p =>
        {
            if (p.ModeOptions is not { } options || !options.Any(o => o.Text.Contains("then"))) return;
            var color = ++orders <= 4 ? "{G}" : "{W}";
            table.ModeAnswer = options.Single(o => o.Text.EndsWith(color, StringComparison.Ordinal)).Index;
        };
        await table.RunAsync(table.InMain(() => new ActivateManaAbilityCommand(
            table.In(table.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G"), () =>
        {
            table.Alice.ManaPool.Green.Should().Be(4);
            table.Alice.ManaPool.White.Should().Be(5);
            return null;
        }));
        table.Problems.Should().BeEmpty();
        orders.Should().Be(9);
    }

    [Fact]
    public async Task BothSunsTriggeredByGreenResolveTheirOwnWhiteExit()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Caged Sun", "Caged Sun"]), new());
        foreach (var sun in table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Caged Sun"))
            LandSun(table, sun);
        table.Facade.Replacements.Register(new ReplaceColoredMana(table.Alice, ManaColor.White));
        table.Facade.Replacements.Register(new ReplaceColoredMana(table.Alice, ManaColor.Green));
        int orders = 0;
        table.Observe = p =>
        {
            if (p.ModeOptions is not { } options || !options.Any(o => o.Text.Contains("then"))) return;
            var color = ++orders == 1 ? "{G}" : "{W}";
            table.ModeAnswer = options.Single(o => o.Text.EndsWith(color, StringComparison.Ordinal)).Index;
        };
        await table.RunAsync(table.InMain(() => new ActivateManaAbilityCommand(
            table.In(table.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G"), () =>
        {
            table.Alice.ManaPool.Green.Should().Be(1);
            table.Alice.ManaPool.White.Should().Be(2);
            return null;
        }));
        table.Problems.Should().BeEmpty();
        orders.Should().Be(3);
    }

    [Fact]
    public async Task ProjectingALoopingForestLeavesOtherManaAvailable()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Island", "Caged Sun"], Hand: ["Opt"]), new());
        int? blue = null;
        await table.RunAsync(table.InMain(() =>
        {
            LandSun(table);
            var forest = (Card)table.In(table.Alice, ZoneType.Battlefield, "Forest");
            var ability = forest.Abilities.OfType<IManaAbility>().Single();
            TriggeredMana.MaximumTotal(ability).Should().Be(0);
            ProjectedManaAbility.For(ability, null).Should().BeEmpty();
            return new ActivateManaAbilityCommand(table.In(table.Alice, ZoneType.Battlefield, "Island").InstanceId, "U");
        }, () => { blue = table.Alice.ManaPool.Blue; return null; }));

        table.Problems.Should().BeEmpty();
        blue.Should().Be(1);
        table.Facade.Seats.Should().OnlyContain(p => !p.HasLost);
    }

    [Fact]
    public async Task BalothAutoPaysFromBonusManaBesideAMandatoryLandLoop()
    {
        var table = LiveTable.Create(new(Battlefield: ["Forest", "Caged Sun", "Badgermole Cub", "Llanowar Elves", "Elvish Mystic"],
            Hand: ["Leatherback Baloth"]), new());
        LandSun(table);
        var forest = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Forest");
        var baloth = table.In(table.Alice, ZoneType.Hand, "Leatherback Baloth");
        var cast = false;
        await table.RunAsync(table.InMain(() =>
        {
            table.Alice.ManaPool.IsEmpty.Should().BeTrue();
            forest.IsTapped.Should().BeFalse();
            return LiveTable.Cast(baloth);
        }, () =>
        {
            cast = baloth.Zone == ZoneType.Battlefield;
            forest.IsTapped.Should().BeFalse();
            return null;
        }));
        table.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnplannedBotLeavesARepeatedManaEvent(bool noKnownExit)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var forest = (Permanent)game.Place(payer, "Forest");
        var sun = (Permanent)game.Place(payer, "Caged Sun");
        ColorChoice.Of(sun)!.Choose(ManaColor.Green);
        game.Services.Effects.Register(TypeEffects.AddType(sun, CardType.Land));
        game.Services.Replacements.Register(new ReplaceColoredMana(payer, ManaColor.White));
        game.Services.Replacements.Register(new ReplaceColoredMana(payer, ManaColor.Green));
        if (noKnownExit)
        {
            var second = (Permanent)game.Place(payer, "Caged Sun");
            ColorChoice.Of(second)!.Choose(ManaColor.White);
            game.Services.Effects.Register(TypeEffects.AddType(second, CardType.Land));
            var omnath = (Permanent)game.Place(payer, "Omnath, Locus of Mana");
            game.Services.Effects.Register(PtEffects.ForEach(omnath, Majik.Core.Layers.Quantity.Unspent(ManaColor.Green), 1, 1));
        }
        var asked = 0;
        game.Services.Replacements.OrderChooser = (_, orders) =>
        {
            ++asked;
            return orders.ToList().FindIndex(o => o.EndsWith("{G}", StringComparison.Ordinal));
        };
        var ability = forest.Abilities.OfType<IManaAbility>().Single();
        (await game.ActAsync(payer, new PriorityAction.ActivateManaAbility(forest, ability))).Should().BeTrue();
        if (noKnownExit)
        {
            payer.HasLost.Should().BeTrue();
            game.Game.Standing.Rows.Single(r => r.Player == payer).Left.Should().Be(LeaveReason.Conceded);
            return;
        }
        asked.Should().Be(3);
        payer.ManaPool.Green.Should().Be(3);
        payer.ManaPool.White.Should().Be(1);
    }

    [Theory]
    [InlineData(4240)]
    [InlineData(5510)]
    public async Task GeneratedBoardsAgreeOnOffersAndExecutablePayments(int seed)
    {
        var random = new System.Random(seed);
        string[] permanents = ["Forest", "Plains", "Island", "Llanowar Elves", "Dimir Signet", "Azorius Signet",
            "Twilight Mire", "Ancient Ziggurat"];
        string[] spells = ["Esper Charm", "Kitchen Finks", "Porcelain Legionnaire", "Runeclaw Bear", "Mind Stone",
            "Leatherback Baloth", "Matter Reshaper"];
        for (var sample = 0; sample < 32; sample++)
        {
            var board = Enumerable.Range(0, random.Next(1, 4)).Select(_ => permanents[random.Next(permanents.Length)]).ToArray();
            var auras = Enumerable.Range(0, random.Next(3)).Select(_ => random.Next(2) == 0 ? "Fertile Ground" : "Utopia Sprawl").ToArray();
            var floating = random.Next(2) == 1;
            var name = spells[random.Next(spells.Length)];

            PaymentRequest Arrange(TestGame game)
            {
                game.SetTurn(game.Alice);
                game.Place(game.Alice, "Forest");
                foreach (var aura in auras) game.Enter(game.Alice, aura);
                foreach (var card in board) game.Place(game.Alice, card);
                if (floating) game.AddMana(game.Alice, "C");
                var spell = game.Place(game.Alice, name, ZoneType.Hand);
                var cost = TotalCost.Of([new ManaCostCost(spell.ManaCost)], game.Alice,
                    ManaSpendContext.ForProspectiveCast(spell, game.Alice));
                return new PaymentRequest(cost, new PaymentContext(game.Alice, game.Services.Effects, game.Services.EventBus), spell);
            }

            using var game = new TestGame();
            var request = Arrange(game);
            var offers = OfferedPriorityActions.For(game.Context()).OfType<PriorityAction.CastSpell>();
            var offered = offers.Any(c => c.Card == request.Source);
            var listed = request.Options.Sources.ToArray();
            var witnessed = new HashSet<int>();
            foreach (var split in request.Mana.PhyrexianSplits())
            for (var mask = 1; mask < 1 << listed.Length; mask++)
            {
                var indices = Enumerable.Range(0, listed.Length).Where(i => (mask & (1 << i)) != 0).ToArray();
                if (request.CheckSources(indices.Select(i => listed[i].Source).ToArray(), split) != null) continue;
                using var manualGame = new TestGame();
                var manual = Arrange(manualGame);
                var selected = indices.Select(i => manual.Options.Sources[i].Source).ToArray();
                var plan = manual.PlanFrom(selected, split);
                (await Payment.ExecuteAsync(manual.Cost, plan, manual.Context, manualGame.Context())).Paid
                    .Should().BeTrue($"seed {seed}, sample {sample}, {name}, mask {mask}");
                witnessed.UnionWith(indices);
            }
            witnessed.Count.Should().Be(listed.Length, $"each listed source has a paying selection, seed {seed}, sample {sample}");
            if (!offered) continue;
            request.Proposal.Should().NotBeNull($"seed {seed}, sample {sample}, {name}");
            listed.Select(o => ((Card)o.Source).Ref).Should().Contain(request.Proposal!.Activations.Select(a => a.Source),
                $"each source in the proposal is also available manually, seed {seed}, sample {sample}");
            var bot = new BotPlayerAgent(game.Alice, new BotConfig("generic", PrioritySearchEnabled: false));
            var answer = await bot.ChoosePaymentAsync(game.Context(), request);
            answer.IsCancelled.Should().BeFalse($"seed {seed}, sample {sample}, {name}");
            (await Payment.ExecuteAsync(request.Cost, answer.Plan ?? request.Proposal!, request.Context, game.Context())).Paid
                .Should().BeTrue($"seed {seed}, sample {sample}, {name}");
        }
    }

    [Fact]
    public async Task TriggeredManaFeedsTwoActivationsOfOneRefractor()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var forest = (Permanent)game.Place(alice, "Forest");
        ((Permanent)game.Enter(alice, "Overgrowth")).AttachTo(forest);
        game.Place(alice, "Forest");
        var filter = game.Place(alice, "Energy Refractor");
        var total = TotalCost.OfMana(ManaCost.Parse("{U}{B}"), ManaSpendContext.None);
        var context = PaymentContext.For(alice);

        Payment.IsPayable(total, context).Should().BeTrue();
        var plan = Payment.Propose(total, context);

        plan.Should().NotBeNull();
        plan!.Activations.Count(use => use.Source == filter.Ref).Should().Be(2);
        (await Payment.ExecuteAsync(total, plan, context, game.Context())).Paid.Should().BeTrue();
        alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task BotChoosesXFromRepeatedPrismActivations()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        game.SetTurn(alice);
        var prism = (Permanent)game.Place(alice, "Pentad Prism");
        prism.Counters.Add(Majik.Core.Counters.CounterType.Charge, 4);
        var ballista = (Permanent)game.Place(alice, "Walking Ballista", ZoneType.Hand);
        var bot = new BotPlayerAgent(alice, new BotConfig("generic", PrioritySearchEnabled: false));
        game.SetAgent(alice, bot);
        PriorityLegalActions.PotentialMana(alice, game.Services.Effects).Should().Be(4);
        (await bot.ChooseXAsync(game.Context(), ballista)).Should().Be(2);

        (await game.CastAsync(alice, ballista)).Should().BeTrue();
        game.SetAgent(alice, game.Script(alice));
        await game.ResolveAsync();

        ballista.Zone.Should().Be(ZoneType.Battlefield);
        ballista.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(2);
        prism.Counters.Count(Majik.Core.Counters.CounterType.Charge).Should().Be(0);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Channel", 1)]
    public async Task ChannelPermissionPaysRepeatedlyAndCapsAtTheLifeAvailable()
    {
        using var game = new TestGame(format: Majik.Core.Rules.GameFormat.Vintage);
        var alice = game.Alice;
        game.SetTurn(alice);
        alice.SetLifeTotal(4);
        var channel = game.Place(alice, "Channel", ZoneType.Hand);
        channel.ManaCost.Should().Be("{G}{G}");
        channel.HasType(Majik.Core.Cards.Types.CardType.Sorcery).Should().BeTrue();
        var spell = game.Place(alice, "Matter Reshaper", ZoneType.Hand);
        game.AddMana(alice, "GG");

        new Majik.Core.Game.Offering.OfferDryRun(game.Context(), game.Services.Effects).WhyNotCast(channel, null, null).Should().BeNull();
        (await game.CastAsync(alice, channel)).Should().BeTrue();
        await game.ResolveAsync();

        var permission = alice.ManaPaymentPermissions.Should().ContainSingle().Subject;
        game.Game.TryGet(permission.Ref).Should().BeSameAs(permission);
        var clone = Majik.Core.Simulation.GameStateCloner.Clone([alice, game.Bob]);
        var copiedPermission = clone.Players[0].ManaPaymentPermissions.Should().ContainSingle().Subject;
        copiedPermission.Ref.Should().Be(permission.Ref);
        copiedPermission.Abilities.OfType<IManaAbility>().Should().ContainSingle().Which.Controller.Should().BeSameAs(clone.Players[0]);

        var context = PaymentContext.For(alice);
        var colors = ManaSpendContext.ForProspectiveCast(spell, alice);
        Payment.IsPayable(TotalCost.OfMana(ManaCost.Parse("{5}"), colors), context).Should().BeFalse();
        alice.LifeTotal.Should().Be(4);
        (await game.CastAsync(alice, spell)).Should().BeTrue();
        await game.ResolveAsync();

        spell.Zone.Should().Be(ZoneType.Battlefield);
        alice.LifeTotal.Should().Be(1);
        alice.ManaPool.IsEmpty.Should().BeTrue();

        await game.PlayOnAsync(alice, turn: 1, lastTurn: 1);
        game.Game.TryGet(permission.Ref).Should().BeNull();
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
