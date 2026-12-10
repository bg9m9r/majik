using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

public sealed class CrossKindCopyInAGameTests
{
    [Fact]
    public async Task ARegisteredReplacementAppliesToTheCopiersController()
    {
        using var game = new TestGame();
        var donor = game.Place(game.Bob, "Winding Constrictor");
        game.Script(game.Alice).QueueFromPile(donor);
        var copy = (Permanent)await game.EnterAsync(game.Alice, "Imposter Mech");
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");

        CountersService.Add(bears, CounterType.PlusOnePlusOne, 1, game.Services.Replacements, game.Services.EventBus);

        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }

    [Fact]
    public async Task CopiedTargetRequestLetsTheCopiersControllerChooseAndConnive()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Lightning Bolt"]), new TestSeat());
        var donor = game.Place(game.Bob, "Mob Lookout");
        var target = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueFromPile(donor);
        game.Script(game.Alice).QueueTargets([target]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await game.EnterAsync(game.Alice, "Imposter Mech");
        await game.ResolveAsync();

        target.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        game.Alice.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Name.Should().Be("Lightning Bolt");
        game.Bob.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    // Rule 707.2, 707.5 — even when the copier is a noncreature artifact, the
    // entering object's own trigger explores with its controller's library.
    [Theory]
    [InlineData("Imposter Mech", "Merfolk Branchwalker", 1)]
    [InlineData("Machine God's Effigy", "Merfolk Branchwalker", 1)]
    [InlineData("Imposter Mech", "Jadelight Ranger", 2)]
    [InlineData("Machine God's Effigy", "Seekers' Squire", 1)]
    [InlineData("Clone", "Merfolk Branchwalker", 1)]
    public async Task CopiedExploreUsesTheEnteringPermanentAndItsController(string copier, string donor, int count)
    {
        using var game = new TestGame(new TestSeat(Deck: ["Lightning Bolt", "Shock"]), new TestSeat());
        var original = (Permanent)game.Place(game.Bob, donor);
        game.Script(game.Alice).QueueFromPile(original);
        var events = game.Record<KeywordActionEvent>();

        var copy = (Permanent)await game.EnterAsync(game.Alice, copier);
        await game.ResolveAsync();

        copy.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.Compute(copy).Name.Should().Be(original.Name);
        events.Should().HaveCount(count).And.OnlyContain(e => e.Action == KeywordActionFamilies.Explore
            && e.Player == game.Alice && e.Objects.Single() == copy);
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(count);
        original.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }

    [Theory]
    [InlineData("Copy Enchantment", "Spirited Companion")]
    [InlineData("Mirrormade", "Spirited Companion")]
    [InlineData("Imposter Mech", "Cloudkin Seer")]
    [InlineData("Imposter Mech", "Wall of Blossoms")]
    [InlineData("Machine God's Effigy", "Llanowar Visionary")]
    [InlineData("Machine God's Effigy", "Wall of Blossoms")]
    [InlineData("Clever Impersonator", "Lembas")]
    [InlineData("Phyrexian Metamorph", "Lembas")]
    public async Task CopiedEntryDrawsForItsController(string copier, string donor)
    {
        using var game = new TestGame(new TestSeat(Deck: ["Island"]), new TestSeat(Deck: ["Forest"]));
        var original = game.Place(game.Bob, donor);
        game.Script(game.Alice).QueueFromPile(original);

        var copy = (Permanent)await game.EnterAsync(game.Alice, copier);
        await game.ResolveAsync();

        copy.Zone.Should().Be(ZoneType.Battlefield);
        copy.GetEffectiveName().Should().Be(donor);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be("Island");
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    [Theory]
    [InlineData("Sculpting Steel", true)]
    [InlineData("Clone", true)]
    [InlineData("Copy Artifact", true)]
    [InlineData("Mirrormade", true)]
    [InlineData("Imposter Mech", false)]
    [InlineData("Machine God's Effigy", false)]
    public async Task FiligreeFamiliarGainsLifeOnEntryAcrossCopyExceptions(string copier, bool creature)
    {
        using var game = new TestGame();
        var donor = game.Place(game.Bob, "Filigree Familiar");
        game.Script(game.Alice).QueueFromPile(donor);

        var copy = (Permanent)await game.EnterAsync(game.Alice, copier);
        await game.ResolveAsync();

        copy.Zone.Should().Be(ZoneType.Battlefield);
        copy.GetEffectiveName().Should().Be("Filigree Familiar");
        copy.IsEffectivelyCreature().Should().Be(creature);
        if (creature) (copy.GetEffectivePower(), copy.GetEffectiveToughness()).Should().Be((2, 2));
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((22, 20));
    }

    [Theory]
    [InlineData("Experiment One")]
    [InlineData("Pelt Collector")]
    public async Task ACreatureCannotHaveGreaterPowerThanItsNoncreatureCopy(string donor)
    {
        using var game = new TestGame();
        var original = game.Place(game.Bob, donor);
        game.Script(game.Alice).QueueFromPile(original);
        var copy = (Permanent)await game.EnterAsync(game.Alice, "Machine God's Effigy");
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();

        copy.IsEffectivelyCreature().Should().BeFalse();
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }

    [Theory]
    [InlineData("Imposter Mech", CardSubtype.Vehicle)]
    [InlineData("Machine God's Effigy", CardSubtype.Food)]
    public async Task ASecondCopyKeepsTheArtifactTypeException(string copier, CardSubtype subtype)
    {
        using var game = new TestGame();
        var gingerbrute = game.Place(game.Bob, "Gingerbrute");
        game.Script(game.Alice).QueueFromPile(gingerbrute);
        var first = (Permanent)await game.EnterAsync(game.Alice, copier);
        game.Script(game.Alice).QueueFromPile(first);
        var second = (Permanent)await game.EnterAsync(game.Alice, "Sculpting Steel");
        await game.ResolveAsync();

        foreach (var copy in new[] { first, second })
        {
            var values = game.Services.Effects.Compute(copy);
            values.Name.Should().Be("Gingerbrute");
            values.Types.Should().BeEquivalentTo([CardType.Artifact]);
            values.Subtypes.Should().BeEquivalentTo([subtype]);
        }
    }

    [Fact]
    public async Task CloneCanCopyAnAnimatedArtifactButDoesNotCopyTheAnimation()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Island"]), new TestSeat());
        game.SetTurn(game.Alice);
        var tezzeret = (Permanent)game.Place(game.Alice, "Tezzeret, Agent of Bolas");
        var lembas = (Permanent)game.Place(game.Bob, "Lembas");
        var animate = tezzeret.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -1);
        game.Script(game.Alice).QueueTargets([lembas]);
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateLoyaltyAbility(animate, []))).Should().BeTrue();
        await game.ResolveAsync();
        lembas.IsEffectivelyCreature().Should().BeTrue();

        game.Script(game.Alice).QueueFromPile(lembas);
        var clone = (Permanent)await game.EnterAsync(game.Alice, "Clone");
        await game.ResolveAsync();

        // Rule 707.2 excludes the type and P/T changes from Tezzeret's ability.
        clone.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.Compute(clone).Types.Should().BeEquivalentTo([CardType.Artifact]);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be("Island");
    }

    [Fact]
    public async Task MirageMirrorCanLoseTheCreatureTypeAndAbilitiesOfAnEarlierCopy()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Forest"]), new TestSeat());
        game.SetTurn(game.Alice);
        var mirror = (Permanent)game.Place(game.Alice, "Mirage Mirror");
        var experiment = game.Place(game.Alice, "Experiment One");
        var mindStone = game.Place(game.Alice, "Mind Stone");
        var saheeli = (Permanent)game.Place(game.Alice, "Saheeli, Sublime Artificer");

        async Task Copy(Card original)
        {
            var minusTwo = saheeli.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2);
            game.Script(game.Alice).QueueTargets([mirror]);
            game.Script(game.Alice).QueueTargets([original]);
            (await game.ActAsync(game.Alice, new PriorityAction.ActivateLoyaltyAbility(minusTwo, []))).Should().BeTrue();
            await game.ResolveAsync();
        }

        await Copy(experiment);
        mirror.IsEffectivelyCreature().Should().BeTrue();
        (mirror.GetEffectivePower(), mirror.GetEffectiveToughness()).Should().Be((1, 1));
        await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        // Rule 702.100a. Evolve compares the entering creature with the Mirror's current P/T.
        mirror.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        (mirror.GetEffectivePower(), mirror.GetEffectiveToughness()).Should().Be((2, 2));
        // Felidar Guardian returns Saheeli as a new permanent (Rule 400.7).
        game.Script(game.Alice).QueueTargets([saheeli]);
        game.Script(game.Alice).QueueYesNo(true);
        await game.EnterAsync(game.Alice, "Felidar Guardian");
        await game.ResolveAsync();
        await Copy(mindStone);

        mirror.GetEffectiveName().Should().Be("Mind Stone");
        mirror.IsEffectivelyCreature().Should().BeFalse();
        game.AddMana(game.Alice, "1");
        var draw = mirror.EffectiveAbilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        (await game.ActivateAsync(game.Alice, draw)).Should().BeTrue();
        await game.ResolveAsync();
        mirror.Zone.Should().Be(ZoneType.Graveyard);
        mindStone.Zone.Should().Be(ZoneType.Battlefield);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be("Forest");
    }
}
