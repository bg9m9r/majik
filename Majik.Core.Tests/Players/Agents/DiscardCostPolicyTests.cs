using Majik.Core.Zones;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>The bots' choice of the card to discard as a cost
/// (<see cref="DiscardCostPolicy"/>): Psychic Frog, Yawgmoth, Hazoret.</summary>
public sealed class DiscardCostPolicyTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private void LandsInPlay(int n)
    {
        for (var i = 0; i < n; i++) _game.Place(_alice, new Land("Swamp"));
    }

    private static readonly Majik.Core.CardData.EmbeddedCardRepository Repo = new();

    /// <summary>A card built from the card data, as a deck builds it.</summary>
    private static ICard Real(string name) =>
        Majik.Core.CardData.DeckCardShellBuilder.Build(Repo.GetByName(name)
            ?? throw new InvalidOperationException($"not in the card data: {name}"));

    /// <summary>#4098 — Goryo's Vengeance with its target (Griselbrand)
    /// already in the graveyard is the card the deck's plan needs: the bot
    /// gives up Watery Grave, not the spell.</summary>
    [Fact]
    public void GoryosVengeance_WithItsTargetInTheGraveyard_IsKept_OverALand()
    {
        LandsInPlay(2);
        _game.Place(_alice, Real("Griselbrand"), ZoneType.Graveyard);
        var goryo = Real("Goryo's Vengeance");
        var grave = Real("Watery Grave");

        DiscardCostPolicy.Choose(_alice, new[] { goryo, grave }).Should().BeSameAs(grave);
    }

    /// <summary>#4098 — a big creature card goes to the graveyard when the
    /// hand holds a spell that brings it back.</summary>
    [Fact]
    public void AReanimationTarget_GoesFirst_WhenTheHandCanBringItBack()
    {
        LandsInPlay(2);
        var goryo = Real("Goryo's Vengeance");
        var griselbrand = Real("Griselbrand");
        var swamp = Real("Swamp");

        DiscardCostPolicy.Choose(_alice, new[] { goryo, swamp, griselbrand }).Should().BeSameAs(griselbrand);
    }

    /// <summary>#4098 — the only land in hand is kept while the lands on the
    /// battlefield are short of what the hand needs.</summary>
    [Fact]
    public void TheOnlyLand_IsNeverDiscarded_WhileUnderTheNeededLandCount()
    {
        LandsInPlay(1);
        var swamp = Real("Swamp");
        var thoughtseize = Real("Thoughtseize");
        var bolt = Real("Lightning Bolt");

        DiscardCostPolicy.Choose(_alice, new[] { swamp, thoughtseize, bolt }).Should().NotBeSameAs(swamp);
        DiscardCostPolicy.IsSurplusLand(_alice, swamp).Should().BeFalse();
    }

    /// <summary>Only the eligible cards can go (a "discard a land card" cost):
    /// the rest of the hand still counts toward what the hand needs.</summary>
    [Fact]
    public void OnlyAnEligibleCard_IsChosen()
    {
        LandsInPlay(4);
        var swamp = Real("Swamp");
        var bolt = Real("Lightning Bolt");
        _game.Place(_alice, bolt, ZoneType.Hand);
        _game.Place(_alice, swamp, ZoneType.Hand);

        DiscardCostPolicy.Choose(_alice, new[] { swamp }).Should().BeSameAs(swamp);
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
