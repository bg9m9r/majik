using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

public class MoreAltCostTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void Madness_CanCastFromExile_OwnedBySelf()
    {
        var c = _game.Place(_alice, new Instant("Fiery Temper", "1BR") { Owner = _alice }, ZoneType.Exile);
        var madness = new MadnessAlternativeCost(ManaCost.Parse("R"));

        madness.CanCastFor(c, _alice).Should().BeTrue();
        madness.AlternativeManaCost.Should().Be(ManaCost.Parse("R"));
    }

    [Fact]
    public void Madness_NotInExile_No()
    {
        var c = _game.Place(_alice, new Instant("Fiery Temper", "1BR") { Owner = _alice }, ZoneType.Hand);
        var madness = new MadnessAlternativeCost(ManaCost.Parse("R"));

        madness.CanCastFor(c, _alice).Should().BeFalse();
    }

    [Fact]
    public void Madness_OpponentOwnsCard_No()
    {
        var c = _game.Place(_bob, new Instant("Fiery Temper", "1BR") { Owner = _bob }, ZoneType.Exile);
        var madness = new MadnessAlternativeCost(ManaCost.Parse("R"));

        madness.CanCastFor(c, _alice).Should().BeFalse();
    }

    [Fact]
    public void CastFromExile_DescriptionAndCostExposed()
    {
        var alt = new CastFromExileAlternativeCost("Suspend", ManaCost.Parse("R"));
        alt.Description.Should().Be("Suspend");
        alt.AlternativeManaCost.Should().Be(ManaCost.Parse("R"));
    }

    [Fact]
    public void CastFromExile_GraveyardCard_No()
    {
        var alt = new CastFromExileAlternativeCost("Cascade", ManaCost.Parse("0"));
        var c = _game.Place(_alice, new Instant("X", "1") { Owner = _alice }, ZoneType.Graveyard);
        alt.CanCastFor(c, _alice).Should().BeFalse();
    }
}
