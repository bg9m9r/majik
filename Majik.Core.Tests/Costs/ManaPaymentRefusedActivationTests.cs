using Majik.TestSupport.Blocking;
using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4492 — a mana ability whose own mana cost is refused (CR 602.2b, 732.1)
/// while it pays for something makes the payment fail; the refusal does not
/// escape the resolver and tear the cast down halfway.
/// </summary>
public sealed class ManaPaymentRefusedActivationTests
{
    private readonly TestGame _game = new();

    private (Player Alice, Artifact Signet) SignetWithItsCostFloating()
    {
        var alice = _game.Alice;
        var signet = (Artifact)SignetCycleFactory.Create(alice, new[] { "Azorius Signet", "W", "U" });
        _game.Place(alice, signet);
        signet.SetController(alice);
        signet.HasSummoningSickness = false;
        alice.AddManaToPool(ManaCost.Parse("{1}"));
        // A player who has lost pays nothing, though the pool still holds the
        // {1}: the activation check passes and the payment is refused.
        alice.MarkLost();
        return (alice, signet);
    }

    [Fact]
    public void AnAbilitysCost_ARefusedActivation_FailsThePayment_WithTheSourceUntapped()
    {
        var (alice, signet) = SignetWithItsCostFloating();
        var cost = TotalCost.Of([new ManaCostCost("{W}{U}")], alice, ManaSpendContext.ForAbilityCost(null));
        var context = new PaymentContext(alice);

        var ok = Payment.ExecuteAsync(cost, Payment.PlanFrom(cost, context, new ICard[] { signet }), context).Sync().Paid;

        ok.Should().BeFalse();
        signet.IsTapped.Should().BeFalse();
        alice.ManaPool.Total.Should().Be(1);
    }

    [Fact]
    public void Pay_ARefusedActivation_FailsThePayment_WithTheSourceUntapped()
    {
        var (alice, signet) = SignetWithItsCostFloating();

        var ok = new ManaPaymentResolver().Pay(alice, ManaCost.Parse("{W}{U}"), new ICard[] { signet });

        ok.Should().BeFalse();
        signet.IsTapped.Should().BeFalse();
        alice.ManaPool.Total.Should().Be(1);
    }
}
