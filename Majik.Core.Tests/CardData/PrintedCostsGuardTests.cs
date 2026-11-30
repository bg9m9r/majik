using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3829 — a card's mana cost is the card data's (CR 202.1). Every implemented
/// card is built the way a game builds it (one <see cref="GameFacade"/>, named
/// factories routed) and its mana cost must equal its printed cost: the front
/// face's for a double-faced, modal or adventure card. A split card's cost off
/// the stack is both halves' (CR 709.4b) and is checked against both.
/// </summary>
public sealed class PrintedCostsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static readonly Regex Symbol = new(@"\{[^}]+\}");

    /// <summary>The symbols of a cost, as a sorted multiset ("{U}{R}{W}" and
    /// "{W}{U}{R}" are the same cost).</summary>
    internal static string Canonical(string? cost)
    {
        var symbols = Symbol.Matches(cost ?? "").Select(m => m.Value.ToUpperInvariant()).ToList();
        var generic = symbols.Select(s => int.TryParse(s.Trim('{', '}'), out var n) ? n : 0).Sum();
        var rest = symbols.Where(s => !int.TryParse(s.Trim('{', '}'), out _)).OrderBy(s => s, StringComparer.Ordinal);
        return (generic > 0 ? $"{{{generic}}}" : "") + string.Concat(rest);
    }

    /// <summary>The comparison keeps every symbol: a Phyrexian or hybrid pip is
    /// not its plain colour (CR 107.4e-f), and only the order of symbols and
    /// the split of generic mana are ignored.</summary>
    [Theory]
    [InlineData("{R/P}", "{R}", false)]
    [InlineData("{1}{B/P}{B/P}", "{1}{B}{B}", false)]
    [InlineData("{B/R}{B/R}", "{B}{R}", false)]
    [InlineData("{2/W}", "{2}{W}", false)]
    [InlineData("{W}{U}{R}", "{U}{R}{W}", true)]
    [InlineData("{1}{1}{G}", "{2}{G}", true)]
    public void Canonical_KeepsEverySymbol(string a, string b, bool same)
        => (Canonical(a) == Canonical(b)).Should().Be(same);

    [Fact]
    public void EveryImplementedCard_IsBuiltWithItsPrintedManaCost()
    {
        var entities = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(c => c.IsImplemented).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        var shells = entities.Select(e => DeckCardShellBuilder.Build(e)).ToList();
        var facade = GameFacade.Create("Alice", "Bob", shells, Array.Empty<ICard>(),
            cardRepo: Repo, routeThroughNamedFactories: true);
        var built = facade.Alice.Zones.GetZone(ZoneType.Library).GetCards()
            .GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First());

        var wrong = new List<string>();
        foreach (var e in entities)
        {
            if (!built.TryGetValue(e.Name, out var card)) continue;
            // A card whose data has no cost (a double-faced card stored without
            // one) has nothing to compare.
            if (string.IsNullOrEmpty(e.ManaCost)) continue;
            var faces = e.ManaCost.Split(" // ");
            var printed = card is Card { SplitSpec: not null } ? string.Concat(faces) : faces[0];
            // "1G" is not a cost: every symbol is in braces (CR 107.4).
            if (Canonical(card.ManaCost) != Canonical(printed) || Symbol.Replace(card.ManaCost ?? "", "").Length > 0)
                wrong.Add($"{e.Name}\t{card.ManaCost}\t{printed}");
        }
        foreach (var w in wrong) output.WriteLine(w);
        wrong.Should().BeEmpty("a card's mana cost is the card data's (CR 202.1); a factory does not restate it");
    }
}
