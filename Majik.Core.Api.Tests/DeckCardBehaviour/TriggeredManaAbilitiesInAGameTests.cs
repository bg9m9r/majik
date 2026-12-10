using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Bot;
using ManaCost = Majik.Core.ValueObjects.ManaCost;
using Majik.Core.Cards;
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

    [Theory]
    [InlineData("Badgermole Cub")]
    [InlineData("Fertile Ground")]
    [InlineData("Mirari's Wake")]
    [InlineData("Overabundance")]
    [InlineData("Overgrowth")]
    [InlineData("Roxanne, Starfall Savant")]
    [InlineData("Utopia Sprawl")]
    public void InventoryBindingsUseTheImmediateManaAbility(string name)
    {
        using var game = new TestGame();
        var card = game.Game.CreateCard(game.Alice, name);
        card.Abilities.OfType<TriggeredManaAbility>().Should().ContainSingle();
        card.Abilities.OfType<TriggeredAbility>().Where(t => t is not TriggeredManaAbility)
            .Select(t => t.Condition).OfType<EventTriggerCondition<Majik.Core.Events.ManaAbilityActivatedEvent>>()
            .Should().BeEmpty();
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
