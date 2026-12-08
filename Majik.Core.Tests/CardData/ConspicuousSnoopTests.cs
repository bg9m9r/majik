using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Conspicuous Snoop (Jumpstart, {R}).
///
/// Covers the v1 simplified scope:
///   - Card identity (name, mana cost, P/T, Goblin + Rogue subtypes).
///   - <see cref="NamedCardFactory"/> dispatch.
///   - Three static-ability "riders" describe the three oracle clauses
///     (play with top revealed, may cast top if Goblin, has activated
///     abilities of top if Goblin). Wired as description-only static
///     abilities pending continuous-effect / cast-from-zone primitives.
///   - <see cref="ConspicuousSnoopFactory.LookAtTopOfLibrary"/> helper:
///     returns top of library for the controller (or null on empty).
///   - <see cref="ConspicuousSnoopFactory.IsTopOfLibraryGoblin"/> helper:
///     true when the top card has the Goblin subtype; false otherwise.
///
/// Deferred items (documented in factory class doc):
///   - Public reveal of top card to opponents.
///   - "May cast top from library" cast-from-zone permission.
///   - Layer 6 activated-ability copy from top card.
/// </summary>
public class ConspicuousSnoopTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void ConspicuousSnoop_Is_GoblinRogueCreature_2_2_AtCostRR()
    {
        var snoop = (Creature)_game.Game.CreateCard(_alice, "Conspicuous Snoop");

        snoop.Name.Should().Be("Conspicuous Snoop");
        snoop.ManaCost.Should().Be("{R}{R}");
        snoop.HasType(CardType.Creature).Should().BeTrue();
        snoop.HasSubtype(CardSubtype.Goblin).Should().BeTrue();
        snoop.HasSubtype(CardSubtype.Rogue).Should().BeTrue();
        snoop.BasePower.Should().Be(2);
        snoop.BaseToughness.Should().Be(2);
        snoop.Owner.Should().BeSameAs(_alice);
        snoop.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_ConspicuousSnoop()
    {
        var card = NamedCardFactory.Create("Conspicuous Snoop", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Conspicuous Snoop");
        card.HasSubtype(CardSubtype.Goblin).Should().BeTrue();
        card.HasSubtype(CardSubtype.Rogue).Should().BeTrue();
        ((Creature)card).BasePower.Should().Be(2);
        ((Creature)card).BaseToughness.Should().Be(2);
        card.Abilities.OfType<StaticAbility>().Should().HaveCount(3,
            "three oracle riders are wired as description-only static abilities");
    }

    [Fact]
    public void ConspicuousSnoop_HasThree_StaticRiders_WithPrintedDescriptions()
    {
        var snoop = (Creature)_game.Game.CreateCard(_alice, "Conspicuous Snoop");

        var statics = snoop.Abilities.OfType<StaticAbility>().ToList();
        statics.Should().HaveCount(3);

        statics.Select(s => s.Description).Should().Contain(new[]
        {
            ConspicuousSnoopFactory.PlayRevealedDescription,
            ConspicuousSnoopFactory.MayCastGoblinDescription,
            ConspicuousSnoopFactory.CopyActivatedAbilitiesDescription,
        });
    }

    [Fact]
    public void LookAtTopOfLibrary_EmptyLibrary_ReturnsNull()
    {
        var alice = _game.Alice;
        ConspicuousSnoopFactory.LookAtTopOfLibrary(alice).Should().BeNull();
    }

    [Fact]
    public void LookAtTopOfLibrary_ReturnsFirstCardInLibrary()
    {
        var alice = _game.Alice;

        var goblinGuide = new Creature(
            name: "Goblin Guide",
            manaCost: "{R}",
            power: 2,
            toughness: 2,
            subtypes: new[] { CardSubtype.Goblin });
        _game.Place(alice, goblinGuide, ZoneType.Library);

        var bait = new Card("Random Card", "");
        _game.Place(alice, bait, ZoneType.Library);

        ConspicuousSnoopFactory.LookAtTopOfLibrary(alice).Should().BeSameAs(goblinGuide,
            "first card added is the top of the library");
    }

    [Fact]
    public void IsTopOfLibraryGoblin_TrueWhenGoblinOnTop()
    {
        var alice = _game.Alice;

        var goblinGuide = new Creature(
            name: "Goblin Guide",
            manaCost: "{R}",
            power: 2,
            toughness: 2,
            subtypes: new[] { CardSubtype.Goblin });
        _game.Place(alice, goblinGuide, ZoneType.Library);

        ConspicuousSnoopFactory.IsTopOfLibraryGoblin(alice).Should().BeTrue();
    }

    [Fact]
    public void IsTopOfLibraryGoblin_FalseWhenNonGoblinOnTop()
    {
        var alice = _game.Alice;

        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2,
            subtypes: new[] { CardSubtype.Bear });
        _game.Place(alice, bear, ZoneType.Library);

        ConspicuousSnoopFactory.IsTopOfLibraryGoblin(alice).Should().BeFalse();
    }

    [Fact]
    public void IsTopOfLibraryGoblin_FalseWhenLibraryEmpty()
    {
        var alice = _game.Alice;
        ConspicuousSnoopFactory.IsTopOfLibraryGoblin(alice).Should().BeFalse(
            "no top card = no Goblin");
    }

    // ------------------------------------------------------------------
    // CR 601.3e — "You may cast Goblin spells from the top of your library."
    // The bus-aware build registers a Creatures-filter grant gated by an
    // "is Goblin card" predicate while Snoop is on the battlefield.
    // ------------------------------------------------------------------

    [Fact]
    public void OnBattlefield_GoblinOnTop_IsCastableFromTop()
    {
        var alice = _game.Alice;

        var snoop = (Creature)_game.Game.CreateCard(alice, "Conspicuous Snoop");
        _game.Enter(alice, snoop);

        var goblin = new Creature("Goblin Guide", "{R}", 2, 2,
            subtypes: new[] { CardSubtype.Goblin });
        _game.Place(alice, goblin, ZoneType.Library);


        Majik.Core.Rules.LibraryTopPlayPermissions.MayCastTopCard(alice, goblin)
            .Should().BeTrue("a Goblin card on top is castable while Snoop is out");
    }

    [Fact]
    public void OnBattlefield_NonGoblinOnTop_NotCastableFromTop()
    {
        var alice = _game.Alice;

        var snoop = (Creature)_game.Game.CreateCard(alice, "Conspicuous Snoop");
        _game.Enter(alice, snoop);

        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2,
            subtypes: new[] { CardSubtype.Bear });
        _game.Place(alice, bear, ZoneType.Library);

        Majik.Core.Rules.LibraryTopPlayPermissions.MayCastTopCard(alice, bear)
            .Should().BeFalse("only a Goblin card on top is castable");
    }

    [Fact]
    public void LeavingBattlefield_RevokesCastGrant()
    {
        var alice = _game.Alice;

        var snoop = (Creature)_game.Game.CreateCard(alice, "Conspicuous Snoop");
        _game.Enter(alice, snoop);

        var goblin = new Creature("Goblin Guide", "{R}", 2, 2,
            subtypes: new[] { CardSubtype.Goblin });
        _game.Place(alice, goblin, ZoneType.Library);
        Majik.Core.Rules.LibraryTopPlayPermissions.MayCastTopCard(alice, goblin).Should().BeTrue();

        // Snoop leaves — CR 603.6e revokes the grant.
        _game.Services.Zones.MoveCard(snoop, ZoneType.Battlefield, ZoneType.Graveyard);

        Majik.Core.Rules.LibraryTopPlayPermissions.MayCastTopCard(alice, goblin)
            .Should().BeFalse("the grant is revoked once Snoop leaves the battlefield");
    }
}
