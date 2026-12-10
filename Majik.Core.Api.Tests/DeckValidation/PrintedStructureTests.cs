using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #5378 — line 0, the structural comparison (section 7.5 of the line-shape
/// proof design): every pool card, built the way a player's game builds it,
/// has the printed characteristics of the card data on each face, with no game
/// played. The cast-and-pass game of <see cref="CharacteristicsInAGameTests"/>
/// stays for each card; a card claims line 0 only when both hold.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PrintedStructureTests(ITestOutputHelper output)
{
    /// <summary>How many pool cards have a face in the card data that the built card does not carry (#5418).
    /// A ratchet: it only falls, and ends at 0. Lower it in the change that builds more faces.</summary>
    public const int FacesNotBuiltCards = 833;

    private static readonly EmbeddedCardRepository Repo = EmbeddedCardRepository.Shared;

    [Fact]
    public void EveryFaceTheBuiltCardCarries_IsTheCardData_OrListedWithAnItem()
    {
        var results = PrintedStructure.Results();
        output.WriteLine($"{results.Count} pool cards compared; {PrintedStructure.FacesNotBuilt().Count} lack a face; " +
                         $"{PrintedStructure.Differences().Count} differ (listed: {PrintedStructure.KnownDifferences.Count})");

        var unlisted = PrintedStructure.Differences()
            .Where(d => !PrintedStructure.KnownDifferences.ContainsKey(d.Key))
            .Select(d => $"{d.Key}: {string.Join("; ", d.Value)}").OrderBy(l => l, StringComparer.Ordinal).ToList();

        unlisted.Should().BeEmpty("a card whose built characteristics differ from the card data is fixed, or listed in " +
                                  "PrintedStructure.KnownDifferences with its open item");
    }

    [Fact]
    public void TheKnownDifferences_AreStillDifferences_SortedAndWithAnItem()
    {
        var known = PrintedStructure.KnownDifferences;
        var differing = PrintedStructure.Differences();

        known.Keys.Where(k => !differing.ContainsKey(k)).Should().BeEmpty(
            "a card that no longer differs leaves PrintedStructure.KnownDifferences (the list only shrinks)");
        known.Values.Should().OnlyContain(v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^#\d+ "), "each entry starts with its item");
        var keys = known.Keys.ToList();
        keys.Should().Equal(keys.OrderBy(k => k, StringComparer.Ordinal), "one entry per card, sorted, so parallel edits merge");
    }

    [Fact]
    public void TheCardsWithAFaceNotBuilt_AreWithinTheRatchet()
    {
        var notBuilt = PrintedStructure.FacesNotBuilt();

        notBuilt.Count.Should().Be(FacesNotBuiltCards,
            $"{PrintedStructure.FacesNotBuiltItem}: it only falls; when it does, lower PrintedStructureTests.FacesNotBuiltCards to the new count");
    }

    [Fact]
    public void ACardWithAFaceItDoesNotCarry_IsNamedAndNotProved()
    {
        // A prepare card built as one shell: the second face of the card data is not built.
        var abigale = PrintedStructure.Results()["Abigale, Poet Laureate // Heroic Stanza"];

        abigale.FacesNotBuilt.Should().Contain("Heroic Stanza");
        PrintedStructure.IsProved("Abigale, Poet Laureate // Heroic Stanza").Should().BeFalse();
        PrintedStructure.NotProvedBecause("Abigale, Poet Laureate // Heroic Stanza").Should().StartWith("#5418 ");
    }

    [Fact]
    public void ASplitCardWithBothHalves_IsProved_PerHalf()
    {
        // Wear // Tear: each half's name, cost, colours and type are built (CR 709.3).
        PrintedStructure.Results()["Wear // Tear"].IsProved.Should().BeTrue();
        var halves = PrintedStructure.ExpectedFaces(Repo.GetByName("Wear // Tear")!);
        halves.Select(h => h.Name).Should().Equal("Wear", "Tear");
        halves.Select(h => h.ManaCost).Should().Equal("{1}{R}", "{W}");
    }

    [Fact]
    public void ANormalCard_BuiltFromTheCardData_IsProved()
    {
        foreach (var name in new[] { "Vindicate", "Serra Angel", "Jace, the Mind Sculptor", "Mantis Rider", "Delver of Secrets // Insectile Aberration", "Pyrokinesis", "Brood Butcher", "Tarmogoyf", "Mutable Explorer" })
            PrintedStructure.Results()[name].IsProved.Should().BeTrue($"{name} is built as the card data prints it");
    }

    // ── mutation: each field the comparison reads is read ──────────────────

    public static TheoryData<string, string> Mutants() => new()
    {
        { "Vindicate", "mana cost" },
        { "Vindicate", "colours" },
        { "Vindicate", "types" },
        { "Vindicate", "supertypes" },
        { "Serra Angel", "subtypes" },
        { "Serra Angel", "power" },
        { "Serra Angel", "toughness" },
        { "Jace, the Mind Sculptor", "loyalty" },
    };

    [Theory]
    [MemberData(nameof(Mutants))]
    public void ACardWithAWrongField_FailsStructurally(string name, string field)
    {
        var row = Repo.GetByName(name)!;
        var card = (Card)DeckCardShellBuilder.Build(row);
        PrintedStructure.Compare(row, card, owner: null).IsProved.Should().BeTrue($"{name} as the shell builder makes it equals the card data");

        switch (field)
        {
            case "mana cost": card.SetPrintedManaCost("{W}{B}{B}"); break;  // Vindicate's old cost, {1}{W}{B} printed
            case "colours": card.SetDevoid(true); break;
            case "types": card.AddCardType(CardType.Creature); break;
            case "supertypes": card.SetPrintedSupertypes([CardSupertype.Legendary]); break;
            case "subtypes": card.SetPrintedSubtypes([CardSubtype.Human]); break;
            case "power": ((Permanent)card).SetPrintedPowerToughness(9, 4); break;      // Serra Angel prints 4/4
            case "toughness": ((Permanent)card).SetPrintedPowerToughness(4, 9); break;
            case "loyalty": ((Planeswalker)card).SetPrintedLoyalty(7); break;
            default: throw new InvalidOperationException(field);
        }

        var result = PrintedStructure.Compare(row, card, owner: null);
        result.IsProved.Should().BeFalse($"{name} with a wrong {field} is not the card data");
        result.Differences.Should().Contain(d => d.Contains(field == "toughness" ? "toughness" : field, StringComparison.Ordinal),
            $"the difference names the {field}");
    }

    [Fact]
    public void ACardWhoseNameIsNotAFace_HasNoFaceBuilt()
    {
        var row = Repo.GetByName("Vindicate")!;
        var other = (Card)DeckCardShellBuilder.Build(Repo.GetByName("Lightning Bolt")!);

        PrintedStructure.Compare(row, other, owner: null).FacesNotBuilt.Should().Equal("Vindicate");
    }

    // ── the claim of line 0 ─────────────────────────────────────────────

    [Fact]
    public void ACardWhoseStructureIsNotProved_ClaimsNoLineZero()
    {
        var claims = CharacteristicsInAGameTests.Claims().ToHashSet(StringComparer.Ordinal);

        claims.Should().NotContain(c => !PrintedStructure.IsProved(c), "line 0 is claimed only by cards whose built card equals the card data");
        claims.Should().Contain("Mantis Rider", "its built cost is the printed {U}{R}{W} (#4973)");
    }
}
