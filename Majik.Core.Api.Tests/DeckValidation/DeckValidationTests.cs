using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #3825 — the guard over each validated deck's table: the checked-in table
/// matches the deck list and the card data (a changed deck list fails), every
/// named test is a test method in this assembly, and the number of printed
/// lines with no real-game test only goes down.
/// </summary>
[Trait("Category", "DeckValidation")]
public sealed class DeckValidationTests(ITestOutputHelper output)
{
    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    /// <summary>The Yawgmoth deck's lines with no real-game test yet. Shrink-only:
    /// lower it as lines get their tests; #3825 closes at 0.</summary>
    private const int YawgUntestedLines = 60;

    [Fact]
    public void Yawg_TableMatches_AndTheGapOnlyShrinks()
    {
        var rows = DeckValidationTable.Rows("Yawg", YawgValidation.Tests);

        YawgValidation.Tests.Keys.Except(rows.Select(r => DeckValidationTable.Key(r.Card, r.Line)))
            .Should().BeEmpty("every mapped line must be a printed line of a card in the deck");
        DeckValidationTable.UnknownTests(rows).Should().BeEmpty("every named test must be a test method in this assembly");

        var untested = rows.Count(r => r.Tests.Count == 0);
        output.WriteLine($"YAWG VALIDATION lines={rows.Count} tested={rows.Count - untested} untested={untested}");
        untested.Should().BeLessThanOrEqualTo(YawgUntestedLines, "a line that had a test must keep one");
        untested.Should().Be(YawgUntestedLines, "a line got its test: lower YawgUntestedLines to the new gap");

        Compare(new Dictionary<string, string>
        {
            ["yawg-validation.tsv"] = DeckValidationTable.Table(rows),
            ["yawg-validation.md"] = DeckValidationTable.Summary("Yawg", rows),
        });
    }

    private void Compare(Dictionary<string, string> actual)
    {
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_DECK_VALIDATION") == "1")
        {
            foreach (var (file, text) in actual) File.WriteAllText(Path.Combine(Here(), file), text);
            return;
        }
        foreach (var (file, text) in actual)
        {
            var path = Path.Combine(Here(), file);
            var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
            var gone = expected.Split('\n').Except(text.Split('\n')).ToList();
            var added = text.Split('\n').Except(expected.Split('\n')).ToList();
            foreach (var l in gone.Take(20)) output.WriteLine($"{file} expected: {l}");
            foreach (var l in added.Take(20)) output.WriteLine($"{file} actual:   {l}");
            (gone.Count + added.Count).Should().Be(0,
                $"{file} must match the deck list, the card data and the mapped tests; " +
                "regenerate it with MAJIK_UPDATE_DECK_VALIDATION=1");
        }
    }
}

/// <summary>
/// The Yawgmoth deck's printed lines and the real-game tests that prove them,
/// keyed "Card|line". A test is listed only when it plays a real game through
/// the game facade and asserts the line's printed outcome.
/// </summary>
internal static class YawgValidation
{
    public static readonly IReadOnlyDictionary<string, string[]> Tests = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Yawgmoth, Thran Physician|2"] = new[]
        {
            "YawgmothMinusCounterLivePlayTests.Yawgmoth_Activate_PromptsForCounterTarget_PlacesCounter_AndDraws",
            "YawgmothMinusCounterLivePlayTests.Yawgmoth_Activate_DeclineOptionalTarget_NoCounter_StillDraws",
            "SacrificeAnotherCreatureLivePlayTests.Yawgmoth_Activate_PromptsForSacrifice_PaysCost_AndDraws",
        },
        ["Grist, the Hunger Tide|3"] = new[] { "SacrificeAnotherCreatureLivePlayTests.GristMinus2_PromptsForSacrifice_ThenDestroysTarget" },
        ["Overgrown Tomb|2"] = new[] { "ShockLandLivePlayTests.PlayingTomb_DeliversPay2LifePrompt_AndHonoursTheAnswer" },
    };
}
