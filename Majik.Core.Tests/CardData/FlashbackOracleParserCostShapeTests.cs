using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// CR 702.34a — the cost parts of a printed flashback. Parts the engine can
/// charge are parsed; any other part is returned as
/// <see cref="FlashbackDescriptor.UnsupportedCost"/> so the flashback is not
/// offered for less than its cost (issue 3609).
/// </summary>
public class FlashbackOracleParserCostShapeTests
{
    [Fact]
    public void ManaOnly_HasNoUnsupportedPart()
    {
        var fb = FlashbackOracleParser.TryParse("Draw two cards.\nFlashback {2}{R}");

        fb.Should().NotBeNull();
        fb!.ManaCost.Should().Be(Majik.Core.ValueObjects.ManaCost.Parse("{2}{R}"));
        fb.TapUntappedWhiteCreatures.Should().Be(0);
        fb.UnsupportedCost.Should().BeNull();
    }

    [Fact]
    public void BattleScreech_TapThreeUntappedWhiteCreatures_IsParsed()
    {
        var fb = FlashbackOracleParser.TryParse(
            "Create two 1/1 white Bird creature tokens with flying.\n" +
            "Flashback—Tap three untapped white creatures you control. (You may cast this card from your graveyard for its flashback cost. Then exile it.)");

        fb.Should().NotBeNull();
        fb!.ManaCost.IsZero.Should().BeTrue();
        fb.TapUntappedWhiteCreatures.Should().Be(3);
        fb.UnsupportedCost.Should().BeNull();
    }

    [Fact]
    public void CabalTherapy_SacrificeACreature_IsParsed()
    {
        var fb = FlashbackOracleParser.TryParse("Flashback—Sacrifice a creature.");

        fb.Should().NotBeNull();
        fb!.ManaCost.IsZero.Should().BeTrue();
        fb.SacrificeACreature.Should().BeTrue();
        fb.UnsupportedCost.Should().BeNull();
    }

    [Fact]
    public void DeepAnalysis_ManaAndPayLife_ReportsTheLifePartAsUnsupported()
    {
        var fb = FlashbackOracleParser.TryParse(
            "Target player draws two cards.\nFlashback—{1}{U}, Pay 3 life. (You may cast this card from your graveyard for its flashback cost. Then exile it.)");

        fb.Should().NotBeNull();
        fb!.ManaCost.Should().Be(Majik.Core.ValueObjects.ManaCost.Parse("{1}{U}"));
        fb.UnsupportedCost.Should().Be("Pay 3 life");
    }

    [Fact]
    public void ADiscardCost_IsReportedAsUnsupported()
    {
        var fb = FlashbackOracleParser.TryParse("Draw a card.\nFlashback—{R}, Discard a card.");

        fb.Should().NotBeNull();
        fb!.UnsupportedCost.Should().Be("Discard a card");
    }
}
