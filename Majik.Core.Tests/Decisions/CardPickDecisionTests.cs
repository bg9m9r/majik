using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #5172 — a card pick says whether none may be taken: "up to" may stop short,
/// a pick that must be made does not accept "none" (CR 608.2d, 609.3).
/// </summary>
public sealed class CardPickDecisionTests
{
    private readonly TestGame _game = new(alice: new(Deck: ["Mountain", "Mountain", "Mountain"]));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TersaLightshatter_DiscardsAsManyAsThePlayerChooses_UpToTwo(int chosen)
    {
        var first = _game.Place(_game.Alice, "Swamp", ZoneType.Hand);
        var second = _game.Place(_game.Alice, "Island", ZoneType.Hand);
        var script = _game.Script(_game.Alice);
        ICard[] picks = [first, second];
        foreach (var pick in picks.Take(chosen)) script.QueueFromHand(pick);
        if (chosen < 2) script.QueueFromHand((ICard?)null);

        _game.Enter(_game.Alice, "Tersa Lightshatter");
        await _game.ResolveAsync();

        _game.Alice.Zones.Graveyard.GetCards().Should().BeEquivalentTo(picks.Take(chosen));
        _game.Alice.Zones.Hand.GetCards().Should().HaveCount(2, "that many cards are drawn");
        _game.Alice.Zones.Library.GetCards().Should().HaveCount(3 - chosen);
    }

    [Fact]
    public async Task BellowingCrier_TheDiscardMustBeMade_SoNoneIsRefused()
    {
        using var faults = EngineDiagnostics.Collect();
        var held = _game.Place(_game.Alice, "Swamp", ZoneType.Hand);
        _game.Script(_game.Alice).QueueFromHand((ICard?)null);

        _game.Enter(_game.Alice, "Bellowing Crier");
        await _game.ResolveAsync();

        _game.Alice.Zones.Hand.GetCards().Should().Equal(held);
        _game.Alice.Zones.Graveyard.GetCards().Should().ContainSingle("the newest card is taken instead")
            .Which.Name.Should().Be("Mountain");
        faults.Faults.Should().ContainSingle("an answer that is not allowed is reported");
    }
}
