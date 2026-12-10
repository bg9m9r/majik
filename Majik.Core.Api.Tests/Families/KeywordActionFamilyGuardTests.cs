using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Keywords;
using Xunit;
using Xunit.Abstractions;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4888 — the guard of the keyword action families: every proved family has a
/// real-game test of every kind of interaction (or a written reason why a kind
/// does not apply), every keyword action of the item is a family or is listed
/// as missing, and the reader takes only whole lines with numbers a proof
/// covers. The class inventory is printed from the card data's keywords.
/// </summary>
[Trait("Category", "Guard")]
public sealed class KeywordActionFamilyGuardTests(ITestOutputHelper output)
{
    private static readonly Scenario[] Needed =
        [Scenario.Baseline, Scenario.LastKnownInformation, Scenario.Replacement, Scenario.Copy, Scenario.ThreeSeats];

    /// <summary>Cells that cannot be played because a shared engine mechanism is defective (design 10.8): the family is not
    /// proved in that scenario until the mechanism item is merged. Shrink-only; an entry leaves with its cell.</summary>
    private static readonly IReadOnlyList<(string Action, Scenario Scenario, string Item)> BlockedCells =
    [
        (F.Connive, Scenario.Copy, "Majik-Gaming/majik#5440"),
        (F.Exert, Scenario.Copy, "Majik-Gaming/majik#5440"),
        (F.Explore, Scenario.Copy, "Majik-Gaming/majik#5440"),
    ];

    private static IEnumerable<KeywordActionLineFamily> Readers() => FamilyRegistry.LineFamilies.OfType<KeywordActionLineFamily>();

    [Fact]
    public void EveryProvedFamily_HasARealGameCellOfEveryScenarioThatApplies()
    {
        var cells = FamilyRegistry.Cells;
        var missing = new List<string>();
        foreach (var family in Readers().Where(f => f.Action.Proved))
        {
            foreach (var scenario in Needed)
            {
                var proved = cells.Any(c => c.Family == family.Id && c.Scenario == scenario);
                var excluded = family.Info.Exclusions.Any(e => e.Scenario == scenario);
                var blocked = BlockedCells.Any(b => b.Action == family.Name && b.Scenario == scenario);
                if (blocked && (proved || excluded)) missing.Add($"{family.Name}: {scenario} is listed as blocked and has a cell or an exclusion");
                if (blocked) continue;
                if (!proved && !excluded) missing.Add($"{family.Name}: {scenario}");
                if (proved && excluded) missing.Add($"{family.Name}: {scenario} has a cell and is also excluded");
            }
            foreach (var exclusion in family.Info.Exclusions)
            {
                exclusion.Scenario.Should().NotBe(Scenario.ThreeSeats).And.NotBe(Scenario.Baseline);
                exclusion.Reason.Should().MatchRegex(@"^CR \d", $"{family.Name}: an exclusion starts with its rule");
                exclusion.Reason.Should().NotMatchRegex(@"#\d|majik#", $"{family.Name}: an exclusion cites no open item");
            }
        }
        missing.Should().BeEmpty("a family is proved only with every interaction that applies to it");
        cells.Where(c => Readers().Any(f => f.Id == c.Family)).Select(c => c.Family).Distinct()
            .Should().BeSubsetOf(Readers().Where(f => f.Action.Proved).Select(f => f.Id));
        foreach (var cell in cells.Where(c => Readers().Any(f => f.Id == c.Family)))
            FamilyRegistry.IsRealGame(cell.Test).Real.Should().BeTrue($"{cell.Test}: {FamilyRegistry.IsRealGame(cell.Test).Why}");
    }

    [Fact]
    public void EveryKeywordActionOfTheItem_IsAFamily_OrListedAsMissing()
    {
        var listed = F.All.Select(f => f.ScryfallKeyword).Concat(F.NotImplemented.Keys).Concat(F.NoSharedAction.Keys).ToList();
        listed.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(
            "Scry", "Surveil", "Mill", "Fight", "Proliferate", "Explore", "Connive", "Amass", "Investigate",
            "Discover", "Populate", "Bolster", "Adapt", "Exert");
    }

