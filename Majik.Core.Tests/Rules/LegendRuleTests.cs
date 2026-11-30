using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Rules.Sba.Checks;
using Majik.Core.Services;
using Majik.Core.Zones;
using Moq;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// Unit tests for Legend rule state-based action (Rule 704.5k).
/// </summary>
public class LegendRuleTests
{
    private readonly Mock<IEventBus> _eventBusMock;
    private readonly ZoneService _zoneService;
    private readonly StateBasedActions _sba;

    public LegendRuleTests()
    {
        _eventBusMock = new Mock<IEventBus>();
        _zoneService = new ZoneService(_eventBusMock.Object);
        _sba = new StateBasedActions(_eventBusMock.Object, _zoneService);
    }

    [Fact]
    public void CheckLegendRule_TwoLegendaryCreaturesSameName_SendsOneToGraveyard()
    {
        // Arrange
        var player = new Player("Alice", 20);
        var creature1 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        var creature2 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        
        creature1.SetZone(ZoneType.Battlefield);
        creature2.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(creature1, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(creature2, ZoneType.Battlefield, player);

        var players = new List<Player> { player };
        var cards = new List<ICard> { creature1, creature2 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        var onBattlefield = cards.Where(c => c.Zone == ZoneType.Battlefield).ToList();
        var inGraveyard = cards.Where(c => c.Zone == ZoneType.Graveyard).ToList();
        
        onBattlefield.Should().HaveCount(1); // One should remain
        inGraveyard.Should().HaveCount(1); // One should be in graveyard
        _eventBusMock.Verify(x => x.Publish(It.IsAny<StateBasedActionExecutedEvent>()), Times.AtLeastOnce);
    }

    [Fact]
    public void CheckLegendRule_CloneCopiesLegendarySupertype_TriggersLegendRule()
    {
        // CR 707.2 — supertypes are copiable. A non-legendary permanent that
        // becomes a copy of a Legendary source (via CopyCharacteristicsEffect)
        // gains the Legendary supertype and, sharing a name with an existing
        // legend, triggers the legend-rule SBA. Without the copy-supertype fix
        // the second permanent stays non-legendary and no SBA fires.
        var player = new Player("Alice", 20);
        var svc = new ContinuousEffectsService();

        var printedLegend = new Creature("Kaheera", "1G", 3, 2,
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };

        // Printed NON-legendary with another name; it becomes a copy of the
        // legend, so its EFFECTIVE name and supertypes are the legend's
        // (CR 707.2) and the legend rule reads them (#3920).
        var copier = new Creature("Phantasmal Image", "1U", 0, 0) { Owner = player, Controller = player };
        copier.ActiveEffects = svc;
        var legendarySource = new Creature("Kaheera", "1G", 3, 2,
            supertypes: new[] { CardSupertype.Legendary });

        printedLegend.SetZone(ZoneType.Battlefield);
        copier.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(printedLegend, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(copier, ZoneType.Battlefield, player);

        svc.Register(new CopyCharacteristicsEffect(copier, legendarySource));
        copier.HasEffectiveSupertype(CardSupertype.Legendary).Should().BeTrue(
            "the copy effect confers the source's Legendary supertype");

        var players = new List<Player> { player };
        var cards = new List<ICard> { printedLegend, copier };

        _sba.CheckStateBasedActions(players, cards);

        cards.Count(c => c.Zone == ZoneType.Battlefield).Should().Be(1,
            "two same-named legendaries (one via copied supertype) → legend rule keeps one");
        cards.Count(c => c.Zone == ZoneType.Graveyard).Should().Be(1);
    }

    [Fact]
    public void CheckLegendRule_TwoLegendaryCreaturesDifferentNames_NoAction()
    {
        // Arrange
        var player = new Player("Alice", 20);
        var creature1 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1,
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        var creature2 = new Creature("Liliana, Heretical Healer", "1B", 0, 1,
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        
        creature1.SetZone(ZoneType.Battlefield);
        creature2.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(creature1, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(creature2, ZoneType.Battlefield, player);

        var players = new List<Player> { player };
        var cards = new List<ICard> { creature1, creature2 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        cards.All(c => c.Zone == ZoneType.Battlefield).Should().BeTrue();
        _eventBusMock.Verify(x => x.Publish(It.Is<StateBasedActionExecutedEvent>(e => 
            e.ActionDescription.Contains("Legend rule"))), Times.Never);
    }

    [Fact]
    public void CheckLegendRule_TwoLegendaryCreaturesDifferentControllers_NoAction()
    {
        // Arrange
        var player1 = new Player("Alice", 20);
        var player2 = new Player("Bob", 20);
        var creature1 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player1, Controller = player1 };
        var creature2 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player2, Controller = player2 };
        
        creature1.SetZone(ZoneType.Battlefield);
        creature2.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(creature1, ZoneType.Battlefield, player1);
        _zoneService.MoveCardTo(creature2, ZoneType.Battlefield, player2);

        var players = new List<Player> { player1, player2 };
        var cards = new List<ICard> { creature1, creature2 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        cards.All(c => c.Zone == ZoneType.Battlefield).Should().BeTrue();
        _eventBusMock.Verify(x => x.Publish(It.Is<StateBasedActionExecutedEvent>(e => 
            e.ActionDescription.Contains("Legend rule"))), Times.Never);
    }

    [Fact]
    public void CheckLegendRule_ThreeLegendaryCreaturesSameName_SendsTwoToGraveyard()
    {
        // Arrange
        var player = new Player("Alice", 20);
        var creature1 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        var creature2 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        var creature3 = new Creature("Jace, Vryn's Prodigy", "1U", 0, 1, 
            supertypes: new[] { CardSupertype.Legendary }) { Owner = player, Controller = player };
        
        creature1.SetZone(ZoneType.Battlefield);
        creature2.SetZone(ZoneType.Battlefield);
        creature3.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(creature1, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(creature2, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(creature3, ZoneType.Battlefield, player);

        var players = new List<Player> { player };
        var cards = new List<ICard> { creature1, creature2, creature3 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        var onBattlefield = cards.Where(c => c.Zone == ZoneType.Battlefield).ToList();
        var inGraveyard = cards.Where(c => c.Zone == ZoneType.Graveyard).ToList();
        
        onBattlefield.Should().HaveCount(1); // One should remain
        inGraveyard.Should().HaveCount(2); // Two should be in graveyard
    }

    // -----------------------------------------------------------------------
    // Deferral #4 — GrantSupertypeEffect (Layer-4 "is legendary") interacts
    // with the legend rule via the EFFECTIVE supertype set (CR 205.4 / 704.5k).
    // -----------------------------------------------------------------------

    [Fact]
    public void CheckLegendRule_SecondPermanentGrantedLegendary_TriggersLegendRule()
    {
        // Arrange — two same-name permanents that are NOT printed legendary.
        // The second is granted Legendary by an active GrantSupertypeEffect
        // (the Ring-bearer "is legendary" shape). The legend rule reads the
        // effective supertype set, so BOTH now count as legendary → one dies.
        var effects = new ContinuousEffectsService();
        var player = new Player("Alice", 20);
        var c1 = new Creature("Mishra's Helix", "1U", 0, 1) { Owner = player, Controller = player };
        var c2 = new Creature("Mishra's Helix", "1U", 0, 1) { Owner = player, Controller = player };
        c1.ActiveEffects = effects;
        c2.ActiveEffects = effects;

        c1.SetZone(ZoneType.Battlefield);
        c2.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(c1, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(c2, ZoneType.Battlefield, player);

        // Grant Legendary to BOTH so the legend rule applies to the pair.
        effects.Register(GrantSupertypeEffect.ForPermanent(c1, CardSupertype.Legendary));
        effects.Register(GrantSupertypeEffect.ForPermanent(c2, CardSupertype.Legendary));

        c1.HasEffectiveSupertype(CardSupertype.Legendary).Should().BeTrue();
        c2.HasEffectiveSupertype(CardSupertype.Legendary).Should().BeTrue();

        var players = new List<Player> { player };
        var cards = new List<ICard> { c1, c2 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert — exactly one survives, one goes to the graveyard.
        cards.Count(c => c.Zone == ZoneType.Battlefield).Should().Be(1);
        cards.Count(c => c.Zone == ZoneType.Graveyard).Should().Be(1);
    }

    [Fact]
    public void CheckLegendRule_GrantRevokedWhenSourceLeaves_NoLegendRule()
    {
        // Arrange — two same-name non-legendary permanents. A grant makes one
        // legendary, but its SOURCE has left the battlefield, so the effect is
        // inactive (IsActive() gates on source zone). With only one effective
        // legendary the legend rule does NOT fire.
        var effects = new ContinuousEffectsService();
        var player = new Player("Alice", 20);
        var c1 = new Creature("Mishra's Helix", "1U", 0, 1) { Owner = player, Controller = player };
        var c2 = new Creature("Mishra's Helix", "1U", 0, 1) { Owner = player, Controller = player };
        c1.ActiveEffects = effects;
        c2.ActiveEffects = effects;

        c1.SetZone(ZoneType.Battlefield);
        c2.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(c1, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(c2, ZoneType.Battlefield, player);

        // A grant whose source (a third permanent) is NOT on the battlefield.
        var grantSource = new Creature("Crown", "1", 0, 1) { Owner = player, Controller = player };
        grantSource.ActiveEffects = effects;
        grantSource.SetZone(ZoneType.Graveyard); // source off battlefield → grant inactive
        effects.Register(new GrantSupertypeEffect(
            grantSource, p => ReferenceEquals(p, c1), CardSupertype.Legendary));

        c1.HasEffectiveSupertype(CardSupertype.Legendary).Should().BeFalse(
            "the grant's source is off the battlefield, so the effect is inactive");

        var players = new List<Player> { player };
        var cards = new List<ICard> { c1, c2 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert — both survive; legend rule never applied.
        cards.All(c => c.Zone == ZoneType.Battlefield).Should().BeTrue();
        _eventBusMock.Verify(x => x.Publish(It.Is<StateBasedActionExecutedEvent>(e =>
            e.ActionDescription.Contains("Legend rule"))), Times.Never);
    }

    [Fact]
    public void CheckLegendRule_NonLegendaryCreatures_NoAction()
    {
        // Arrange
        var player = new Player("Alice", 20);
        var creature1 = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = player, Controller = player };
        var creature2 = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = player, Controller = player };
        
        creature1.SetZone(ZoneType.Battlefield);
        creature2.SetZone(ZoneType.Battlefield);
        _zoneService.MoveCardTo(creature1, ZoneType.Battlefield, player);
        _zoneService.MoveCardTo(creature2, ZoneType.Battlefield, player);

        var players = new List<Player> { player };
        var cards = new List<ICard> { creature1, creature2 };

        // Act
        _sba.CheckStateBasedActions(players, cards);

        // Assert
        cards.All(c => c.Zone == ZoneType.Battlefield).Should().BeTrue();
        _eventBusMock.Verify(x => x.Publish(It.Is<StateBasedActionExecutedEvent>(e => 
            e.ActionDescription.Contains("Legend rule"))), Times.Never);
    }

    // ── #3920: the controller chooses (CR 704.5j) ─────────────────────────

    private (Player Alice, Creature Older, Creature Newer) TwoThalias()
    {
        var alice = new Player("Alice", 20);
        Creature Thalia() => new("Thalia, Guardian of Thraben", "1W", 2, 1,
            supertypes: new[] { CardSupertype.Legendary }) { Owner = alice, Controller = alice };
        var older = Thalia();
        var newer = Thalia();
        _zoneService.MoveCardTo(older, ZoneType.Battlefield, alice);
        _zoneService.MoveCardTo(newer, ZoneType.Battlefield, alice);
        older.ClearSummoningSickness();
        return (alice, older, newer);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheControllerChooses_AndTheOtherGoesToTheGraveyard(int pick)
    {
        using var scope = Majik.Core.Players.Agents.AgentRegistry.PushScope();
        var (alice, older, newer) = TwoThalias();
        var agent = new Majik.Core.Players.Agents.ScriptedAgent();
        IReadOnlyList<object>? offered = null;
        agent.QueueChoice(c => { offered = c; return new[] { c[pick] }; });
        Majik.Core.Players.Agents.AgentRegistry.Set(alice, agent);

        _sba.CheckStateBasedActions(new[] { alice }, new ICard[] { older, newer });

        offered.Should().NotBeNull("CR 704.5j — the controller is asked which legend to keep");
        offered!.Should().HaveCount(2);
        var kept = (ICard)offered[pick];
        var gone = (ICard)offered[1 - pick];
        kept.Zone.Should().Be(ZoneType.Battlefield, "the chosen legend stays");
        gone.Zone.Should().Be(ZoneType.Graveyard, "the rest go to the graveyard");
    }

    [Fact]
    public void TheChoiceOffersTheBestToKeepFirst_SoTheDefaultKeepsIt()
    {
        var (alice, older, newer) = TwoThalias();

        LegendRuleCheck.RankToKeep(new Permanent[] { newer, older }).Should().Equal(older, newer);
        older.Tap();
        LegendRuleCheck.RankToKeep(new Permanent[] { older, newer }).Should().Equal(new Permanent[] { newer, older },
            "an untapped legend is kept before a tapped one");
        older.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne);
        LegendRuleCheck.RankToKeep(new Permanent[] { newer, older }).Should().Equal(new Permanent[] { older, newer },
            "more counters come first");
        newer.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 2);
        older.Counters.Add(Majik.Core.Counters.CounterType.MinusOneMinusOne);
        LegendRuleCheck.RankToKeep(new Permanent[] { older, newer }).Should().Equal(newer, older);
    }

    [Fact]
    public void ALegendaryPlaneswalker_FollowsTheLegendRule_KeepingTheMostLoyalty()
    {
        var alice = new Player("Alice", 20);
        Planeswalker Liliana() => new("Liliana of the Veil", "1BB", 3,
            supertypes: new[] { CardSupertype.Legendary }, subtypes: new[] { CardSubtype.Liliana }) { Owner = alice, Controller = alice };
        var used = Liliana();
        var fresh = Liliana();
        _zoneService.MoveCardTo(used, ZoneType.Battlefield, alice);
        _zoneService.MoveCardTo(fresh, ZoneType.Battlefield, alice);
        used.RemoveLoyalty(2);

        _sba.CheckStateBasedActions(new[] { alice }, new ICard[] { used, fresh });

        fresh.Zone.Should().Be(ZoneType.Battlefield, "the default keeps the one with more loyalty");
        used.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void TwoDifferentPlaneswalkersOfOneType_BothStay()
    {
        // The planeswalker uniqueness rule is gone (CR 704.5j covers legendary
        // planeswalkers by name): two different Lilianas coexist.
        var alice = new Player("Alice", 20);
        var veil = new Planeswalker("Liliana of the Veil", "1BB", 3,
            supertypes: new[] { CardSupertype.Legendary }, subtypes: new[] { CardSubtype.Liliana }) { Owner = alice, Controller = alice };
        var hope = new Planeswalker("Liliana, the Last Hope", "1BB", 3,
            supertypes: new[] { CardSupertype.Legendary }, subtypes: new[] { CardSubtype.Liliana }) { Owner = alice, Controller = alice };
        _zoneService.MoveCardTo(veil, ZoneType.Battlefield, alice);
        _zoneService.MoveCardTo(hope, ZoneType.Battlefield, alice);

        _sba.CheckStateBasedActions(new[] { alice }, new ICard[] { veil, hope });

        veil.Zone.Should().Be(ZoneType.Battlefield);
        hope.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void AnIndestructibleLegend_StillGoesToTheGraveyard()
    {
        // CR 704.5j puts the rest into the graveyard: it is not a destruction,
        // so indestructible does not stop it.
        var (alice, older, newer) = TwoThalias();
        newer.AddAbility(new Majik.Core.Abilities.KeywordAbility("Indestructible", newer, alice));

        _sba.CheckStateBasedActions(new[] { alice }, new ICard[] { older, newer });

        newer.Zone.Should().Be(ZoneType.Graveyard);
        older.Zone.Should().Be(ZoneType.Battlefield);
    }
}