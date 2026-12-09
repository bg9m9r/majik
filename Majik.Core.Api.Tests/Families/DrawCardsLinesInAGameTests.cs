using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Events;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of an instant's or sorcery's printed line
/// that is wholly "Draw a card." or "Draw N cards." (CR 121). Every card with
/// a definition that prints the line is cast in a real game: its caster draws
/// exactly that many cards, one at a time from the top of their library
/// (CR 121.2), and nobody else draws; with fewer cards in the library the
/// caster draws what is there and loses the game the next time state-based
/// actions are checked (CR 704.5b). The citation is
/// <c>family:draw-cards(3)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class DrawCardsLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("draw-cards", Read, NotYet);

    private static readonly Dictionary<string, int> Counts = new()
    {
        ["a card"] = 1, ["two cards"] = 2, ["three cards"] = 3, ["four cards"] = 4, ["five cards"] = 5,
    };

    /// <summary>The number of cards for "Draw a card." / "Draw N cards." on an instant or sorcery; else null.</summary>
    public static string? Read(CardEntity row, string text) =>
        SpellLines.IsInstantOrSorcery(row)
        && Regex.Match(text, @"^Draw ([a-z ]+)\.$", RegexOptions.CultureInvariant) is { Success: true } m
        && Counts.TryGetValue(m.Groups[1].Value, out var n)
            ? n.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;

    private static readonly string[] Library = ["Forest", "Island", "Swamp", "Mountain", "Plains", "Wastes", "Memnite"];

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryDrawCardsLine_DrawsExactlyThatManyFromTheTopOfItsCastersLibrary(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var n = Family.LinesOf(name).Sum(l => int.Parse(l.Parameters, System.Globalization.CultureInfo.InvariantCulture));

        using (var game = new TestGame(alice: new(Deck: Library), bob: new(Deck: Library)))
        {
            var card = SpellLines.InHandWithItsMana(game, row);
            var top = game.Alice.Zones.Library.GetCards().Take(n).ToList();
            top.Select(c => c.Name).Should().Equal(Library.Take(n));
            var drawn = game.Record<CardDrawnEvent>();
            OtherLines.Answer(game, row);

            (await game.CastAsync(game.Alice, card)).Should().BeTrue($"{name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
            game.Alice.Zones.Hand.GetCards().Should().BeEmpty("nothing is drawn before the spell resolves");
            await game.ResolveAsync();

            drawn.Should().HaveCount(n, $"{name} draws {n}, one card at a time (CR 121.2)");
            drawn.Should().OnlyContain(d => d.Player == game.Alice);
            game.Alice.Zones.Hand.GetCards().Should().Equal(top, $"the {n} cards from the top of the library, in order");
            game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length - n);
            game.Alice.Zones.Library.GetCards().First().Name.Should().Be(Library[n]);
            game.Bob.Zones.Hand.GetCards().Should().BeEmpty("only its caster draws");
            game.Bob.Zones.Library.GetCards().Should().HaveCount(Library.Length);
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
            SpellLines.HasResolved(game, card, row);
        }

        // One card short: the caster draws what is there and has drawn from an empty library (CR 121.4, 704.5b).
        using (var game = new TestGame(alice: new(Deck: Library.Take(n - 1).ToArray()), bob: new(Deck: Library)))
        {
            var card = SpellLines.InHandWithItsMana(game, row);
            OtherLines.Answer(game, row);
            (await game.CastAsync(game.Alice, card)).Should().BeTrue();
            await game.ResolveAsync();
            game.Alice.Zones.Hand.GetCards().Should().HaveCount(n - 1);
            game.CheckStateBasedActions();
            game.Alice.HasLost.Should().BeTrue($"{name}'s caster drew from a library with no cards (CR 704.5b)");
            game.Bob.HasLost.Should().BeFalse();
        }
    }
}
