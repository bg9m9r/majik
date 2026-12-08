using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4889 — every printed line of a card with a definition that is wholly
/// "create N predefined tokens" (a spell's instruction, or what a permanent
/// does when it enters), played in a real game. What the token is and does is
/// <see cref="PredefinedTokenFamilyInAGameTests"/>; together they are the
/// <c>family:&lt;token&gt;(you;N)</c> proof of the card's done record, with
/// <c>;this enters</c> for what a permanent does when it enters (the form of
/// the keyword action families, #4888).
/// </summary>
public sealed class PredefinedTokenLinesInAGameTests
{
    public sealed record TokenLine(string Card, int Line, PredefinedToken Token, int Count, bool IsSpell)
    {
        public string Citation =>
            $"{CardRecords.FamilyProofPrefix}{Token.FamilyName}(you;{Count}{(IsSpell ? "" : ";this enters")})";
    }

    private static readonly string[] Numbers = ["a", "two", "three", "four"];

    private static readonly Regex Creates = new(
        @"^(?<enters>When this (creature|artifact|enchantment) enters, c|C)reate (?<n>a|two|three|four) (?<token>"
        + string.Join("|", PredefinedToken.All.Select(t => t.Name)) + @") tokens?\.$",
        RegexOptions.Compiled);

    private static readonly Lazy<IReadOnlyList<TokenLine>> All = new(() =>
        // A card another rule refuses cannot be cast: no game proves it.
        CardRecords.CardsWithADefinition()
            .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
            .SelectMany(Of)
            .OrderBy(l => l.Card, StringComparer.Ordinal).ThenBy(l => l.Line).ToList());

    private static IEnumerable<TokenLine> Of(CardEntity row)
    {
        if (row.Name.Contains(" // ", StringComparison.Ordinal)) yield break;
        var spell = row.TypeLine.Contains("Instant", StringComparison.Ordinal)
            || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal);
        foreach (var (line, text) in DeckValidation.DeckValidation.Lines(row))
        {
            var match = Creates.Match(text);
            // A bare "Create …" is the whole instruction only on a spell.
            if (!match.Success || match.Groups["enters"].Value == "C" && !spell) continue;
            yield return new TokenLine(row.Name, line, PredefinedToken.Named(match.Groups["token"].Value),
                Array.IndexOf(Numbers, match.Groups["n"].Value) + 1, spell);
        }
    }

    /// <summary>Every such line.</summary>
    public static IReadOnlyList<TokenLine> Claims() => All.Value;

    public static TheoryData<string, int> Lines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in Claims()) data.Add(line.Card, line.Line);
        return data;
    }

    [Theory]
    [MemberData(nameof(Lines))]
    public async Task ACardWhoseWholeLineCreatesThem_CreatesThem(string card, int line)
    {
        var claim = Claims().Single(l => l.Card == card && l.Line == line);
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: PayingLands(new EmbeddedCardRepository().GetByName(card)!.ManaCost)),
            new Seat());
        var cast = t.In(t.Alice, ZoneType.Hand, card);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cast)));

        t.Problems.Should().BeEmpty();
        cast.Zone.Should().Be(claim.IsSpell ? ZoneType.Graveyard : ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken)
            .Should().HaveCount(claim.Count)
            .And.OnlyContain(p => p.Name == claim.Token.Name && p.Controller == t.Alice && p.Owner == t.Alice);
        t.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().BeEmpty("the line only creates tokens");
        t.Alice.LifeTotal.Should().Be(20);
        t.Bob.LifeTotal.Should().Be(20);
    }

    private static readonly Dictionary<string, string> BasicFor = new()
    {
        ["W"] = "Plains", ["U"] = "Island", ["B"] = "Swamp", ["R"] = "Mountain", ["G"] = "Forest",
    };

    private static string[] PayingLands(string? manaCost) =>
        Regex.Matches(manaCost ?? "", @"\{([^}]+)\}").SelectMany(m =>
            int.TryParse(m.Groups[1].Value, out var generic)
                ? Enumerable.Repeat("Wastes", generic)
                : [BasicFor.GetValueOrDefault(m.Groups[1].Value, "Wastes")]).ToArray();
}
