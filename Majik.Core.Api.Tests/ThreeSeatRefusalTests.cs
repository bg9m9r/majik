using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4817 (owner decision #4885) — a card whose text names opponents is played
/// in a game of three or more seats only when every such line has a
/// three-seat proof (<see cref="ThreeSeatProofs"/>, CR 102.2, 800.4). A game
/// of two seats does not ask.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ThreeSeatRefusalTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>The cards of the pool that name opponents and that a player's
    /// game of two seats plays.</summary>
    private static readonly Lazy<IReadOnlyList<CardEntity>> PlayedAtTwoSeats = new(() =>
    {
        var naming = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(r => OpponentWording.Lines(r).Count > 0 && CardImplementation.RefusalOf(r.Name) is null)
            .ToList();
        var refused = CardPlayability.RefusedIn(naming.Select(r => r.Name), Repo).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        return naming.Where(r => !refused.Contains(r.Name)).OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    });

    /// <summary>The guard of the class: over every card a two-seat game plays
    /// and whose text names opponents, a game of three seats refuses exactly
    /// the ones with a line no three-seat test proves, and says so.</summary>
    [Fact]
    public void AtThreeSeats_ACardNamingOpponents_IsRefusedExactlyWhenALineHasNoThreeSeatProof()
    {
        var played = PlayedAtTwoSeats.Value;
        played.Should().NotBeEmpty();
        var atThree = CardPlayability.RefusedIn(played.Select(r => r.Name), Repo, seats: 3)
            .ToDictionary(r => r.Name, StringComparer.Ordinal);
        var open = played.Where(r => ThreeSeatProofs.UnprovedLines(r).Count > 0).ToList();
        output.WriteLine($"{played.Count} cards that name opponents are played at two seats; {open.Count} of them are refused at three:");
        foreach (var r in open) output.WriteLine($"  {r.Name}: {atThree.GetValueOrDefault(r.Name)?.Reason}");

        atThree.Keys.Should().BeEquivalentTo(open.Select(r => r.Name));
        foreach (var r in open)
        {
            var refusal = ThreeSeatProofs.RefusalOf(r.Name)!;
            atThree[r.Name].Should().Be(new CardPlayability.Refused(r.Name, refusal.Reason, ThreeSeatProofs.Summary));
            refusal.Reason.Should().Contain("three or more players");
        }
        // Four and five seats ask the same proof.
        CardPlayability.RefusedIn(played.Select(r => r.Name), Repo, seats: 5).Should().Equal(
            CardPlayability.RefusedIn(played.Select(r => r.Name), Repo, seats: 3));
    }

    // A creature a game casts for its printed mana with no question asked.
    private static readonly System.Text.RegularExpressions.Regex SimpleCost = new(@"^(\{[0-9WUBRG]\})+$");

    private static CardEntity? CastWithoutAQuestion(bool unprovedAtThreeSeats) =>
        PlayedAtTwoSeats.Value.FirstOrDefault(r =>
            r.TypeLine.Contains("Creature", StringComparison.Ordinal) && SimpleCost.IsMatch(r.ManaCost ?? "")
            && (ThreeSeatProofs.UnprovedLines(r).Count > 0) == unprovedAtThreeSeats);

    private static string Mana(CardEntity row) =>
        row.ManaCost!.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    private static async Task<(bool Cast, Shown Shown)> CastInAPlayersGameAsync(CardEntity row, int seats)
    {
        var game = seats switch
        {
            2 => new TestGame(playersGame: true),
            3 => new TestGame(carol: new(), playersGame: true),
            _ => new TestGame(carol: new(), dave: new(), playersGame: true),
        };
        game.Game.Players.Should().HaveCount(seats);
        var card = game.Place(game.Alice, row.Name, ZoneType.Hand);
        game.AddMana(game.Alice, Mana(row));
        var verdict = CardPlayability.Of(card);
        var seen = StateSnapshotter.Snapshot(Guid.NewGuid(), 1, Majik.Core.StateMachine.StepStateType.PreCombatMain, game.Alice,
                game.Game.Players, game.Services.Stack, viewer: game.Alice)
            .Players.Single(p => p.Id == game.Alice.Id).Hand.Cards.Single(c => c.InstanceId == card.InstanceId);
        var cast = await game.CastAsync(game.Alice, card);
        // One verdict: the game, the card's verdict and what a client is shown agree.
        verdict.IsPlayable.Should().Be(cast);
        seen.IsPlayable.Should().Be(cast);
        (card.Zone == ZoneType.Hand).Should().Be(!cast);
        return (cast, new Shown(verdict, seen.NotPlayableReason, seen.NotPlayableSummary, CardImplementation.RefusalOf(card)));
    }

    private sealed record Shown(CardPlayability.Verdict Verdict, string? SeenReason, string? SeenSummary, CardRefusal? Refusal);

    /// <summary>The rule in a game: the same card, proved in a real game but
    /// with a line that names opponents and has no three-seat proof, is cast
    /// at two seats and refused at three and at four, with the reason a
    /// client shows.</summary>
    [Fact]
    public async Task InAPlayersGame_ACardWithAnUnprovedThreeSeatLine_IsCastAtTwoSeats_AndRefusedAtThreeOrMore()
    {
        var row = CastWithoutAQuestion(unprovedAtThreeSeats: true);
        if (row is null)
        {
            // Every such line of every card a game plays is proved: the rule has no subject left.
            output.WriteLine("No card a two-seat game plays has an unproved three-seat line.");
            return;
        }
        output.WriteLine(row.Name);
        var refusal = ThreeSeatProofs.RefusalOf(row.Name)!;

        var (atTwo, two) = await CastInAPlayersGameAsync(row, seats: 2);
        atTwo.Should().BeTrue("a game of two seats does not ask for a three-seat proof");
        two.Refusal.Should().BeNull();

        foreach (var seats in new[] { 3, 4 })
        {
            var (cast, shown) = await CastInAPlayersGameAsync(row, seats);
            cast.Should().BeFalse($"a game of {seats} seats refuses a card whose opponents line is not proved at three seats");
            shown.Refusal.Should().Be(refusal);
            shown.Verdict.Should().Be(new CardPlayability.Verdict(false, refusal.Reason, ThreeSeatProofs.Summary));
            shown.SeenReason.Should().Be(refusal.Reason);
            shown.SeenSummary.Should().Be(ThreeSeatProofs.Summary, "a client shows the plain words beside the card");
        }

        // Where cards are developed and proved, three seats play it: that is how the line gets its proof.
        var proving = new TestGame(carol: new());
        var card = proving.Place(proving.Alice, row.Name, ZoneType.Hand);
        proving.AddMana(proving.Alice, Mana(row));
        (await proving.CastAsync(proving.Alice, card)).Should().BeTrue();
    }

    /// <summary>A card whose lines that name opponents are all proved at
    /// three seats is cast at three seats, and so is a card that names none.</summary>
    [Fact]
    public async Task InAPlayersGameOfThreeSeats_ACardProvedAtThreeSeats_AndACardNamingNoOpponent_AreCast()
    {
        var proved = CastWithoutAQuestion(unprovedAtThreeSeats: false);
        proved.Should().NotBeNull("some card that names opponents is proved in a game and at three seats");
        output.WriteLine(proved!.Name);
        (await CastInAPlayersGameAsync(proved, seats: 3)).Cast.Should().BeTrue();

        var silent = Repo.Search(null, implementedOnly: false, limit: int.MaxValue).OrderBy(r => r.Name, StringComparer.Ordinal)
            .Where(r => OpponentWording.Lines(r).Count == 0 && r.TypeLine.StartsWith("Creature", StringComparison.Ordinal)
                && SimpleCost.IsMatch(r.ManaCost ?? "") && CardImplementation.RefusalOf(r.Name) is null)
            .First();
        output.WriteLine(silent.Name);
        ThreeSeatProofs.RefusalOf(silent.Name).Should().BeNull();
        (await CastInAPlayersGameAsync(silent, seats: 3)).Cast.Should().BeTrue();
    }

    /// <summary>The deck check is asked for the table the deck will sit at:
    /// the same list passes for two seats and names the card for three.</summary>
    [Fact]
    public void TheDeckCheck_ForAGameOfThreeSeats_NamesTheCardWithAnUnprovedThreeSeatLine()
    {
        var row = PlayedAtTwoSeats.Value.FirstOrDefault(r => ThreeSeatProofs.UnprovedLines(r).Count > 0);
        if (row is null)
        {
            output.WriteLine("No card a two-seat game plays has an unproved three-seat line.");
            return;
        }
        var refusal = ThreeSeatProofs.RefusalOf(row.Name)!;
        List<DeckListEntry> deck = [new(row.Name, 1), new("Lightning Bolt", 1), new("Mountain", 58)];
        static bool OfTheEngine(DeckProblem p) => p.Kind is DeckProblemKind.NotPlayable or DeckProblemKind.NotImplemented;

        DeckCheck.Problems(deck, [], GameFormat.Vintage, Repo).Where(OfTheEngine).Should().BeEmpty();
        DeckCheck.Problems(deck, [], GameFormat.Vintage, Repo, seats: 2).Where(OfTheEngine).Should().BeEmpty();
        foreach (var seats in new[] { 3, 5 })
        {
            DeckCheck.Problems(deck, [], GameFormat.Vintage, Repo, seats).Where(OfTheEngine)
                .Should().ContainSingle().Which.Should().Match<DeckProblem>(p =>
                    p.Kind == DeckProblemKind.NotPlayable && p.CardName == row.Name && p.Message.Contains(refusal.Reason));
        }
        FluentActions.Invoking(() => DeckCheck.Problems(deck, [], GameFormat.Vintage, Repo, seats: 1))
            .Should().Throw<ArgumentOutOfRangeException>();
    }
}
