using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Decisions;
using Majik.Core.Primitives;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

public class ScryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void Peek_ReturnsTopN()
    {
        var cards = new[] { Card("A"), Card("B"), Card("C"), Card("D") };
        foreach (var c in cards) { _game.Place(_alice, c, ZoneType.Library); }

        var top2 = Fx.LookAtTopN(_alice, 2);

        top2.Select(c => c.Name).Should().Equal("A", "B");
    }

    [Fact]
    public async Task Apply_BottomsAll_LibraryReordersCorrectly()
    {
        var (a, b, c, d) = (Card("A"), Card("B"), Card("C"), Card("D"));
        foreach (var x in new[] { a, b, c, d }) { _game.Place(_alice, x, ZoneType.Library); }

        _game.Script(_alice).QueueScryDecision(new ScryAction.ScryDecision(
            ToBottom: new[] { a, b },
            TopOrder: System.Array.Empty<ICard>()));
        await ScryAction.RunAsync(_alice, 2, ResolutionContext.For(_alice, _game.Script(_alice), _game.Context(), null));

        _alice.Zones.Library.GetCards().Select(x => x.Name)
            .Should().Equal("C", "D", "A", "B");
    }

    [Fact]
    public async Task Apply_KeepsTopReorder_ReversesIfRequested()
    {
        var (a, b, c, d) = (Card("A"), Card("B"), Card("C"), Card("D"));
        foreach (var x in new[] { a, b, c, d }) { _game.Place(_alice, x, ZoneType.Library); }

        _game.Script(_alice).QueueScryDecision(new ScryAction.ScryDecision(
            ToBottom: System.Array.Empty<ICard>(),
            TopOrder: new[] { b, a }));
        await ScryAction.RunAsync(_alice, 2, ResolutionContext.For(_alice, _game.Script(_alice), _game.Context(), null)); // swap so B on top

        _alice.Zones.Library.GetCards().Select(x => x.Name)
            .Should().Equal("B", "A", "C", "D");
    }

    [Fact]
    public void Partition_MissingALookedAtCard_IsIllegal()
    {
        var a = Card("A");
        _game.Place(_alice, a, ZoneType.Library); 

        var partition = new Separate(_alice, new DecisionContext(DecisionReason.Scry), [a]);
        partition.Check(new Separation([], [])).IsLegal.Should().BeFalse();
    }

    private static Card Card(string name) => new(name, "");
}
