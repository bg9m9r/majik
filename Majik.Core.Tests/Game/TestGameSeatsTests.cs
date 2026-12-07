using FluentAssertions;
using Majik.TestSupport;
using Xunit;

/// <summary>#4777 — the engine game under a facade seats 3 to 5 players, and the
/// harness seats them too.</summary>
public class TestGameSeatsTests
{
    private static TestSeat Seat() => new(Deck: ["Mountain", "Mountain", "Mountain"]);

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task EverySeat_HasItsOwnId_AndTakesItsOwnTurn(int seats)
    {
        using var t = new TestGame(Seat(), Seat(), Seat(),
            dave: seats > 3 ? Seat() : null, erin: seats > 4 ? Seat() : null);

        t.Players.Should().HaveCount(seats);
        t.Players.Select(p => p.Id).Should().OnlyHaveUniqueItems();

        for (var i = 0; i < seats; i++)
        {
            await t.RunTurnAsync(t.Players[i], turn: i + 2);
        }

        // CR 504.1 — each drew in their own turn, from their own library.
        t.Players.Should().OnlyContain(p => p.Zones.Hand.GetCards().Count() == 1);
    }

    [Fact]
    public void ALaterSeat_NeedsTheOnesBeforeIt()
    {
        var create = () => new TestGame(dave: new());

        create.Should().Throw<ArgumentException>();
    }
}
