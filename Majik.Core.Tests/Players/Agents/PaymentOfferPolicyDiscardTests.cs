using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// #4247 — how a bot answers a resolution payment whose non-mana part is a
/// discard: Solitary Confinement is kept while the hand can pay, and Painful
/// Quandary weighs life against hand.
/// </summary>
public sealed class PaymentOfferPolicyDiscardTests
{
    private readonly TestGame _game = new();

    private Player WithHand(int cards, int life = 20)
    {
        var p = _game.Alice;
        p.SetLifeTotal(life);
        for (var i = 0; i < cards; i++)
        {
            var c = new Instant($"Card {i}", "{R}") { Owner = p };
            _game.Place(p, c, ZoneType.Hand);
        }
        return p;
    }

    private static PaymentOffer Solitary(Player p)
    {
        var card = new Enchantment("Solitary Confinement", "{2}{W}") { Owner = p };
        return PaymentOffer.SacrificeUnless(p, ManaCost.Zero, card, card, new ICost[] { new DiscardACardCost() });
    }

    private static PaymentOffer Quandary(Player p) =>
        PaymentOffer.LoseLifeUnless(p, ManaCost.Zero, 5, null, new ICost[] { new DiscardACardCost() });

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, true)]
    public void SolitaryConfinement_IsKept_WhileTheHandCanDiscard(int hand, bool pays) =>
        PaymentOfferPolicy.ShouldPay(Solitary(WithHand(hand))).Should().Be(pays);

    [Theory]
    [InlineData(3, 20, true)]   // a spare card: discard rather than lose 5
    [InlineData(2, 20, true)]
    [InlineData(1, 20, false)]  // the last card at a healthy life total: lose the life
    [InlineData(1, 14, true)]   // 5 life would take the bot below 10
    public void PainfulQuandary_WeighsLifeAgainstHand(int hand, int life, bool pays) =>
        PaymentOfferPolicy.ShouldPay(Quandary(WithHand(hand, life))).Should().Be(pays);
}
