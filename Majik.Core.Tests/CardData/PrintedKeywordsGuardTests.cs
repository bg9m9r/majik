using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3839 — the class guard. Every card has the keyword abilities it prints
/// (CR 702), read from the card data, with their printed parameters. On main
/// the embedded seed carried no keyword list, so a card had only the keyword
/// markers its factory typed by hand.
/// </summary>
public sealed class PrintedKeywordsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Implemented cards whose built keywords still differ from the
    /// card data, each with the issue that tracks it. May only shrink.</summary>
    private static readonly Dictionary<string, string> KnownMismatches = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public void EveryImplementedCard_HasThePrintedKeywordsOfItsCardData()
    {
        var withKeywords = 0;
        var missingBefore = 0;
        var noOracleText = 0;
        var mismatches = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var gainedByKeyword = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            var entity = Repo.GetByName(name);
            if (entity is null) continue;
            if (string.IsNullOrEmpty(entity.OracleText)) noOracleText++;
            var printed = KeywordBinder.PrintedKeywords(entity);
            if (printed.Count == 0) continue;
            withKeywords++;

            using var scope = CastingRestrictions.PushScope();
            using var activation = ActivatedAbilityRestrictions.PushScope();
            var owner = new Player("Alice");
            var opponent = new Player("Bob");
            var s = GameServices.Scratch(() => new[] { owner, opponent });
            var card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);

            var factoryOnly = NamedCardFactory.Create(name, new Player("Carol"));
            var gained = printed.Where(k => Missing(factoryOnly, k)).ToList();
            if (gained.Count > 0) missingBefore++;
            foreach (var k in gained) gainedByKeyword[k.Name] = gainedByKeyword.GetValueOrDefault(k.Name) + 1;
            if (gained.Count > 0) output.WriteLine($"GAINED {name}: {string.Join(", ", gained.Select(k => k.Printed))}");

            var problems = printed.Where(k => Missing(card, k)).Select(k => k.Printed).ToList();
            problems.AddRange(card.Abilities.OfType<TriggeredAbility>()
                .Where(t => t.KeywordName != null)
                .GroupBy(t => t.KeywordName!, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => $"{g.Key} trigger x{g.Count()}"));
            if (problems.Count > 0) mismatches[name] = string.Join("; ", problems);
        }

        output.WriteLine($"CLASS implemented cards printing keywords: {withKeywords}; missing one before the fix (factory only): {missingBefore}; implemented rows with no oracle text: {noOracleText}; mismatched now: {mismatches.Count}");
        foreach (var (n, p) in mismatches) output.WriteLine($"MISMATCH {n}: {p}");
        output.WriteLine("GAINED BY KEYWORD " + string.Join(", ", gainedByKeyword.OrderByDescending(p => p.Value).Select(p => $"{p.Key} {p.Value}")));

        withKeywords.Should().BeGreaterThan(300, "the scan must reach the class");
        mismatches.Keys.Except(KnownMismatches.Keys).Should().BeEmpty(
            "every card has the keyword abilities it prints (CR 702)");
        KnownMismatches.Keys.Except(mismatches.Keys).Should().BeEmpty("a fixed card must leave the known list");
    }

    private static bool Missing(ICard card, PrintedKeyword k) =>
        !card.Abilities.OfType<KeywordAbility>().Any(m =>
            string.Equals(m.Keyword, k.Name, StringComparison.OrdinalIgnoreCase)
            && (k.Arg is null || m.Arg == k.Arg));

    [Fact]
    public void PoolInventory_ByKeyword()
    {
        var byName = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rows = 0;
        foreach (var entity in Repo.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            var printed = PrintedKeywordLines.Parse(entity.OracleText);
            if (printed.Count == 0) continue;
            rows++;
            foreach (var k in printed)
            {
                var key = k.Name.StartsWith("Protection from", StringComparison.Ordinal) ? "Protection"
                    : k.Name.StartsWith("Hexproof from", StringComparison.Ordinal) ? "Hexproof from" : k.Name;
                byName[key] = byName.GetValueOrDefault(key) + 1;
            }
        }
        output.WriteLine($"POOL rows printing a keyword: {rows}");
        foreach (var (n, c) in byName.OrderByDescending(p => p.Value)) output.WriteLine($"  {n}: {c}");
        rows.Should().BeGreaterThan(5000);
    }

    [Theory]
    [InlineData("Flying, first strike, lifelink, protection from Demons and from Dragons",
        "Flying|First strike|Lifelink|Protection from Demons and from Dragons")]
    [InlineData("Sacrifice an artifact: Put a +1/+1 counter on this creature.\nModular 1 (This creature enters with a +1/+1 counter on it.)",
        "Modular 1")]
    [InlineData("Flash\nWard {2}\nWhen this creature enters, draw a card.", "Flash|Ward {2}")]
    [InlineData("Ward—Pay 3 life.", "Ward—Pay 3 life")]
    [InlineData("Flying, haste\nEscape—{2}{R}{R}, Exile three other cards from your graveyard. (You may cast this card from your graveyard for its escape cost.)",
        "Flying|Haste|Escape—{2}{R}{R}, Exile three other cards from your graveyard")]
    [InlineData("Annihilator 2", "Annihilator 2")]
    [InlineData("Hexproof from black\nTrample", "Hexproof from black|Trample")]
    [InlineData("Affinity for artifacts\nFlying", "Affinity for artifacts|Flying")]
    [InlineData("Equip {2}", "Equip {2}")]
    [InlineData("Swampcycling {2}", "Swampcycling {2}")]
    [InlineData("Kicker {1}{G}\nWhen this enters, if it was kicked, draw a card.", "Kicker {1}{G}")]
    [InlineData("Flying creatures you control get +1/+1.", "")]
    [InlineData("Haste\nThis creature attacks each combat if able.", "Haste")]
    [InlineData("Level up {2}\nLEVEL 1-3\n2/2\nFlying", "Level up {2}")]
    public void Parse_ReadsKeywordLinesOnly(string oracle, string expected)
    {
        string.Join("|", PrintedKeywordLines.Parse(oracle).Select(k => k.Printed)).Should().Be(expected);
    }

    [Theory]
    [InlineData("Modular 1", 1)]
    [InlineData("Ward {2}", 2)]
    [InlineData("Annihilator 2", 2)]
    public void Parse_KeepsTheNumber(string oracle, int arg)
    {
        PrintedKeywordLines.Parse(oracle).Single().Arg.Should().Be(arg);
    }
}
