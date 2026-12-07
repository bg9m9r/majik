using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// The start of a game of two to five players, played from the shuffle by the
/// game's own driver: who draws on their first turn (CR 103.8a, 103.8c), what a
/// mulligan costs (CR 103.5, 103.5c), the order of mulligans, opening-hand
/// actions and turns (CR 103.5, 103.6, 103.1) and the seating (CR 806.3). The
/// rules that depend on the number of players read the number that began the
/// game (CR 800.1).
/// </summary>
public class MultiplayerStartTests
{
    private const int DeckSize = 20;

    /// <summary>One basic land per seat, so a card's name says whose deck it came from.</summary>
    private static readonly string[] Lands = ["Plains", "Island", "Swamp", "Mountain", "Forest"];

    private static TestSeat Deck(int seat) => new(Deck: Enumerable.Repeat(Lands[seat], DeckSize).ToArray());

    private static TestGame Table(int seats, int? seatingSeed = null) => new(
        alice: Deck(0),
        bob: Deck(1),
        carol: seats > 2 ? Deck(2) : null,
        dave: seats > 3 ? Deck(3) : null,
        erin: seats > 4 ? Deck(4) : null,
        seatingSeed: seatingSeed);

    private static int HandOf(Player player) => player.Zones.Hand.GetCards().Count();

    private static int LibraryOf(Player player) => player.Zones.Library.GetCards().Count();

