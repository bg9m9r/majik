using FluentAssertions;
using Majik.Core.Players;
using Majik.TestSupport;
using Xunit;

public class TurnDriverEmptyLibraryTests
{
    [Fact]
    public void Player_FlagSetMeansLoss_ViaSBA()
    {
        var game = new TestGame();
        var alice = game.Alice;
        alice.TriedToDrawFromEmptyLibrary = true;
        var sba = game.Services.StateBasedActions;
        sba.CheckStateBasedActions(new[] { alice }, Array.Empty<Majik.Core.Cards.ICard>());
        alice.HasLost.Should().BeTrue();
    }
}
