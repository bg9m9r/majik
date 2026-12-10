using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// L9 (#5379, line-shape proof design 6.2, 4.4) - the whole-line families read the whole pool, not only the cards with a
/// definition: every printed line of every card of the pool, each by every family of <see cref="WholeLineFamily"/>.
/// <list type="bullet">
/// <item>No printed line is read by two families (two readers are a guard failure, 6.3).</item>
/// <item>The render round trip, which is the independent check: the line a reading renders to is the printed line
/// it was read from, for every pool line a family reads. A reader that took a line it does not carry every word of
/// fails here, whatever its own claims say.</item>
/// <item>A reading's citation reads back (<see cref="WholeLineFamily.Uncite"/>) to a reading that renders to a line
/// the family reads to the same parameters: the parameters of a done record carry the whole line.</item>
/// </list>
/// The near misses each reader must refuse are the cases of <see cref="LineFamilyGuardTests"/>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ReaderGuardTests(ITestOutputHelper output)
{
    /// <summary>One printed line of the pool and what read it.</summary>
    private sealed record Hit(CardEntity Card, int Number, string Text, WholeLineFamily Family, LineReading Reading);

    private static readonly IReadOnlyList<WholeLineFamily> Families =
        [.. FamilyRegistry.Families.OfType<WholeLineFamily>().OrderBy(f => f.Id, StringComparer.Ordinal)];

    private static readonly Lazy<IReadOnlyList<Hit>> Pool = new(() =>
    {
        var hits = new List<Hit>();
        foreach (var card in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
            foreach (var line in Majik.Core.CardText.PrintedLines.Of(card).Where(l => l.Number > 0))
                foreach (var family in Families)
                    if (family.Read(card, line.RecordText) is { } reading) hits.Add(new Hit(card, line.Number, line.RecordText, family, reading));
        return hits;
    });

    /// <summary>The lines with more than one reader, each as "card line: family, family".</summary>
    private static IReadOnlyList<string> TwoReaders(IEnumerable<Hit> hits) =>
        [.. hits.GroupBy(h => (h.Card.Name, h.Number)).Where(g => g.Select(h => h.Family.Id).Distinct().Count() > 1)
            .Select(g => $"{g.Key.Name} line {g.Key.Number}: {string.Join(", ", g.Select(h => h.Family.Id))}")];

    [Fact]
    public void TheFamilies_AreDiscovered_OneForEachLineFamilySource()
    {
        Families.Select(f => f.Id).Should().OnlyHaveUniqueItems();
        Families.Select(f => f.Name).Should().BeEquivalentTo(FamilyRegistry.LineFamilies.Select(f => f.Name),
            "each whole-line family has the claims of one source, and each source reads through one family");
        Families.Should().OnlyContain(f => f.Kind == NodeKind.Ability && f.Info.Form == ProofForm.PerCardGames && f.Info.Rules.Count > 0);
    }

    [Fact]
    public void NoPrintedLineOfThePool_IsReadByTwoFamilies()
    {
        Pool.Value.Should().NotBeEmpty();
        TwoReaders(Pool.Value).Should().BeEmpty("a line is read by one family, whole");
    }

    /// <summary>A line is claimed by one source: the whole-line families' claims and those of the seven older sources
    /// never cite the same line twice. The zone-keyword family leaves a plain "Cycling [cost]" line to the cycling
    /// family by its grammar.</summary>
    [Fact]
    public void NoLine_IsClaimedByTwoReaders()
    {
        var twice = FamilyRegistry.Claims().GroupBy(c => c.Item1).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Card} line {g.Key.Line}: {string.Join(", ", g.Select(c => c.Item2))}").ToList();
        twice.Should().BeEmpty("a line is proved by one family");
    }

    [Fact]
    public void TheGuard_FailsOnALineReadByTwoFamilies()
    {
        var card = EmbeddedCardRepository.Shared.GetByName("Serra Angel")!;
        var reading = new LineReading("combat-keyword", "flying");
        var once = new Hit(card, 1, "Flying", Families.First(f => f.Name == "combat-keyword"), reading);
        TwoReaders([once]).Should().BeEmpty();
        TwoReaders([once, once with { Family = Families.First(f => f.Name == "flash") }]).Should().ContainSingle()
            .Which.Should().Contain("Serra Angel line 1");
    }

    [Fact]
    public void EveryLineAFamilyReads_RendersBackToItself()
    {
        var failed = Pool.Value
            .Select(h => (Hit: h, Rendered: h.Family.TryRender(h.Reading)))
            .Where(x => x.Rendered is null || !LineText.Prints(x.Rendered, x.Hit.Text, x.Hit.Card))
            .Select(x => $"{x.Hit.Family.Id} {x.Hit.Card.Name} line {x.Hit.Number}: read '{x.Hit.Text}' as {x.Hit.Reading.Parameters}, renders '{x.Rendered}'")
            .Take(25).ToList();
        failed.Should().BeEmpty("Render(Read(line)) is the printed line (4.4)");
    }

    [Fact]
    public void EveryCitation_ReadsBack_ToTheSameLine()
    {
        foreach (var group in Pool.Value.GroupBy(h => (h.Family.Id, h.Card.TypeLine, h.Reading)).Select(g => g.First()))
        {
            var citation = group.Family.Cite(group.Reading);
            citation.Should().NotContain(",");
            group.Family.CitationNames.Any(n => citation.StartsWith(CardRecords.FamilyProofPrefix + n + "(", StringComparison.Ordinal))
                .Should().BeTrue($"{citation} begins with a name {group.Family.Id} cites under");
            var back = group.Family.Uncite(citation, group.Card);
            back.Should().NotBeNull($"{citation} is a citation of {group.Family.Id}");
            back!.Parameters.Should().Be(group.Reading.Parameters);
            var line = group.Family.TryRender(back)!.Replace(WholeLineFamily.OwnName, group.Card.Name, StringComparison.Ordinal);
            group.Family.Read(group.Card, line)?.Parameters.Should().Be(group.Reading.Parameters,
                $"{citation} for {group.Card.Name} stands for a line the family reads again");
        }
    }

    [Fact]
    public void ACitation_OfAnotherFamilyOrOfParametersTheFamilyDoesNotRead_IsNoReading()
    {
        foreach (var family in Families)
        {
            family.Uncite("family:no-such-family(1)").Should().BeNull();
            family.Uncite("family:" + family.Name + "(no way)").Should().BeNull();
            family.Uncite(family.Name + "(1)").Should().BeNull("a citation has its prefix");
        }
    }

    /// <summary>What each reader takes of the pool, printed for the pull request: lines, distinct lines and cards.</summary>
    [Fact]
    public void Inventory_WhatEachReaderTakesOfThePool()
    {
        foreach (var family in Families)
        {
            var own = Pool.Value.Where(h => h.Family == family).ToList();
            output.WriteLine($"{family.Name}: {own.Count} lines, {own.Select(h => h.Text).Distinct().Count()} distinct, on {own.Select(h => h.Card.Name).Distinct().Count()} cards");
        }
        output.WriteLine($"all: {Pool.Value.Count} lines on {Pool.Value.Select(h => h.Card.Name).Distinct().Count()} cards of the pool");
        foreach (var family in Families)
            foreach (var text in Pool.Value.Where(h => h.Family == family).Select(h => h.Text).Distinct().OrderBy(t => t, StringComparer.Ordinal))
                output.WriteLine($"  {family.Name}\t{text}");
        Families.Where(f => !f.ReadsNoLineYet).Should().OnlyContain(f => Pool.Value.Any(h => h.Family == f), "each reader takes at least one line of the pool");
        Families.Where(f => f.ReadsNoLineYet).Should().OnlyContain(f => Pool.Value.All(h => h.Family != f), "a family that reads no line yet takes none");
    }
}
