using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Lurrus of the Dream-Den (Ikoria, {W}{B}): card shape, lifelink,
/// and what its graveyard permission allows (<see cref="PlayPermissions"/>).
/// The cast itself, through the priority prompt, is in
/// <c>Majik.Core.Api.Tests</c>.
/// </summary>
public class LurrusOfTheDreamDenTests
{
    private readonly Player _alice = new("Alice", 20);

    [Fact]
    public void Lurrus_IsLegendaryCatNightmare_3_2_AtCostWB()
    {
        var lurrus = LurrusOfTheDreamDenFactory.Create(_alice);

        lurrus.Name.Should().Be("Lurrus of the Dream-Den");
        lurrus.ManaCost.Should().Be("{W}{B}");
        lurrus.HasType(CardType.Creature).Should().BeTrue();
        lurrus.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        lurrus.HasSubtype(CardSubtype.Cat).Should().BeTrue();
        lurrus.HasSubtype(CardSubtype.Nightmare).Should().BeTrue();
        lurrus.BasePower.Should().Be(3);
        lurrus.BaseToughness.Should().Be(2);
        lurrus.Owner.Should().Be(_alice);
    }

    [Fact]
    public void Lurrus_HasLifelink_AndGraveyardCastStaticAbility()
    {
        var lurrus = LurrusOfTheDreamDenFactory.Create(_alice);

        lurrus.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword).Should().Contain("Lifelink");

        var statics = lurrus.Abilities.OfType<StaticAbility>().ToList();
        statics.Should().NotBeEmpty();
        statics.Should().Contain(s =>
            s.Description.Contains("permanent spell")
            && s.Description.Contains("mana value 2 or less")
            && s.Description.Contains("graveyard"));
    }

    [Fact]
    public void NamedCardFactory_Dispatches_LurrusOfTheDreamDen()
    {
        var card = NamedCardFactory.Create("Lurrus of the Dream-Den", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Lurrus of the Dream-Den");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        card.HasSubtype(CardSubtype.Cat).Should().BeTrue();
        card.HasSubtype(CardSubtype.Nightmare).Should().BeTrue();
        ((Creature)card).BasePower.Should().Be(3);
        ((Creature)card).BaseToughness.Should().Be(2);
        card.Owner.Should().Be(_alice);

        card.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword).Should().Contain("Lifelink");
    }

    [Fact]
    public void Lurrus_PermitsPermanentCardsOfManaValueTwoOrLess_FromItsControllersGraveyard()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Lurrus of the Dream-Den");
        foreach (var name in new[] { "Mishra's Bauble", "Grizzly Bears", "Hill Giant", "Lightning Bolt", "Ponder" })
        {
            game.Place(game.Alice, name, ZoneType.Graveyard);
        }
        game.Place(game.Bob, "Ornithopter", ZoneType.Graveyard);

        Permitted(game, game.Alice, turn: 1).Select(c => c.Card.Name)
            .Should().BeEquivalentTo("Mishra's Bauble", "Grizzly Bears");
    }

    [Fact]
    public void Lurrus_PermitsNothingOnTheOpponentsTurn()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Lurrus of the Dream-Den");
        game.Place(game.Alice, "Mishra's Bauble", ZoneType.Graveyard);

        Permitted(game, game.Bob, turn: 2).Should().BeEmpty("\"during each of your turns\"");
    }

    [Fact]
    public void Lurrus_PermitsNothingOnceItHasLeft()
    {
        using var game = new TestGame();
        var lurrus = game.Place(game.Alice, "Lurrus of the Dream-Den");
        game.Place(game.Alice, "Mishra's Bauble", ZoneType.Graveyard);

        game.Services.Zones.MoveCardTo(lurrus, ZoneType.Exile);

        Permitted(game, game.Alice, turn: 1).Should().BeEmpty();
    }

    [Fact]
    public void Lurrus_OneCastEachTurn()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Lurrus of the Dream-Den");
        var bauble = game.Place(game.Alice, "Mishra's Bauble", ZoneType.Graveyard);
        game.Place(game.Alice, "Ornithopter", ZoneType.Graveyard);
        var offered = Permitted(game, game.Alice, turn: 1).Single(c => c.Card == bauble).Cost!;

        offered.PayAtCast(bauble, game.Alice);

        offered.CanCastFor(bauble, game.Alice).Should().BeFalse("the use is spent");
        Permitted(game, game.Alice, turn: 1).Should().BeEmpty("one each turn");
        Permitted(game, game.Alice, turn: 3).Should().HaveCount(2, "a new turn");
    }

    /// <summary>The use belongs to the object (CR 400.7): a change of control
    /// and back does not give it again, a new Lurrus does.</summary>
    [Fact]
    public void Lurrus_ASpentUseStaysSpentUntilItIsANewObject()
    {
        using var game = new TestGame();
        var lurrus = game.Place(game.Alice, "Lurrus of the Dream-Den");
        var bauble = game.Place(game.Alice, "Mishra's Bauble", ZoneType.Graveyard);
        Permitted(game, game.Alice, turn: 1).Single().Cost!.PayAtCast(bauble, game.Alice);

        lurrus.SetController(game.Bob);
        lurrus.SetController(game.Alice);

        Permitted(game, game.Alice, turn: 1).Should().BeEmpty("the same object, the same turn");

        game.Services.Zones.MoveCardTo(lurrus, ZoneType.Exile);
        game.Services.Zones.MoveCardTo(lurrus, ZoneType.Battlefield);

        Permitted(game, game.Alice, turn: 1).Should().HaveCount(1, "a new object");
    }

    private static IReadOnlyList<PermittedCast> Permitted(TestGame game, Player activePlayer, int turn) =>
        PlayPermissions.Casts(game.Alice, game.Players, activePlayer, turn).ToList();
}
