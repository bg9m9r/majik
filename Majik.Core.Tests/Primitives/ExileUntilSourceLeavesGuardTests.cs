using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #4120 guard. Every implemented card whose printed text exiles something
/// "until this [permanent] leaves the battlefield" in one ability (Banishing
/// Light, Brain Maggot, Glass Casket, …) uses the one mechanism,
/// <see cref="Majik.Core.Primitives.ExileUntilSourceLeaves"/>: its factory
/// builds it, or its card definition sets <c>untilThisLeaves</c> on its
/// <c>exile_until_leaves</c> effect (which builds it). No card of the class
/// checks its own permanent's zone itself, and no card of the class keeps its
/// own leaves-the-battlefield return. The two-ability form ("When this enters,
/// exile … When this leaves, return …": Oblivion Ring) is not in the class.
/// </summary>
public sealed class ExileUntilSourceLeavesGuardTests
{
    private readonly ITestOutputHelper _out;
    public ExileUntilSourceLeavesGuardTests(ITestOutputHelper output) => _out = output;

    /// <summary>Cards of the class that do not use the mechanism yet, each
    /// with its item. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotYet = new(StringComparer.Ordinal)
    {
        ["Static Prison"] = "#4122: its factory implements a different (stasis-counter) text and exiles nothing",
    };

    private static readonly Regex UntilThisLeaves = new(
        @"\bexile\b[^.]*\buntil\s+(?:~|this\s+[a-z]+)\s+leaves\s+the\s+battlefield", RegexOptions.IgnoreCase);

    private static readonly Regex OwnZoneCheck = new(
        @"\b(?:card|source|_source)\.Zone\s*(?:!=|is\s+not)\s*ZoneType\.Battlefield");

    private static readonly Regex OwnReturn = new(
        @"ReferenceEquals\(e\.Card,\s*card\)\s*&&\s*e\.FromZone\s*==\s*ZoneType\.Battlefield");

    public static IReadOnlyList<string> Class()
    {
        var repo = new EmbeddedCardRepository();
        return repo.Search(null, implementedOnly: true, limit: 100_000)
            .Where(e => e.OracleText is { } text && UntilThisLeaves.IsMatch(SelfAsTilde(e.Name, text)))
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    private static string SelfAsTilde(string name, string text)
    {
        foreach (var face in name.Split(" // "))
        {
            text = text.Replace(face, "~").Replace(face.Split(',')[0], "~");
        }
        return text;
    }

    [Fact]
    public void EveryExileUntilThisLeaves_UsesTheOneMechanism()
    {
        var factories = Directory.EnumerateFiles(Path.Combine(CoreRoot(), "CardData", "Factories"), "*.cs")
            .Select(f => (File: f, Text: File.ReadAllText(f)))
            .SelectMany(f => Regex.Matches(f.Text, @"\[CardName\(""([^""]+)""\)\]").Select(m => (Name: m.Groups[1].Value, f.File, f.Text)))
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var definitions = Directory.EnumerateFiles(Path.Combine(CoreRoot(), "CardData", "Cards"), "*.json")
            .Select(File.ReadAllText)
            .Select(t => (Name: Regex.Match(t, @"""name""\s*:\s*""([^""]+)""").Groups[1].Value, Text: t))
            .Where(d => d.Name.Length > 0)
            .GroupBy(d => d.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Text, StringComparer.Ordinal);

        var cards = Class();
        var problems = new List<string>();
        foreach (var name in cards)
        {
            var front = name.Split(" // ")[0];
            factories.TryGetValue(front, out var factory);
            definitions.TryGetValue(front, out var definition);
            var viaFactory = factory.Text?.Contains("ExileUntilSourceLeaves.For(", StringComparison.Ordinal) == true;
            var viaDefinition = definition != null
                && Regex.IsMatch(definition, @"""untilThisLeaves""\s*:\s*true");
            var uses = viaFactory || viaDefinition;
            _out.WriteLine($"{name}: {(viaFactory ? "factory" : viaDefinition ? "definition" : "NOT USED")}");

            if (NotYet.ContainsKey(name))
            {
                if (uses) problems.Add($"{name}: uses the mechanism now; remove it from the list");
                continue;
            }
            if (!uses) problems.Add($"{name}: does not use ExileUntilSourceLeaves");
            if (factory.Text is { } text)
            {
                if (OwnZoneCheck.IsMatch(text))
                    problems.Add($"{name}: checks its own permanent's zone; the mechanism decides (CR 610.3c, 400.7)");
                if (OwnReturn.IsMatch(text))
                    problems.Add($"{name}: keeps its own leaves-the-battlefield return; the mechanism returns at once (CR 610.3)");
            }
        }

        cards.Should().Contain(new[] { "Banishing Light", "Brain Maggot", "Glass Casket", "Kitesail Freebooter", "Deep-Cavern Bat" },
            "the class is read from the printed text");
        cards.Should().NotContain(new[] { "Oblivion Ring", "Journey to Nowhere", "Tidehollow Sculler", "Detention Sphere" },
            "the two-ability form exiles for good and is not in the class");
        problems.Should().BeEmpty();
        NotYet.Keys.Except(cards).Should().BeEmpty("a listed card is in the class");
    }

    [Fact]
    public void TheDefinitionBuilder_DoesNotCheckTheSourceZoneItself()
    {
        var runtime = File.ReadAllText(Path.Combine(CoreRoot(), "CardData", "Definitions", "CardDefRuntime.cs"));
        runtime.Should().NotMatchRegex(@"untilThisLeaves\s*&&\s*card\.Zone");
        runtime.Should().Contain("ExileUntilSourceLeaves.For(card, controller)");
    }

    private static string CoreRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found"), "Majik.Core");
    }
}
