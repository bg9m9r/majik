using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #3705 — the pool the engine synthesizes from a target description when a
/// request ships none (CR 115.1, 601.2c). Each rule is checked both ways: what
/// the words exclude is not offered, and what they allow is.
/// </summary>
public class SynthesizedTargetPoolTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly Majik.Core.Stack.Stack _stack = new();

    private GameContext Ctx() =>
        new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private T OnBattlefield<T>(Player p, T card) where T : Card
    {
        card.SetOwner(p);
        card.SetController(p);
        card.SetZone(ZoneType.Battlefield);
        p.Zones.Battlefield.AddCard(card);
        return card;
    }

    private T InGraveyard<T>(Player p, T card) where T : Card
    {
        card.SetOwner(p);
        card.SetController(p);
        card.SetZone(ZoneType.Graveyard);
        p.Zones.Graveyard.AddCard(card);
        return card;
    }

    private IReadOnlyList<object> Pool(string description) =>
        TargetCandidateService.GatherCandidates(description, Ctx(), _alice);

    // --- cards in a graveyard (the battlefield targetability check is not theirs)

    [Fact]
    public void CreatureCardWithManaValue_FromYourGraveyard_OffersOnlyYourMatchingCreatureCards()
    {
        var bears = InGraveyard(_alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var wurm = InGraveyard(_alice, new Creature("Craw Wurm", "{4}{G}{G}", 6, 4));
        var bolt = InGraveyard(_alice, new Instant("Lightning Bolt", "{R}"));
        var theirs = InGraveyard(_bob, new Creature("Centaur Courser", "{2}{G}", 3, 3));

        var pool = Pool("target creature card with mana value 3 or less from your graveyard");

        pool.Should().Equal(new object[] { bears }, "a creature card in a graveyard is a legal target (CR 115.1)");
        pool.Should().NotContain(new object[] { wurm, bolt, theirs });
    }

    [Fact]
    public void CreatureCardInAGraveyard_OffersEveryGraveyardsCreatureCards()
    {
        var mine = InGraveyard(_alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var theirs = InGraveyard(_bob, new Creature("Centaur Courser", "{2}{G}", 3, 3));

        Pool("target creature card in a graveyard").Should().BeEquivalentTo(new object[] { mine, theirs });
    }

    [Fact]
    public void LegendaryCreatureCard_OffersOnlyLegendaryOnes()
    {
        var legend = InGraveyard(_alice, new Creature("Griselbrand", "{4}{B}{B}{B}{B}", 7, 7,
            supertypes: new[] { CardSupertype.Legendary }));
        var plain = InGraveyard(_alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        Pool("target legendary creature card from your graveyard").Should().Equal(legend);
        Pool("target legendary creature card from your graveyard").Should().NotContain(plain);
    }

    // --- "you control" counts only when it qualifies the target

    [Fact]
    public void YouControl_InALaterClause_DoesNotRestrictTheTarget()
    {
        var mine = OnBattlefield(_alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var theirs = OnBattlefield(_bob, new Creature("Centaur Courser", "{2}{G}", 3, 3));

        Pool("target creature with mana value less than or equal to the number of lands you control")
            .Should().BeEquivalentTo(new object[] { mine, theirs }, "'lands you control' qualifies the lands");
    }

    [Fact]
    public void YouControl_OnTheTarget_RestrictsIt()
    {
        var mine = OnBattlefield(_alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var theirs = OnBattlefield(_bob, new Creature("Centaur Courser", "{2}{G}", 3, 3));

        Pool("target creature you control").Should().Equal(mine);
        Pool("target creature an opponent controls").Should().Equal(theirs);
        Pool("target creature or enchantment an opponent controls").Should().Equal(theirs);
    }

    // --- colour, type, supertype and subtype words

    [Fact]
    public void Nonblack_ExcludesBlackCreatures_AndKeepsTheRest()
    {
        var confidant = OnBattlefield(_bob, new Creature("Dark Confidant", "{1}{B}", 2, 1));
        var bears = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        var pool = Pool("target nonblack creature");

        pool.Should().Equal(bears);
        pool.Should().NotContain(confidant);
        TargetCandidateService.BuildLegalityPredicate("target nonblack creature")!(confidant)
            .Should().BeFalse("CR 608.2b — the rider still holds as the spell resolves");
        TargetCandidateService.BuildLegalityPredicate("target nonblack creature")!(bears).Should().BeTrue();
    }

    [Fact]
    public void ColourWords_RequireTheColour()
    {
        var black = OnBattlefield(_bob, new Creature("Dark Confidant", "{1}{B}", 2, 1));
        var red = OnBattlefield(_bob, new Creature("Goblin Guide", "{R}", 2, 2));
        var green = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        Pool("target black or red permanent").Should().BeEquivalentTo(new object[] { black, red });
        Pool("target black or red permanent").Should().NotContain(green);
    }

    [Fact]
    public void MonocoloredAndNonartifact_Filter()
    {
        var mono = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var gold = OnBattlefield(_bob, new Creature("Tarmogoyf Hybrid", "{B}{G}", 2, 2));
        var ornithopter = new Creature("Ornithopter", "{0}", 0, 2);
        ornithopter.AddCardType(CardType.Artifact);
        var robot = OnBattlefield(_bob, ornithopter);

        Pool("target monocolored creature").Should().Equal(mono);
        Pool("target nonartifact creature").Should().BeEquivalentTo(new object[] { mono, gold });
        Pool("target nonartifact creature").Should().NotContain(robot);
    }

    [Fact]
    public void NonSubtypeAndNonlegendary_Filter()
    {
        var vampire = OnBattlefield(_bob, new Creature("Vampire Nighthawk", "{1}{B}{B}", 2, 3,
            subtypes: new[] { CardSubtype.Vampire }));
        var legend = OnBattlefield(_bob, new Creature("Thalia", "{1}{W}", 2, 1,
            supertypes: new[] { CardSupertype.Legendary }));
        var bears = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        Pool("target non-vampire, non-werewolf, non-zombie creature").Should().BeEquivalentTo(new object[] { legend, bears });
        Pool("target nonlegendary creature").Should().BeEquivalentTo(new object[] { vampire, bears });
    }

    // --- type lists

    [Fact]
    public void ArtifactCreatureOrPlaneswalker_OffersAllThreeTypes_AndNothingElse()
    {
        var stone = OnBattlefield(_bob, new Artifact("Mind Stone", "{2}"));
        var bears = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var walker = OnBattlefield(_bob, new Planeswalker("Test Walker", "{3}{W}", 4));
        var land = OnBattlefield(_bob, new Land("Forest"));
        var aura = OnBattlefield(_bob, new Enchantment("Test Enchantment", "{1}{W}"));

        TargetCandidateService.Classify("target artifact, creature, or planeswalker")
            .Should().Be(TargetCategory.PermanentTypes);
        var pool = Pool("target artifact, creature, or planeswalker");
        pool.Should().BeEquivalentTo(new object[] { stone, bears, walker });
        pool.Should().NotContain(new object[] { land, aura });
        TargetCandidateService.BuildLegalityPredicate("target artifact, creature, or planeswalker")!(land).Should().BeFalse();
    }

    [Fact]
    public void ArtifactOrCreature_OffersANoncreatureArtifact()
    {
        var stone = OnBattlefield(_bob, new Artifact("Mind Stone", "{2}"));
        var bears = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        Pool("target artifact or creature").Should().BeEquivalentTo(new object[] { stone, bears });
    }

    [Theory]
    [InlineData("target creature or planeswalker", TargetCategory.CreatureOrPlaneswalker)]
    [InlineData("target artifact or enchantment", TargetCategory.ArtifactOrEnchantment)]
    [InlineData("target instant or sorcery spell", TargetCategory.Spell)]
    [InlineData("target artifact or creature card in your graveyard", TargetCategory.GraveyardCard)]
    [InlineData("one or two targets", TargetCategory.AnyTarget)]
    [InlineData("each of three targets", TargetCategory.AnyTarget)]
    [InlineData("up to two target creatures", TargetCategory.Creature)]
    public void Classify_KeepsTheOtherCategories(string description, TargetCategory expected)
    {
        TargetCandidateService.Classify(description).Should().Be(expected);
    }

    [Fact]
    public void OneOrTwoTargets_OffersCreaturesPlaneswalkersAndPlayers()
    {
        var bears = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var stone = OnBattlefield(_bob, new Artifact("Mind Stone", "{2}"));

        var pool = Pool("one or two targets");
        pool.Should().Contain(new object[] { bears, _alice, _bob });
        pool.Should().NotContain(stone);
        TargetCandidateService.IsLegalChoice(_bob, "one or two targets", _alice).Should().BeTrue();
    }

    // --- a choice outside the pool is rejected, one inside accepted

    [Fact]
    public async Task ScriptedPick_OfABlackCreature_ForNonblack_IsRejected_AndAGreenOneAccepted()
    {
        var confidant = OnBattlefield(_bob, new Creature("Dark Confidant", "{1}{B}", 2, 1));
        var bears = OnBattlefield(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var request = new TargetRequest("target nonblack creature", 1, 1, Array.Empty<object>());

        var bad = new ScriptedAgent();
        bad.QueueTargets(new object[] { confidant });
        var reject = () => TargetCollection.CollectAsync(new[] { request }, null, Ctx(), bad, throwOnInsufficient: true);
        await reject.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Dark Confidant is not a legal target*");

        var good = new ScriptedAgent();
        good.QueueTargets(new object[] { bears });
        var chosen = await TargetCollection.CollectAsync(new[] { request }, null, Ctx(), good, throwOnInsufficient: true);
        chosen.Should().ContainSingle().Which.Should().Equal(bears);
    }
}