    [Theory]
    [InlineData("Scry 2.", "family:scry(you;2)")]
    [InlineData("Surveil 5.", "family:surveil(you;5)")]
    [InlineData("Target player mills three cards.", "family:mill(target player;3)")]
    [InlineData("Mill a card.", "family:mill(you;1)")]
    [InlineData("Target creature you control fights target creature you don't control.", "family:fight(target creature you control;target creature you don't control)")]
    [InlineData("Investigate.", "family:investigate(you;1)")]
    [InlineData("When this land enters, surveil 1.", "family:surveil(you;1;this enters)")]
    [InlineData("When this creature enters or dies, mill three cards.", "family:mill(you;3;this enters or dies)")]
    [InlineData("When this creature enters, it explores.", "family:explore(it;1;this enters)")]
    [InlineData("Amass Zombies 3.", "family:amass(you;3 Zombies)")]
    [InlineData("When this creature enters, amass Orcs 2.", "family:amass(you;2 Orcs;this enters)")]
    [InlineData("When this creature dies, amass Zombies 1.", "family:amass(you;1 Zombies;this dies)")]
    [InlineData("{2}{U}: Adapt 2.", "family:adapt(it;2;cost {2}{U})")]
    [InlineData("Populate.", "family:populate(you;1)")]
    [InlineData("{2}{G}{W}: Populate.", "family:populate(you;1;cost {2}{G}{W})")]
    [InlineData("{1}{G}{W}, {T}: Populate.", "family:populate(you;1;cost {1}{G}{W} + {T})")]
    [InlineData("You may exert this creature as it attacks.", "family:exert(you;1;as it attacks)")]
    public void TheReader_TakesAWholeLine(string line, string citation) =>
        Cited(line).Should().Be(citation).And.NotContain(",");

    private static string? Cited(string line)
    {
        foreach (var family in Readers())
        {
            if (family.ParametersOf(null, line) is { } parameters) return CardRecords.FamilyProofPrefix + family.Name + "(" + parameters + ")";
        }
        return null;
    }

    [Theory]
    [InlineData("Scry 2, then draw a card.")]
    [InlineData("{1}, {T}: Scry 2.")]
    [InlineData("Draw a card. Investigate.")]
    [InlineData("Scry X.")]
    [InlineData("Scry 21.")] // more than the proof covers
    [InlineData("You may scry 1.")]
    [InlineData("When this creature enters, you may mill three cards.")]
    [InlineData("Whenever this creature enters, scry 1.")]
    [InlineData("When another creature enters, scry 1.")]
    [InlineData("When this creature enters, it explores, then it explores again.")]
    [InlineData("Adapt 1.")] // CR 701.46a: adapt is a permanent's ability; a bare instruction names no permanent
    [InlineData("{2}{U}: Adapt 6.")] // more than the proof covers
    [InlineData("{T}, Sacrifice a creature: Populate.")]
    [InlineData("Amass Orcs X.")]
    [InlineData("Amass Zombies 2, then draw a card.")]
    [InlineData("When Gothmog enters, amass Orcs 1.")]
    [InlineData("At the beginning of your upkeep, populate.")]
    [InlineData("You may exert this creature as it attacks. When you do, it gets +2/+2 until end of turn.")]
    [InlineData("Choose one —")]
    public void TheReader_LeavesAnythingElse(string line) => Cited(line).Should().BeNull();

    /// <summary>The class inventory per action, from the card data's keywords.</summary>
    [Fact]
    public void Inventory_CardsThatPrintEachAction()
    {
        var pool = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue).ToList();
        var defined = CardRecords.CardsWithADefinition().Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var claimed = KeywordActionLinesInAGameTests.All.Concat(ArmyTokenAndExertLinesInAGameTests.All).ToLookup(l => l.Action.Family.ScryfallKeyword);
        var rows = F.All.Select(f => (f.ScryfallKeyword, State: f.Proved ? "proved" : "no proof yet"))
            .Concat(F.NotImplemented.Keys.Select(k => (k, "not implemented")))
            .Concat(F.NoSharedAction.Keys.Select(k => (k, "no shared action")));
        foreach (var (keyword, state) in rows)
        {
            var prints = pool.Where(r => r.ScryfallKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase)).ToList();
            output.WriteLine($"{keyword} ({state}): {prints.Count} cards in the pool, {prints.Count(r => defined.Contains(r.Name))} with a definition, "
                + $"{claimed[keyword].Count()} lines claimed");
            prints.Should().NotBeEmpty($"the card data names {keyword}");
        }
    }
}
