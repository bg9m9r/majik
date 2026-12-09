using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5196 — a search shows a person the whole library (CR 701.23a), so only a
/// card that prints a search may ask one. A card that looks at some cards (CR
/// 701.20e) asks with <c>FromLookedAtAsync</c>, which shows only those.
/// </summary>
[Trait("Category", "Guard")]
public class LibrarySearchIsPrintedGuardTests
{
    private static readonly Regex Searches = new(@"\.SearchLibraryAsync\(|LibrarySearch\s*\.\s*PromptOnlyAsync\(");
    private static readonly Regex Named = new(@"(?:\[CardName\(|CardName = )""([^""]+)""");

    [Fact]
    public void EveryCardFactoryThatAsksASearch_IsOfACardThatSearches()
    {
        var cards = new EmbeddedCardRepository();
        var factories = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories"), "*.cs")
            .Select(path => (path, source: File.ReadAllText(path)))
            .Where(f => Searches.IsMatch(f.source))
            .ToList();
        factories.Should().NotBeEmpty();

        var wrong = factories
            .Where(f => !Printed(cards, f.source)
                .SelectMany(card => card.Faces.Select(face => face.OracleText).Append(card.OracleText))
                .Any(text => text?.Contains("search", StringComparison.OrdinalIgnoreCase) == true))
            .Select(f => Path.GetFileName(f.path));

        wrong.Should().BeEmpty("a card that does not search must not be shown a library");
    }

    /// <summary>The cards a factory file names; a double-faced card is listed
    /// under both its names.</summary>
    private static IEnumerable<CardEntity> Printed(EmbeddedCardRepository cards, string source)
    {
        var back = Regex.Match(source, "BackName = \"([^\"]+)\"").Groups[1].Value;
        return Named.Matches(source)
            .Select(m => m.Groups[1].Value)
            .Select(name => cards.GetByName(name) ?? cards.GetByName($"{name} // {back}"))
            .OfType<CardEntity>();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