    // ── The first draw (CR 103.8a, 103.8c) ──────────────────────────────

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(5, 1)]
    public async Task TheStartingPlayer_DrawsOnTurnOne_OnlyInAGameMoreThanTwoBegan(int seats, int drawn)
    {
        using var game = Table(seats);
        var draws = game.Record<CardDrawnEvent>();

        await game.PlayFromStartAsync(game.Alice, turns: 1);

        draws.Count(d => ReferenceEquals(d.Player, game.Alice)).Should().Be(drawn,
            "CR 103.8a: with two players the one who plays first skips that draw; CR 103.8c: with more nobody does");
        // The library says it too (a hand of eight is discarded to seven at cleanup).
        LibraryOf(game.Alice).Should().Be(DeckSize - 7 - drawn);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task EveryOtherPlayer_DrawsOnTheirFirstTurn(int seats)
    {
        using var game = Table(seats);
        var draws = game.Record<CardDrawnEvent>();

        // One turn each, starting with the second seat.
        await game.PlayFromStartAsync(game.Bob, turns: seats);

        foreach (var player in game.Players.Where(p => !ReferenceEquals(p, game.Bob)))
        {
            draws.Count(d => ReferenceEquals(d.Player, player)).Should().Be(1, $"{player.Name} did not play first");
        }
    }

    [Fact]
    public async Task TheFirstDraw_FollowsThePlayersThatBeganTheGame_NotThoseStillInIt()
    {
        // CR 800.1 — three began; one is gone before the first turn.
        using var game = Table(3);
        var draws = game.Record<CardDrawnEvent>();
        game.Carol.MarkLost();

        await game.PlayFromStartAsync(game.Alice, turns: 1);

        draws.Count(d => ReferenceEquals(d.Player, game.Alice)).Should().Be(1, "CR 103.8c");
    }

    // ── Mulligans (CR 103.5, 103.5c) ────────────────────────────────────

    [Theory]
    [InlineData(2, 6)]
    [InlineData(3, 7)]
    [InlineData(4, 7)]
    [InlineData(5, 7)]
    public async Task TheFirstMulligan_IsFree_OnlyInAGameMoreThanTwoBegan(int seats, int kept)
    {
        using var game = Table(seats);
        var bob = game.Script(game.Bob);
        bob.QueueMulligan(MulliganDecision.Mulligan);
        bob.QueueMulligan(MulliganDecision.Keep);
        // Only a mulligan that costs a card asks for one.
        if (kept < 7) bob.QueueCardsToBottom(hand => hand.Take(7 - kept).ToList());

        await game.PlayFromStartAsync(game.Alice, turns: 0);

        HandOf(game.Bob).Should().Be(kept, "CR 103.5c: the first mulligan is free in a multiplayer game, and only there");
        LibraryOf(game.Bob).Should().Be(DeckSize - kept);
        foreach (var keeper in game.Players.Where(p => !ReferenceEquals(p, game.Bob)))
        {
            HandOf(keeper).Should().Be(7);
        }
    }

    [Theory]
    [InlineData(2, 5)]
    [InlineData(3, 6)]
    [InlineData(4, 6)]
    public async Task ASecondMulligan_CostsACard(int seats, int kept)
    {
        using var game = Table(seats);
        var alice = game.Script(game.Alice);
        alice.QueueMulligan(MulliganDecision.Mulligan);
        alice.QueueMulligan(MulliganDecision.Mulligan);
        alice.QueueMulligan(MulliganDecision.Keep);
        var asked = 0;
        alice.QueueCardsToBottom(hand =>
        {
            asked = 7 - kept;
            return hand.Take(asked).ToList();
        });

        await game.PlayFromStartAsync(game.Alice, turns: 0);

        HandOf(game.Alice).Should().Be(kept, "CR 103.5: each mulligan after the free ones puts one card on the bottom");
        asked.Should().Be(7 - kept);
        LibraryOf(game.Alice).Should().Be(DeckSize - kept);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    public async Task Mulligans_AreTakenInTurnOrder_FromTheStartingPlayer(int seats, int startingSeat)
    {
        using var game = Table(seats);
        foreach (var player in game.Players)
        {
            game.Script(player).QueueMulligan(MulliganDecision.Mulligan);
            game.Script(player).QueueMulligan(MulliganDecision.Keep);
            game.Script(player).QueueCardsToBottom(hand => hand.Take(1).ToList());
        }
        var shuffles = game.Record<LibraryShuffledEvent>();

        await game.PlayFromStartAsync(game.Players[startingSeat], turns: 0);

        shuffles.Where(s => s.Reason == "mulligan").Select(s => s.Player.Name)
            .Should().Equal(TurnOrder(game, startingSeat, seats), "CR 103.5: starting with the starting player, in turn order");
    }

    // ── Opening-hand actions (CR 103.6) ─────────────────────────────────

    [Fact]
    public async Task OpeningHandActions_AreInTurnOrder_FromTheStartingPlayer_AtFourSeats()
    {
        using var game = Table(4);
        var checks = game.Record<OpeningHandCheckEvent>();

        await game.PlayFromStartAsync(game.Carol, turns: 0);

        checks.Select(c => c.Player.Name).Should().Equal("Carol", "Dave", "Alice", "Bob");
        checks.Should().OnlyContain(c => c.OpeningHand.Count == 7);
    }

    // ── Turn order (CR 103.1, 101.4) ────────────────────────────────────

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Turns_PassRoundAllSeats_FromTheStartingPlayer(int seats)
    {
        using var game = Table(seats);
        var turns = game.Record<TurnStartedEvent>();

        var result = await game.PlayFromStartAsync(game.Bob, turns: 2 * seats);

        result.StartingPlayer.Should().BeSameAs(game.Bob);
        turns.Select(t => t.Player.Name).Should().Equal(TurnOrder(game, 1, 2 * seats));
        turns.Select(t => t.TurnNumber).Should().Equal(Enumerable.Range(1, 2 * seats));
    }

    private static IEnumerable<string> TurnOrder(TestGame game, int startingSeat, int turns) =>
        Enumerable.Range(0, turns).Select(i => game.Players[(startingSeat + i) % game.Players.Count].Name);

    // ── Seating (CR 806.3) ──────────────────────────────────────────────

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void Seating_IsAsListed_WhenTheSetupDrawsNone(int seats)
    {
        using var game = Table(seats);

        game.Players.Select(p => p.Name).Should().Equal(new[] { "Alice", "Bob", "Carol", "Dave", "Erin" }.Take(seats));
        game.Game.PlayersAsSetUp.Should().Equal(game.Players);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Seating_IsDrawnAtRandom_ForASeed(int seats)
    {
        var listed = new[] { "Alice", "Bob", "Carol", "Dave", "Erin" }.Take(seats).ToArray();

        var seatings = Enumerable.Range(0, 24).Select(seed => Seating(seats, seed)).ToList();

        seatings.Should().OnlyContain(s => s.Order.Split(',', StringSplitOptions.None).OrderBy(n => n).SequenceEqual(listed),
            "every player is seated once");
        seatings.Select(s => s.Order).Distinct().Count().Should().BeGreaterThan(2, "CR 806.3: the seating is random");
        seatings.Should().OnlyContain(s => s.Order == Seating(seats, s.Seed).Order, "the same seed seats the same way");
    }

    private static (int Seed, string Order) Seating(int seats, int seed)
    {
        using var game = Table(seats, seatingSeed: seed);
        return (seed, string.Join(',', game.Players.Select(p => p.Name)));
    }

    [Fact]
    public async Task ADrawnSeating_KeepsEachPlayersDeck_AndIsTheTurnOrder()
    {
        // A seed whose seating is not the listed order.
        var seed = Enumerable.Range(0, 24).First(s => Seating(4, s).Order != "Alice,Bob,Carol,Dave");
        using var game = Table(4, seatingSeed: seed);
        var turns = game.Record<TurnStartedEvent>();

        game.Game.PlayersAsSetUp.Select(p => p.Name).Should().Equal("Alice", "Bob", "Carol", "Dave");
        for (var seat = 0; seat < 4; seat++)
        {
            game.Game.PlayersAsSetUp[seat].Zones.Library.GetCards().Should().OnlyContain(c => c.Name == Lands[seat]);
        }

        await game.PlayFromStartAsync(game.Players[0], turns: 4);

        turns.Select(t => t.Player.Name).Should().Equal(game.Players.Select(p => p.Name), "CR 103.1: turn order follows the seats");
    }

    [Fact]
    public void ADrawnSeating_KeepsEachSeatsCommanderAndLife_InACommanderGame()
    {
        // CR 903.6, 903.7 — the commander and the life total are the seat's:
        // they go wherever the seating puts the player.
        string[] commanders =
            ["Isamaru, Hound of Konda", "Ragavan, Nimble Pilferer", "Thalia, Guardian of Thraben", "Kari Zev, Skyship Raider"];
        TestGame Seated(int? seed) => new(
            format: Majik.Core.Rules.GameFormat.Commander,
            alice: new(Life: 25, Deck: ["Plains"], Commanders: [commanders[0]]),
            bob: new(Deck: ["Island"], Commanders: [commanders[1]]),
            carol: new(Deck: ["Swamp"], Commanders: [commanders[2]]),
            dave: new(Deck: ["Mountain"], Commanders: [commanders[3]]),
            seatingSeed: seed);
        string Order(int seed)
        {
            using var drawn = Seated(seed);
            return string.Join(',', drawn.Players.Select(p => p.Name));
        }
        var seed = Enumerable.Range(0, 24).First(s => Order(s) != "Alice,Bob,Carol,Dave");
        using var game = Seated(seed);

        for (var seat = 0; seat < 4; seat++)
        {
            var player = game.Game.PlayersAsSetUp[seat];
            game.CommandersOf(player).Select(c => c.Name).Should().Equal(commanders[seat]);
            player.Zones.Library.GetCards().Select(c => c.Name).Should().Equal(Lands[seat]);
            player.LifeTotal.Should().Be(seat == 0 ? 25 : 40);
        }
    }

    // ── The rules live on the game (CR 800.1) ───────────────────────────

    [Theory]
    [InlineData(2, true, 0)]
    [InlineData(3, false, 1)]
    [InlineData(5, false, 1)]
    public void AGame_HasTheStartRules_OfTheNumberOfPlayersThatBeganIt(int seats, bool skipsFirstDraw, int freeMulligans)
    {
        using var game = Table(seats);

        game.Game.Start.Should().Be(new StartRules(skipsFirstDraw, freeMulligans));
    }

    [Fact]
    public void ASimulatedCopy_HasItsSourcesStartRules()
    {
        using var game = Table(3);

        var (copy, _) = GameBuilder.BuildCopy(game.Players);

        copy.Start.Should().Be(StartRules.Multiplayer);
        copy.Options.StartRules.Should().Be(StartRules.Multiplayer, "the copy does not count its own players");
    }
}
