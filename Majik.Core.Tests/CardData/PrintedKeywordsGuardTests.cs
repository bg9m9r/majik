using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Game;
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
            // #3871 — a printed prowess has exactly one trigger, and it pumps
            // on the game's layers service (not a factory's throwaway one).
            if (card is Creature && printed.Any(k => k.Name == "Prowess")
                && card.Abilities.OfType<TriggeredAbility>().Count(t => t.KeywordName == "Prowess"
                    && Majik.Core.Keywords.ProwessFactory.PumpsOn(t, s.Effects)) != 1)
                problems.Add("prowess trigger not on the game's layers service");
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

    /// <summary>
    /// #3871 — a line is a keyword line only when EVERY part of it is a
    /// keyword (CR 702.1). Each of these has a part that is a keyword and a
    /// part that is not, or grants keywords to something else, so none of
    /// them gives the card a keyword.
    /// </summary>
    [Theory]
    // Anthems: the keywords belong to other creatures (CR 611.3, 613.1f).
    [InlineData("Creatures you control have flying, vigilance, and lifelink.")]
    [InlineData("Other Humans you control get +1/+1 and have vigilance, menace, and haste.")]
    // Conditional statics: "has X as long as" is not the keyword (CR 702.1).
    [InlineData("This creature has flying, haste, and trample as long as you control an artifact.")]
    [InlineData("As long as it's your turn, this creature has first strike, trample, and haste.")]
    // Equipment and Auras grant to the creature they're attached to (CR 301.5, 303.4).
    [InlineData("Equipped creature has flying, first strike, and lifelink.")]
    [InlineData("Enchanted creature gets +2/+2 and has trample, haste, and vigilance.")]
    // Ability words (CR 207.2c) followed by an ability that mentions keywords.
    [InlineData("Metalcraft — This creature has flying, lifelink, and vigilance as long as you control three or more artifacts.")]
    [InlineData("Landfall — Whenever a land you control enters, this creature gains haste, trample, and menace until end of turn.")]
    // Quoted grants: the quoted keyword is the other object's (CR 113.2c).
    [InlineData("Creature tokens you control have \"Flying\", haste, and \"Menace\".")]
    [InlineData("Each other creature you control has \"Ward {1}\", vigilance, and trample.")]
    // Keyword lists inside activated and triggered abilities (CR 602.1, 603.1).
    [InlineData("{1}{W}: This creature gains flying, vigilance, and lifelink until end of turn.")]
    [InlineData("{T}: Target creature gains flying, haste, and menace until end of turn.")]
    [InlineData("Whenever this creature attacks, it gains deathtouch, lifelink, and menace until end of turn.")]
    [InlineData("When this creature enters, target creature you control gains indestructible, hexproof, and haste until end of turn.")]
    public void Parse_RejectsALineThatIsNotAllKeywords(string oracle)
    {
        PrintedKeywordLines.Parse(oracle).Select(k => k.Printed).Should().BeEmpty();
    }

    /// <summary>#3871 — keywords under a level band (CR 711.2) or a station
    /// threshold (CR 721) apply only at that level; reading stops there.</summary>
    [Theory]
    [InlineData("Level up {1}{W}\nLEVEL 2-6\n3/3\nFirst strike\nLEVEL 7+\n4/4\nDouble strike", "Level up {1}{W}")]
    [InlineData("Flying\nLevel up {2}\nLEVEL 4+\n6/6\nTrample, haste", "Flying|Level up {2}")]
    [InlineData("Station (Tap another creature you control: Put charge counters equal to its power on this Spacecraft. Station only as a sorcery.)\nSTATION 7+\nFlying, vigilance\n5/5", "Station")]
    public void Parse_StopsAtALevelOrStationBand(string oracle, string expected)
    {
        string.Join("|", PrintedKeywordLines.Parse(oracle).Select(k => k.Printed)).Should().Be(expected);
    }

    /// <summary>#3871 — a reader that models only part of a keyword (rebound:
    /// the exile without the upkeep recast, CR 702.88a) acts only on a marker
    /// a factory typed, never on one bound from the card data.</summary>
    [Fact]
    public void APartialKeywordReader_IgnoresAMarkerFromTheCardData()
    {
        var owner = new Player("Alice");
        var fromData = NamedCardFactory.Create("Lightning Bolt", owner);
        fromData.AddAbility(new KeywordAbility("Rebound", fromData, owner) { FromCardData = true });
        var typed = NamedCardFactory.Create("Lightning Bolt", owner);
        typed.AddAbility(new KeywordAbility("Rebound", typed, owner));

        KeywordMarkers.HasFactoryMarker(fromData, "Rebound").Should().BeFalse();
        KeywordMarkers.HasFactoryMarker(typed, "Rebound").Should().BeTrue();
        KeywordMarkers.IsLabelOnly(fromData, fromData.Abilities.OfType<KeywordAbility>().Single()).Should().BeTrue(
            "nothing reads or builds rebound from a marker bound from the card data");
        var flying = new KeywordAbility("Flying", fromData, owner) { FromCardData = true };
        KeywordMarkers.IsLabelOnly(fromData, flying).Should().BeFalse("combat reads flying from the marker");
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
