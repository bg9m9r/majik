using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4391 — an effect that says "look at" and reads a hidden zone must tell the
/// player what they saw (CR 401.7; a look is private, unlike a CR 701.20
/// reveal). Mishra's Bauble read the top card into a discard and published
/// nothing, so no client could show the look. Every look goes through
/// <c>LookAt</c>, which publishes a <c>CardRevealedEvent</c> whose viewers are
/// the looking player alone.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LookAtGuardTests
{
    /// <summary>A statement that reads a zone's cards and throws the result away
    /// is a look that shows no one anything.</summary>
    private static readonly Regex SilentRead = new(
        @"^\s*_\s*=\s*[^;]*\.Zones\.(Library|Hand|Graveyard|Exile)\b[^;]*\.GetCards\(\)",
        RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>The effects that look at cards with no choice that would show
    /// them: each must publish through <c>LookAt</c>. Add a card here when
    /// implementing a new pure "look at".</summary>
    private static readonly string[] PureLooks =
    [
        "MishrasBaubleFactory.cs",      // look at the top card of target player's library
        "UrzasBaubleFactory.cs",        // look at a random card in target player's hand
        "PeekFactory.cs",               // look at target player's hand
        "JaceTheMindSculptorFactory.cs",// +2: look at the top card of target player's library
        "WickerfolkThresherFactory.cs", // look at the top card of your library
    ];

    private static string CoreDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("repository root not found"), "Majik.Core");
    }

    private static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(CoreDir(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    [Fact]
    public void NoEffectReadsAHiddenZoneAndDiscardsTheCards()
    {
        var offenders = Sources()
            .Where(f => SilentRead.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty("a look must publish what the player saw through LookAt (#4391)");
    }

    /// <summary>#4394 — a viewer-scoped reveal is a look, and only
    /// <c>LookAt</c> publishes one. A second publisher is a second path.</summary>
    [Fact]
    public void OnlyLookAtPublishesAViewerScopedReveal()
    {
        var offenders = Sources()
            .Where(f => Path.GetFileName(f) != "LookAt.cs")
            .Where(f => ArgumentCounts(File.ReadAllText(f), "new CardRevealedEvent(").Any(n => n > 4))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty("a look is published through LookAt.Publish");
    }

    /// <summary>The number of top-level arguments of each call that starts with
    /// <paramref name="call"/>.</summary>
    private static IEnumerable<int> ArgumentCounts(string source, string call)
    {
        for (var at = source.IndexOf(call, StringComparison.Ordinal); at >= 0;
             at = source.IndexOf(call, at + call.Length, StringComparison.Ordinal))
        {
            int depth = 0, arguments = 1;
            for (var i = at + call.Length; i < source.Length; i++)
            {
                if (source[i] is '(' or '[' or '{') depth++;
                else if (source[i] is ')' or ']' or '}')
                {
                    if (depth == 0) break;
                    depth--;
                }
                else if (source[i] == ',' && depth == 0) arguments++;
            }
            yield return arguments;
        }
    }

    [Fact]
    public void EveryPureLookEffectPublishesThroughLookAt()
    {
        var all = Sources().ToLookup(f => Path.GetFileName(f)!, f => File.ReadAllText(f));
        foreach (var name in PureLooks)
        {
            all[name].Should().ContainSingle(name);
            all[name].Single().Should().Contain("LookAt.", $"{name} looks at cards and must tell the looking player (#4391)");
        }
    }
}
