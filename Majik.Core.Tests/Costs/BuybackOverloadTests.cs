using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

public class BuybackOverloadTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void Buyback_PaysMana_OnSuccess()
    {
        _alice.AddManaToPool(ManaCost.Parse("3U"));
        var card = _game.Place(_alice, new Instant("Capsize", "1U") { Owner = _alice }, ZoneType.Stack);
        var bb = new BuybackAdditionalCost(card, ManaCost.Parse("2"));

        // CR 601.2f — {1}{U} and the buyback {2}, paid as one total.
        TestPayments.PayCast(_alice, card, bb).Paid.Should().BeTrue();
        _alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Buyback_InsufficientMana_Fails()
    {
        _alice.AddManaToPool(ManaCost.Parse("1U"));
        var card = _game.Place(_alice, new Instant("Capsize", "1U") { Owner = _alice }, ZoneType.Stack);
        var bb = new BuybackAdditionalCost(card, ManaCost.Parse("2"));

        TestPayments.PayCast(_alice, card, bb).Paid.Should().BeFalse();
        _alice.ManaPool.Total.Should().Be(2);
    }

    [Fact]
    public void Buyback_ReturnOnResolve_PutsCardFromStackToHand()
    {
        var card = _game.Place(_alice, new Instant("Capsize", "1U") { Owner = _alice }, ZoneType.Stack);
        var bb = new BuybackAdditionalCost(card, ManaCost.Parse("2"));

        bb.ReturnOnResolve(_alice);

        card.Zone.Should().Be(ZoneType.Hand);
        _alice.Zones.Hand.GetCards().Should().Contain(card);
    }

    [Fact]
    public void Overload_CanCastFromHand_OwnedBySelf()
    {
        var card = _game.Place(_alice, new Instant("Mizzium Mortars", "1R") { Owner = _alice }, ZoneType.Hand);
        var ov = new OverloadAlternativeCost(ManaCost.Parse("4RR"));

        ov.CanCastFor(card, _alice).Should().BeTrue();
        ov.AlternativeManaCost.Should().Be(ManaCost.Parse("4RR"));
    }

    [Fact]
    public void Overload_IsOverloaded_FlippedTrueAfterOnResolved()
    {
        var card = _game.Place(_alice, new Instant("Mizzium Mortars", "1R") { Owner = _alice }, ZoneType.Hand);
        var ov = new OverloadAlternativeCost(ManaCost.Parse("4RR"));

        ov.IsOverloaded.Should().BeFalse();
        ov.OnResolved(card, _alice);
        ov.IsOverloaded.Should().BeTrue();
    }
}
