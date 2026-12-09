using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #4970 — CR 701.9: <see cref="DiscardChoice"/>, the one way an effect makes a
/// player discard. The discarding player's seat is asked which card; a random
/// discard (701.9b) asks nobody; a hand with no more cards than must go is
/// discarded unasked.
/// </summary>
public sealed class DiscardChoiceTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;

    private ResolutionContext Rc => new(Alice, null, null, Array.Empty<IReadOnlyList<object>>());

    private List<string> Hand(string[] names) =>
        names.Select(n => _game.Place(Alice, n, ZoneType.Hand).Name).ToList();

    private static string[] Names(IEnumerable<ICard> cards) => cards.Select(c => c.Name).ToArray();

    /// <summary>The seat answers each question with the card named, and keeps what it was offered.</summary>
    private List<string[]> Answer(params string?[] picks)
    {
        var offered = new List<string[]>();
        foreach (var pick in picks)
        {
            _game.Script(Alice).QueueFromHand(hand =>
            {
                offered.Add(Names(hand));
                return pick is null ? null : hand.First(c => c.Name == pick);
            });
        }
        return offered;
    }

    [Fact]
    public async Task ThePlayerChoosesWhichCardGoes()
    {
        Hand(["Island", "Forest", "Mountain"]);
        var offered = Answer("Forest");

        var discarded = await DiscardChoice.DiscardAsync(Rc, Alice, 1);

        Names(discarded).Should().Equal("Forest");
        offered.Should().ContainSingle().Which.Should().BeEquivalentTo(["Island", "Forest", "Mountain"]);
        Names(Alice.Zones.Graveyard.GetCards()).Should().Equal("Forest");
        Names(Alice.Zones.Hand.GetCards()).Should().BeEquivalentTo(["Island", "Mountain"]);
    }

    [Fact]
    public async Task ManyCardsAreChosenOneAfterAnother_FromWhatIsLeft()
    {
        Hand(["Island", "Forest", "Mountain"]);
        var offered = Answer("Mountain", "Island");

        var discarded = await DiscardChoice.DiscardAsync(Rc, Alice, 2);

        Names(discarded).Should().Equal("Mountain", "Island");
        offered[1].Should().BeEquivalentTo(["Island", "Forest"], "the first choice is no longer offered");
    }

    [Fact]
    public async Task AHandWithNoMoreCardsThanMustGo_IsDiscardedUnasked()
    {
        Hand(["Island", "Forest"]);
        var offered = Answer("Island");

        var discarded = await DiscardChoice.DiscardAsync(Rc, Alice, 2);

        Names(discarded).Should().BeEquivalentTo(["Island", "Forest"]);
        offered.Should().BeEmpty("CR 609.3: nothing to choose");
    }

    [Fact]
    public async Task AnEmptyHand_DiscardsNothing()
    {
        (await DiscardChoice.DiscardAsync(Rc, Alice, 3)).Should().BeEmpty();
    }

    [Fact]
    public async Task UpTo_ThePlayerMayChooseFewerOrNone()
    {
        Hand(["Island", "Forest", "Mountain"]);
        Answer((string?)null);

        var discarded = await DiscardChoice.DiscardAsync(Rc, Alice, new DiscardRule(2) { UpTo = true });

        discarded.Should().BeEmpty();
        Alice.Zones.Hand.GetCards().Should().HaveCount(3);
    }

    [Fact]
    public async Task OnlyCardsOfTheKindAreOffered()
    {
        Hand(["Island", "Grizzly Bears", "Forest"]);
        var offered = Answer("Grizzly Bears");

        await DiscardChoice.DiscardAsync(Rc, Alice, new DiscardRule(1) { Kind = c => c.Name == "Grizzly Bears" || c.Name == "Island" });

        offered.Should().ContainSingle().Which.Should().BeEquivalentTo(["Island", "Grizzly Bears"]);
    }

    [Fact]
    public async Task Unless_ThePlayerMayDiscardOneCardOfTheKindInsteadOfTwo()
    {
        Hand(["Island", "Grizzly Bears", "Forest"]);
        var offered = Answer("Grizzly Bears");

        var discarded = await DiscardChoice.DiscardAsync(
            Rc, Alice, new DiscardRule(2) { InsteadKind = c => c.Name == "Grizzly Bears" });

        Names(discarded).Should().Equal("Grizzly Bears");
        offered.Should().ContainSingle().Which.Should().Equal("Grizzly Bears");
    }

    [Fact]
    public async Task Unless_DecliningDiscardsTwoCardsOfTheirChoice()
    {
        Hand(["Island", "Grizzly Bears", "Forest"]);
        Answer((string?)null, "Forest", "Island");

        var discarded = await DiscardChoice.DiscardAsync(
            Rc, Alice, new DiscardRule(2) { InsteadKind = c => c.Name == "Grizzly Bears" });

        Names(discarded).Should().Equal("Forest", "Island");
    }

    [Fact]
    public async Task AtRandom_NobodyIsAsked_AndTheNumberOfCardsGo()
    {
        Hand(["Island", "Forest", "Mountain", "Plains"]);
        var offered = Answer("Island");

        var discarded = await DiscardChoice.DiscardAsync(Rc, Alice, new DiscardRule(2) { AtRandom = true });

        discarded.Should().HaveCount(2);
        offered.Should().BeEmpty("CR 701.9b: a random discard is chosen by no player");
        Alice.Zones.Hand.GetCards().Should().HaveCount(2);
        Alice.Zones.Graveyard.GetCards().Should().HaveCount(2);
    }
}
