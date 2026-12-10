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

public class SurveilActionTests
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
    public async Task Apply_AllToGraveyard_LibraryShortenedGraveyardFilled()
    {
        var (a, b, c, d) = (Card("A"), Card("B"), Card("C"), Card("D"));
        foreach (var x in new[] { a, b, c, d }) { _game.Place(_alice, x, ZoneType.Library); }

        _game.Script(_alice).QueueSurveilDecision(new SurveilAction.SurveilDecision(
            ToGraveyard: new[] { a, b },
            TopOrder: System.Array.Empty<ICard>()));
        await SurveilAction.RunAsync(_alice, 2, ResolutionContext.For(_alice, _game.Script(_alice), _game.Context(), null));

        _alice.Zones.Library.GetCards().Select(x => x.Name).Should().Equal("C", "D");
        _alice.Zones.Graveyard.GetCards().Select(x => x.Name).Should().Equal("A", "B");
    }

    [Fact]
    public async Task Apply_PartialToGraveyard_RestStackedOnTop()
    {
        var (a, b, c, d) = (Card("A"), Card("B"), Card("C"), Card("D"));
        foreach (var x in new[] { a, b, c, d }) { _game.Place(_alice, x, ZoneType.Library); }

        _game.Script(_alice).QueueSurveilDecision(new SurveilAction.SurveilDecision(
            ToGraveyard: new[] { a },
            TopOrder: new[] { b }));
        await SurveilAction.RunAsync(_alice, 2, ResolutionContext.For(_alice, _game.Script(_alice), _game.Context(), null));

        // B stays on top, A goes to graveyard, then C, D follow
        _alice.Zones.Library.GetCards().Select(x => x.Name).Should().Equal("B", "C", "D");
        _alice.Zones.Graveyard.GetCards().Select(x => x.Name).Should().Equal("A");
    }

    [Fact]
    public async Task Apply_ZeroToGraveyard_ReordersTopOnly()
    {
        var (a, b, c, d) = (Card("A"), Card("B"), Card("C"), Card("D"));
        foreach (var x in new[] { a, b, c, d }) { _game.Place(_alice, x, ZoneType.Library); }

        _game.Script(_alice).QueueSurveilDecision(new SurveilAction.SurveilDecision(
            ToGraveyard: System.Array.Empty<ICard>(),
            TopOrder: new[] { b, a }));
        await SurveilAction.RunAsync(_alice, 2, ResolutionContext.For(_alice, _game.Script(_alice), _game.Context(), null)); // swap so B on top

        _alice.Zones.Library.GetCards().Select(x => x.Name).Should().Equal("B", "A", "C", "D");
        _alice.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    [Fact]
    public void Partition_MissingALookedAtCard_IsIllegal()
    {
        var a = Card("A");
        _game.Place(_alice, a, ZoneType.Library); 

        var partition = new Separate(_alice, new DecisionContext(DecisionReason.Surveil), [a]);
        partition.Check(new Separation([], [])).IsLegal.Should().BeFalse();
    }

    [Fact]
    public void Peek_NLargerThanLibrary_ReturnsAvailable()
    {
        var a = Card("A");
        _game.Place(_alice, a, ZoneType.Library); 

        var top = Fx.LookAtTopN(_alice, 5);
        top.Select(c => c.Name).Should().Equal("A");
    }

    private static Card Card(string name) => new(name, "");
}
