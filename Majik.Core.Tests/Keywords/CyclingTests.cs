using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

public class CyclingTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void Cycle_DiscardsSelf_DrawsOne_WhenManaPaid()
    {
        var card = new Card("Brainstorm", "1U");
        card.SetOwner(_alice);
        _game.Place(_alice, card, ZoneType.Hand);

        var topOfLibrary = new Card("Top", "1");
        topOfLibrary.SetOwner(_alice);
        _game.Place(_alice, topOfLibrary, ZoneType.Library);

        _alice.AddManaToPool(ManaCost.Parse("1U"));
        var cycle = new CyclingAbility(card, ManaCost.Parse("1U"));

        cycle.Activate(_alice).Should().BeTrue();

        card.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Hand.GetCards().Should().Contain(topOfLibrary);
    }

    [Fact]
    public void Cycle_NotInHand_Fails()
    {
        var card = new Card("Brainstorm", "1U") { Owner = _alice };
        _game.Place(_alice, card, ZoneType.Library);
        _alice.AddManaToPool(ManaCost.Parse("1U"));

        new CyclingAbility(card, ManaCost.Parse("1U"))
            .Activate(_alice).Should().BeFalse();
    }

    [Fact]
    public void Cycle_InsufficientMana_Fails()
    {
        var card = new Card("Brainstorm", "1U") { Owner = _alice };
        _game.Place(_alice, card, ZoneType.Hand);

        new CyclingAbility(card, ManaCost.Parse("1U"))
            .Activate(_alice).Should().BeFalse();

        card.Zone.Should().Be(ZoneType.Hand); // not discarded
    }

    [Fact]
    public void Cycle_EmptyLibrary_FlagsDeckOut()
    {
        var card = new Card("Brainstorm", "1U") { Owner = _alice };
        _game.Place(_alice, card, ZoneType.Hand);
        _alice.AddManaToPool(ManaCost.Parse("1U"));

        new CyclingAbility(card, ManaCost.Parse("1U"))
            .Activate(_alice).Should().BeTrue();

        _alice.TriedToDrawFromEmptyLibrary.Should().BeTrue();
    }
}
