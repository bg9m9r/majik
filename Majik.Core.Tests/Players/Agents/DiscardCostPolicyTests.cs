using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>The bots' choice of the card to discard as a cost
/// (<see cref="DiscardCostPolicy"/>): Psychic Frog, Yawgmoth, Hazoret.</summary>
public sealed class DiscardCostPolicyTests
{
    private readonly Player _alice = new("Alice", 20);

    private void LandsInPlay(int n)
    {
        for (var i = 0; i < n; i++) _alice.Zones.Battlefield.AddCard(new Land("Swamp"));
    }

    [Fact]
    public void WithFourLandsOut_ALandGoes()
    {
        LandsInPlay(4);
        var bolt = new Card("Lightning Bolt", "{R}");
        var swamp = new Land("Swamp");

        DiscardCostPolicy.Choose(_alice, new ICard[] { bolt, swamp }).Should().BeSameAs(swamp);
    }

    [Fact]
    public void ASpellFarFromCastable_GoesBeforeACheapOne()
    {
        LandsInPlay(2);
        var bolt = new Card("Lightning Bolt", "{R}");
        var griselbrand = new Card("Griselbrand", "{4}{B}{B}{B}{B}");

        DiscardCostPolicy.Choose(_alice, new ICard[] { bolt, griselbrand }).Should().BeSameAs(griselbrand);
    }

    [Fact]
    public void WithFewLandsOut_ALandIsKept_UnlessTheHandHasTwo()
    {
        LandsInPlay(2);
        var bolt = new Card("Lightning Bolt", "{R}");
        var swamp = new Land("Swamp");
        DiscardCostPolicy.Choose(_alice, new ICard[] { swamp, bolt }).Should().BeSameAs(bolt);

        var second = new Land("Swamp");
        DiscardCostPolicy.Choose(_alice, new ICard[] { bolt, swamp, second }).Should().BeSameAs(swamp);
    }

    [Fact]
    public void TryChoose_AnswersOnlyACostDiscardOfOneCard_WithAChooser()
    {
        var bolt = new Card("Lightning Bolt", "{R}");
        var request = new ChoiceRequest(ChoiceKind.PickN, "Choose a card to discard", 1, 1,
            new object[] { bolt }, BotIntent.DiscardCost) { Chooser = _alice };

        DiscardCostPolicy.TryChoose(request, out var answer).Should().BeTrue();
        answer.Should().ContainSingle().Which.Should().BeSameAs(bolt);
        DiscardCostPolicy.TryChoose(request with { Chooser = null }, out _).Should().BeFalse();
        DiscardCostPolicy.TryChoose(request with { Intent = BotIntent.Discard }, out _).Should().BeFalse();
    }
}
