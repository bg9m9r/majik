using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// Guard for the deck validation tables (#3825, #3827). Each validated deck
/// has a checked-in table, <c>&lt;deck&gt;-validation.tsv</c>, one row per
/// printed line naming the tests that prove it. The test fails when the
/// table no longer matches the deck list, the card data or the tests
/// (regenerate with <c>MAJIK_UPDATE_DECK_VALIDATION=1</c> and review the
/// diff), when a <see cref="ValidatesAttribute"/> names a card or line that no
/// validated deck has, or when a deck's unproved lines differ from its
/// allowance. The allowance equals the gap, so a newly proved line lowers it
/// in the same change; it only shrinks, and a deck is validated at 0.
/// </summary>
public class DeckValidationTableTests(ITestOutputHelper output)
{
    /// <summary>Unproved lines per deck. Must equal the table's gap; shrink-only.</summary>
    private static readonly Dictionary<string, int> GapAllowance = new(StringComparer.Ordinal)
    {
        // #3538: binding-path proofs (main 63, -19); #3991: Skullcrack line 1 (44, -1).
        // #4118: line 0 of every deck card by the characteristics proof,
        // 18 newly; Wear // Tear's line 0 listed under #4137 (43, -18, +1).
        // #4132: Goblin Guide 1-2, Monastery Swiftspear 1-2, Roiling Vortex 1-2, Kor Firewalker 1 proved (26, -7).
        // #3981: every land line proved in a real game; line 0 was already proved by #4118 (19 -> 6, -13).
        // #4141: Kor Firewalker line 2 proved (6, -1).
        // #3827: Boltwave 1, Eidolon 1, Lightning Bolt 1, Deflecting Palm 1 proved; only Wear // Tear line 0 (#4137) remains (1, -4).
        // #4137: Wear // Tear line 0 proved (0, -1).
        ["Burn"] = 0,
        // #3961: Assaultron Invader lines 0-3 proved (71, -4); #3538: seven
        // spell lines proved (67, -7); #3991: Yawgmoth line 1, protection from Humans (60, -1);
        // #3962: Yawgmoth line 3, proliferate (59, -1).
        // #4118: line 0 of every deck card by the characteristics proof,
        // 21 newly; Badgermole Cub (#4128) and Grist (#4171) listed (58, -21).
        // #4132: Endurance 1-3, Plague Engineer 1, Thoughtseize 1, Grist 4 proved (37, -6).
        // #4142: Plague Engineer lines 2 and 3 proved (31, -2).
        // #3981: every land line proved in a real game; line 0 was already proved by #4118 (29 -> 17, -12).
        // #4127: Grist line 2, Orcish Bowmasters lines 1 and 2, Malevolent Rumble line 1 proved (17, -4).
        // #3825: Badgermole Cub 1-2, Delighted Halfling 1, Dredger's Insight 2, Endurance 4, Agatha's Soul Cauldron 3 proved (13, -6);
        // left: Cauldron 1-2 (#4301, #4302), Cub 0 (#4128), Halfling 2 (#4299), Dredger's Insight 1 (#4300), Grist 0-1 (#4171).
        // #4299: Delighted Halfling 2 proved (6, -1).
        // #4301: Agatha's Soul Cauldron line 1 proved (5, -1).
        // #4302: Agatha's Soul Cauldron line 2 proved (4, -1).
        // #4300: Dredger's Insight 1 proved (3, -1).
        // #4128: Badgermole Cub line 0 proved, Badger and Mole kept (2, -1).
        // #4171: Grist 0-1 proved (0, -1 beyond #4128/#4300 on main): Grist is a 1/1 Insect creature outside the battlefield.
        ["Yawg"] = 0,
    };

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void EveryValidatesAttribute_NamesALineOfAValidatedDeck()
    {
        var known = DeckValidation.Decks.SelectMany(DeckValidation.Rows).Select(r => (r.Card, r.Line)).ToHashSet();
        DeckValidation.Proofs().Select(g => g.Key).Where(k => !known.Contains(k))
            .Select(k => $"{k.Card} line {k.Line}")
            .Should().BeEmpty("a [Validates] must name a printed line of a validated deck's card");
    }

    [Theory]
    [InlineData("Burn")]
    [InlineData("Yawg")]
    public void TheDecksValidationTable_IsCurrent_AndItsGapOnlyShrinks(string deck)
    {
        var rows = DeckValidation.Rows(deck);
        var gap = rows.Count(r => r.Tests.Count == 0);
        output.WriteLine($"DECK VALIDATION {deck}: {DeckValidation.Cards(deck).Count} cards, {rows.Count} lines, {rows.Count - gap} proved, {gap} unproved");

        var text = DeckValidation.Table(deck);
        var path = Path.Combine(Here(), $"{deck.ToLowerInvariant()}-validation.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_DECK_VALIDATION") == "1")
        {
            File.WriteAllText(path, text);
            return;
        }
        var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
        var gone = expected.Split('\n').Except(text.Split('\n')).ToList();
        var added = text.Split('\n').Except(expected.Split('\n')).ToList();
        foreach (var l in gone.Take(40)) output.WriteLine($"expected: {l}");
        foreach (var l in added.Take(40)) output.WriteLine($"actual:   {l}");
        (gone.Count + added.Count).Should().Be(0,
            $"{Path.GetFileName(path)} must match the deck list, the card data and the [Validates] tests; regenerate with MAJIK_UPDATE_DECK_VALIDATION=1 and review the diff");
        gap.Should().Be(GapAllowance[deck],
            "the number of unproved lines in this file is the truth: a newly proved line lowers it in the same change, and it never rises");
    }
}
