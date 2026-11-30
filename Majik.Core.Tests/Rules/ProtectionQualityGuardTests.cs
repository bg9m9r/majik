using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Rules;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #3892 — protection is ONE mechanism (CR 702.16). Every implemented card
/// that prints protection is bound from its card data
/// (<see cref="KeywordBinder"/>) to qualities the model reads, and no factory
/// hand-wires a <c>ProtectionAbility</c> for a printed keyword. Every quality a
/// factory grants as a literal ("red", "artifacts") is one the model reads.
/// Gaps are listed with their issue and the lists are shrink-only.
/// </summary>
public sealed class ProtectionQualityGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Printed qualities the model does not read yet. Shrink-only.</summary>
    private static readonly Dictionary<string, int> UnreadPrinted = new(StringComparer.OrdinalIgnoreCase)
    {
        // Emrakul, the World Anew — needs "cast this turn" on permanents.
        ["permanents that were cast this turn"] = 3995,
    };

    /// <summary>Factories that still construct the printed protection
    /// themselves, with the reason. Shrink-only.</summary>
    private static readonly Dictionary<string, int> HandWiredPrinted = new(StringComparer.OrdinalIgnoreCase)
    {
        // Its "spells" half is the factory's predicate until the permanent half is read.
        ["Emrakul, the World Anew"] = 3995,
    };

    private static IEnumerable<(string Name, string Token)> PrintedProtection()
    {
        foreach (var name in ImplementedCardNames.All)
        {
            if (Repo.GetByName(name) is not { } entity) continue;
            foreach (var kw in KeywordBinder.PrintedKeywords(entity))
            {
                if (!kw.Printed.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var token in ProtectionQuality.Tokens(kw.Printed["Protection ".Length..]))
                    yield return (name, token);
            }
        }
    }

    [Fact]
    public void EveryPrintedProtection_OfAnImplementedCard_IsAQualityTheModelReads()
    {
        var printed = PrintedProtection().ToList();
        printed.Should().Contain(p => p.Name == "Yawgmoth, Thran Physician" && p.Token == "Humans");

        var unread = printed.Where(p => !ProtectionQuality.ParseOne(p.Token).IsKnown)
            .Select(p => p.Token).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        unread.Except(UnreadPrinted.Keys, StringComparer.OrdinalIgnoreCase).Should().BeEmpty(
            "a printed protection quality is read by ProtectionQuality, or listed with an issue");
        UnreadPrinted.Keys.Except(unread, StringComparer.OrdinalIgnoreCase).Should().BeEmpty(
            "the list is shrink-only: remove a quality the model now reads");
    }

    [Fact]
    public void NoFactory_HandWiresTheProtectionItPrints()
    {
        var printers = PrintedProtection().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offenders = new List<string>();
        foreach (var (names, code) in FactorySources())
        {
            if (!code.Contains("new ProtectionAbility(", StringComparison.Ordinal)) continue;
            offenders.AddRange(names.Where(printers.Contains));
        }
        offenders.Except(HandWiredPrinted.Keys, StringComparer.OrdinalIgnoreCase).Should().BeEmpty(
            "the printed protection comes from the card data (KeywordBinder), not a factory");
        HandWiredPrinted.Keys.Except(offenders, StringComparer.OrdinalIgnoreCase).Should().BeEmpty(
            "the list is shrink-only");
    }

    private static readonly Regex Literal = new(@"new (?:Majik\.Core\.)?(?:Abilities\.)?ProtectionAbility\(\s*""([^""]+)""", RegexOptions.Compiled);

    [Fact]
    public void EveryLiteralQuality_AFactoryGrants_IsAQualityTheModelReads()
    {
        var unread = new List<string>();
        foreach (var (names, code) in FactorySources(includeBinders: true))
        {
            if (names.Any(HandWiredPrinted.ContainsKey)) continue; // listed above

            foreach (Match m in Literal.Matches(code))
                if (ProtectionQuality.Parse(m.Groups[1].Value).Any(q => !q.IsKnown))
                    unread.Add(m.Groups[1].Value);
        }
        unread.Should().BeEmpty("a granted protection names a quality ProtectionQuality reads");
    }

    [Theory]
    [InlineData("from Humans", "OfSubtype")]
    [InlineData("from Demons and from Dragons", "OfSubtype,OfSubtype")]
    [InlineData("from black and from red", "OfColor,OfColor")]
    [InlineData("from red, from white, and from blue", "OfColor,OfColor,OfColor")]
    [InlineData("from multicolored", "Multicolored")]
    [InlineData("from monocolored", "Monocolored")]
    [InlineData("from everything", "Everything")]
    [InlineData("from all colors", "AnyColor")]
    [InlineData("from artifacts", "OfCardType")]
    [InlineData("from instants", "OfCardType")]
    [InlineData("from mana value 3 or greater", "ManaValueAtLeast")]
    [InlineData("from non-Spirit creatures", "CreaturesWithoutSubtype")]
    [InlineData("from snow", "OfSupertype")]
    [InlineData("from Elves", "OfSubtype")]
    [InlineData("from spells that are one or more colors", "SpellsOnly")]
    public void Parse_ReadsEachQuality(string text, string kinds)
    {
        string.Join(",", ProtectionQuality.Parse(text).Select(q => q.GetType().Name)).Should().Be(kinds);
    }

    private static IEnumerable<(IReadOnlyList<string> Names, string Code)> FactorySources(bool includeBinders = false)
    {
        var root = CoreRoot();
        var dirs = new List<string> { Path.Combine(root, "CardData", "Factories") };
        if (includeBinders) dirs.Add(Path.Combine(root, "CardData"));
        foreach (var dir in dirs)
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs", includeBinders && dir.EndsWith("CardData") ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories))
        {
            var code = File.ReadAllText(file);
            var names = Regex.Matches(code, @"\[CardName\(""([^""]+)""\)\]").Select(m => m.Groups[1].Value).ToList();
            yield return (names, code);
        }
    }

    private static string CoreRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj"))) dir = dir.Parent;
        return Path.Combine(Directory.GetParent(dir!.FullName)!.FullName, "Majik.Core");
    }
}
