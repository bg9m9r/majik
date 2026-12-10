using FluentAssertions;
using Majik.Core.CardText;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Catalog;

/// <summary>
/// #5343 — the ability catalog files equal what the pool, the done records and
/// the family readers give (<see cref="AbilityCatalog.Build"/>). Write them with
/// <c>MAJIK_UPDATE_CATALOG=1</c>, or run <c>tools/catalog.sh</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class AbilityCatalogGuardTests
{
    [Fact]
    public void TheCatalog_IsCurrent()
    {
        var result = AbilityCatalog.Build();
        var files = new (string Name, string Text)[]
        {
            ("rows.tsv", AbilityCatalog.FormatRows(result)),
            ("families.tsv", AbilityCatalog.FormatFamilies(result)),
            ("nodes.tsv", AbilityCatalog.FormatNodes(result)),
            ("summary.tsv", AbilityCatalog.FormatSummary(result)),
        };
        var folder = AbilityCatalog.Folder();
        if (Environment.GetEnvironmentVariable(AbilityCatalog.UpdateVariable) == "1")
        {
            Directory.CreateDirectory(folder);
            foreach (var (name, text) in files) File.WriteAllText(Path.Combine(folder, name), text);
            return;
        }

        var stale = files.Where(f =>
            !File.Exists(Path.Combine(folder, f.Name))
            || File.ReadAllText(Path.Combine(folder, f.Name)).ReplaceLineEndings("\n") != f.Text).Select(f => f.Name).ToList();
        stale.Should().BeEmpty(
            $"the catalog files under Majik.Core/CardData/Catalog are generated; {GeneratedTables.HowToRegenerate("catalog")}");
    }

    [Fact]
    public void NormalisingARow_ChangesOnlyTheOwnNameNumbersAndManaCosts()
    {
        string N(string line, params string[] names) => RowNormaliser.Normalise(line, names);
        N("Ward {1}").Should().Be("Ward {M}").And.Be(N("Ward {2}")).And.Be(N("Ward {X}"));
        N("Equip {3}").Should().Be(N("Equip {1}"));
        N("Equip Knight {1}").Should().NotBe(N("Equip {1}"));
        N("Ward—Pay 3 life.").Should().Be("Ward—Pay N life.").And.NotBe(N("Ward {2}"));
        N("Swampcycling {2}").Should().NotBe(N("Cycling {2}"));
        N("Grizzly Bears deals 3 damage to any target.", "Grizzly Bears").Should().Be("~ deals N damage to any target.");
        N("Creatures you control get +1/+1.").Should().NotBe(N("Creatures you control get -1/-1."));
        N("{T}: Add {G}.").Should().Be("{T}: Add {G}.").And.NotBe(N("{T}: Add {R}."));
        N("{2}{R}, {T}: Add {R}{G}.").Should().Be("{M}, {T}: Add {R}{G}.");
        N("{W/P}{2/U} Draw a card.").Should().Be("{M} Draw a card.");
        N("Draw two cards.").Should().Be(N("Draw three cards.")).And.Be(N("Draw 4 cards.")).And.Be(N("Draw X cards."));
        N("Two target creatures each get +X/+X.").Should().Be(N("Three target creatures each get +2/+2."));
        N("Draw two cards.").Should().NotBe(N("Discard two cards."));
    }

    [Fact]
    public void AKeywordList_IsOneAbilityPerKeyword()
    {
        RowNormaliser.Abilities("Flying, lifelink").Should().Equal("Flying", "Lifelink");
        RowNormaliser.Abilities("Flying").Should().Equal("Flying");
        RowNormaliser.Abilities("Flying, first strike, ward {2}").Should().Equal("Flying", "First strike", "Ward {2}");
        RowNormaliser.Abilities("Protection from red, from blue").Should().Equal("Protection from red, from blue");
        RowNormaliser.Abilities("Draw a card, then discard a card.").Should().Equal("Draw a card, then discard a card.");
    }

    [Fact]
    public void ARow_SplitsIntoTypedNodes_AndAnUncuttableRowIsOneLineNode()
    {
        static string[] Of(string row, string kind) =>
            [.. NodeSplitter.Split(row, kind).Select(n => n.Kind + " " + n.Reading).OrderBy(x => x, StringComparer.Ordinal)];
        Of("Flying", "keyword").Should().Equal("keyword Flying");
        Of("When ~ enters, draw a card.", "triggered").Should().Equal("effect Draw a <F>", "filter card", "trigger When ~ enters");
        Of("{T}, Sacrifice ~: Destroy target artifact.", "activated").Should()
            .Equal("cost Sacrifice ~", "cost {T}", "effect Destroy target <F>", "filter artifact");
        Of("Target creature gets +N/+N until end of turn.", "spell").Should()
            .Equal("duration until end of turn", "effect <F> gets +N/+N <DUR>", "filter target creature");
        Of("Creatures you control gain flying and haste.", "static").Should()
            .Contain("granted keyword flying").And.Contain("granted keyword haste");
        Of("Choose one —", "spell").Should().Equal("modal Choose one —");
        NodeSplitter.Split("", "static").Should().Equal([(NodeSplitter.Line, "")]);
        NodeSplitter.Split(".", "static").Should().Equal([(NodeSplitter.Line, ".")]);
    }

    [Fact]
    public void EveryNodeReading_IsOnACardAndEveryLineHasANode()
    {
        var result = AbilityCatalog.Build();
        result.Nodes.Should().OnlyContain(n => n.Cards >= 1 && n.Reading.Length > 0 || n.Kind == NodeSplitter.Line);
        result.Nodes.Select(n => n.Id).Should().OnlyHaveUniqueItems();
        // The two measures are of the same pool: the summary's rows at k cards never cover more than all cards with text.
        result.Summary.Where(m => m.Metric.StartsWith("cards wholly covered", StringComparison.Ordinal))
            .Should().OnlyContain(m => m.Done <= m.Total);
    }
}
