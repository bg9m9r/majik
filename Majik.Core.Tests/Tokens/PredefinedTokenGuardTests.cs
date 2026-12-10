using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Tokens;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Tokens;

/// <summary>
/// #4889 — a predefined token (CR 111.10) has one definition,
/// <see cref="TokenFactory.CreatePredefined"/>. No other code builds one, and a
/// card's factory creates only the ones its card prints.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PredefinedTokenGuardTests(ITestOutputHelper output)
{
    private static readonly string Names = string.Join("|", PredefinedToken.All.Select(t => t.Name));

    /// <summary>A permanent or token built with a predefined token's name or
    /// subtype.</summary>
    private static readonly Regex Builds = new(
        @"(new\s+(Artifact|Enchantment|TokenSpec|TokenFactory\.TokenSpec)\s*\(\s*(Name:\s*)?""(" + Names + @")"")"
        + @"|([Ss]ubtypes:\s*(new(\s+CardSubtype)?\[\]\s*\{|\[)[^}\]]*CardSubtype\.(" + Names + @")\b)",
        RegexOptions.Compiled);

    /// <summary>A card that is itself of that subtype, not a token.</summary>
    private static readonly string[] CardsOfTheSubtype = ["CarrotCakeFactory.cs"];

    private static readonly Regex Creates = new(
        @"TokenFactory\.Create(?<a>" + Names + @")\b|CreatePredefined\(\s*PredefinedToken\.(?<b>" + Names + @")\b",
        RegexOptions.Compiled);

    private static readonly Regex CardName = new(@"\[CardName\(""(?<name>[^""]+)""\)\]", RegexOptions.Compiled);

    private static string CoreFolder([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "Majik.Core"));

    private static IEnumerable<(string File, string Code)> Sources() =>
        Directory.GetFiles(CoreFolder(), "*.cs", SearchOption.AllDirectories)
            .Select(f => (File: Path.GetRelativePath(CoreFolder(), f).Replace('\\', '/'), Path: f))
            .Where(f => !f.File.StartsWith("obj/", StringComparison.Ordinal) && !f.File.StartsWith("bin/", StringComparison.Ordinal))
            // Comments do not build anything.
            .Select(f => (f.File, string.Join('\n', File.ReadLines(f.Path)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))));

    [Fact]
    public void NoCodeButTheTokenFactory_BuildsAPredefinedToken()
    {
        var builders = Sources()
            .Where(s => !s.File.StartsWith("Tokens/", StringComparison.Ordinal))
            .Where(s => !CardsOfTheSubtype.Contains(Path.GetFileName(s.File)))
            .Where(s => Builds.IsMatch(s.Code))
            .Select(s => s.File);

        builders.Should().BeEmpty("create it with TokenFactory.CreatePredefined (#4889)");
        Builds.IsMatch("new Artifact(\"Treasure\", \"\")").Should().BeTrue();
        Builds.IsMatch("subtypes: new[] { CardSubtype.Food }").Should().BeTrue();
    }

    [Fact]
    public void ACardsFactory_CreatesOnlyTheTokensItsCardPrints()
    {
        var repository = new EmbeddedCardRepository();
        var wrong = new List<string>();
        var read = 0;
        foreach (var (file, code) in Sources().Where(s => s.File.StartsWith("CardData/Factories/", StringComparison.Ordinal)))
        {
            var created = Creates.Matches(code)
                .Select(m => m.Groups["a"].Success ? m.Groups["a"].Value : m.Groups["b"].Value).Distinct().ToList();
            if (created.Count == 0) continue;
            var cards = CardName.Matches(code).Select(m => repository.GetByName(m.Groups["name"].Value))
                .OfType<CardEntity>().ToList();
            if (cards.Count == 0) continue;
            read++;
            var text = string.Join('\n', cards.SelectMany(c => c.Faces.Select(f => f.OracleText).Append(c.OracleText)));
            wrong.AddRange(created.Where(name => !Prints(text, PredefinedToken.Named(name)))
                .Select(name => $"{file} creates a {name} its card does not print"));
        }

        read.Should().BeGreaterThan(20, "the scan reads the factories");
        wrong.Should().BeEmpty();
    }

    [Fact]
    public void ATokenTheEngineDoesNotMake_IsPrintedOnNoCardThatCanBePlayed()
    {
        var repository = new EmbeddedCardRepository();
        var playable = CardRecords.CardsWithADefinition()
            .Where(c => CardImplementation.IsPlayable(c.Name, out _))
            .Select(c => repository.GetByName(c.Name)!)
            .ToList();

        var wrong = PredefinedToken.NotImplemented.SelectMany(missing => playable
            .Where(c => Regex.IsMatch(c.OracleText ?? "", $@"\b[Cc]reates? [^.]*\b{missing.Key} tokens?\b"))
            .Select(c => $"{c.Name} creates a {missing.Key} token (CR {missing.Value}), which the engine does not make"));

        wrong.Should().BeEmpty();
    }

    /// <summary>The class of each token: the cards with a definition that
    /// print it, for the reader of the test log.</summary>
    [Fact]
    public void Report_TheCardsThatPrintEachToken()
    {
        var cards = CardRecords.CardsWithADefinition().ToList();
        foreach (var token in PredefinedToken.All)
        {
            var printing = cards.Where(c => Prints(c.OracleText ?? "", token)).Select(c => c.Name)
                .Order(StringComparer.Ordinal).ToList();
            output.WriteLine($"{token.Name} ({printing.Count}): {string.Join("; ", printing)}");
        }
        cards.Count(c => Prints(c.OracleText ?? "", PredefinedToken.Treasure)).Should().BeGreaterThan(10);
    }

    /// <summary>"create … Treasure token(s)", including a list of kinds, and
    /// investigate for a Clue (CR 701.16a).</summary>
    private static bool Prints(string oracle, PredefinedToken token) =>
        Regex.IsMatch(oracle, $@"\b{token.Name} (artifact |enchantment )?tokens?\b")
        || Regex.IsMatch(oracle, $@"\b[Cc]reates? [^.]*\b{token.Name} or\b[^.]*\btokens?\b")
        || token == PredefinedToken.Clue && Regex.IsMatch(oracle, @"\b[Ii]nvestigat");
}
