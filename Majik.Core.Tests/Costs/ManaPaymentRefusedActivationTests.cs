using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4492 — a mana ability whose own mana cost is refused (CR 602.2b, 732.1)
/// while it pays for something makes the payment fail; the refusal does not
/// escape the resolver and tear the cast down halfway.
/// </summary>
public sealed class ManaPaymentRefusedActivationTests
{
    private static (Player Alice, Artifact Signet) SignetWithItsCostFloating()
    {
        var alice = new Player("Alice", 20);
        var signet = (Artifact)SignetCycleFactory.Create(alice, new[] { "Azorius Signet", "W", "U" });
        alice.Zones.Battlefield.AddCard(signet);
        signet.SetZone(ZoneType.Battlefield);
        signet.SetController(alice);
        signet.HasSummoningSickness = false;
        alice.AddManaToPool(ManaCost.Parse("{1}"));
        // A player who has lost pays nothing, though the pool still holds the
        // {1}: the activation check passes and the payment is refused.
        alice.MarkLost();
        return (alice, signet);
    }

    [Fact]
    public void ProduceFor_ARefusedActivation_FailsThePayment_WithTheSourceUntapped()
    {
        var (alice, signet) = SignetWithItsCostFloating();

        var ok = new ManaPaymentResolver().ProduceFor(alice, ManaCost.Parse("{W}{U}"), new ManaPayment(new ICard[] { signet }));

        ok.Should().BeFalse();
        signet.IsTapped.Should().BeFalse();
        alice.ManaPool.Total.Should().Be(1);
    }

    [Fact]
    public void Pay_ARefusedActivation_FailsThePayment_WithTheSourceUntapped()
    {
        var (alice, signet) = SignetWithItsCostFloating();

        var ok = new ManaPaymentResolver().Pay(alice, ManaCost.Parse("{W}{U}"), new ManaPayment(new ICard[] { signet }));

        ok.Should().BeFalse();
        signet.IsTapped.Should().BeFalse();
        alice.ManaPool.Total.Should().Be(1);
    }
}
