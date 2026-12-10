using Majik.TestSupport;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #4005 guard: a template that refuses a text (it recognises its sweep but
/// cannot read the description) ends the search for a template, so no lower
/// template binds part of the card (Martial Coup making its soldiers without
/// its wrath). <c>sweep-refusals.tsv</c> lists every card in the pool whose
/// binding a refusal changes: the template that refused and the one that
/// would otherwise have bound part of it. Regenerate it with
/// <c>MAJIK_UPDATE_SWEEP_REFUSALS=1</c> and review the diff: a new row is a
/// card that no longer binds partially; a row that goes is a card a
/// template now reads in full, or one that binds partially again.
/// </summary>
[Trait("Category", "Guard")]
public class TemplateRefusalGuardTests
{
    [Fact]
    public void EveryCardWhoseBindingARefusalChanges_IsListed()
    {
        var repo = new EmbeddedCardRepository();
        var caster = new Player("Caster", 20);
        var rows = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entity in repo.Search(null, implementedOnly: false, limit: 100_000)
                     .Where(e => e.TypeLine.Contains("Instant", StringComparison.Ordinal)
                         || e.TypeLine.Contains("Sorcery", StringComparison.Ordinal))
                     .Where(e => !RefreshedCards.IsRefused(e))
                     .DistinctBy(e => e.Name, StringComparer.Ordinal))
        {
            var refusals = new List<SpellTemplateRegistry.Refusal>();
            using (SpellTemplateRegistry.RecordRefusals(refusals))
            {
                var ctx = new SpellBindContext(entity, caster, o => o, null, null);
                try { OracleSpellBinder.Registry.TryBind(ctx); }
                catch (Exception) { /* a template that throws is not this guard's concern */ }
            }
            foreach (var r in refusals.Where(r => r.WouldHaveBound is not null))
            {
                rows.Add($"{entity.Name}\t{(repo.IsImplemented(entity.Name) ? "yes" : "no")}\t{r.Template}\t{r.WouldHaveBound}");
            }
        }

        var path = Path.Combine(RepoRoot(), "Majik.Core.Tests", "CardData", "SpellTemplates", "sweep-refusals.tsv");
        var text = new StringBuilder("card\timplemented\trefused by\twould otherwise bind\n");
        foreach (var row in rows) text.Append(row).Append('\n');
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_SWEEP_REFUSALS") == "1")
            File.WriteAllText(path, text.ToString());

        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(text.ToString(),
            $"sweep-refusals.tsv lists every card a refusal keeps from a partial binding; {GeneratedTables.HowToRegenerate("refusals")}");
    }

    /// <summary>A sweep whose description goes on past its kind with words
    /// the selector cannot read binds nothing at all: no template drops the
    /// words and binds the rest (Brotherhood's End destroying every
    /// artifact).</summary>
    [Theory]
    [InlineData("Destroy all artifacts named Wirefly.")]
    [InlineData("Destroy all enchantments of the chosen type.")]
    [InlineData("Destroy all lands target player controls.")]
    [InlineData("Destroy all nonland permanents with mana value X or less.")]
    [InlineData("Destroy all artifacts and creatures with mana value equal to that number.")]
    [InlineData("Destroy all creatures with power 4 or greater.")]
    [InlineData("Destroy all creatures with power 4 or greater. You gain 2 life.")]
    [InlineData("Puncture deals 2 damage to each creature with power 4 or greater.")]
    [InlineData("Puncture deals X damage to each creature named Wirefly.")]
    [InlineData("Puncture deals 3 damage to each creature and each planeswalker you control.")]
    [InlineData("Puncture deals X damage to each creature without flying and each player instead.")]
    public void ASweepWithWordsAfterItsKindThatAreNotRead_BindsNothing(string oracle)
    {
        var entity = new CardEntity { Name = "Puncture", OracleText = oracle, TypeLine = "Sorcery", ManaCost = "{X}{R}" };
        OracleSpellBinder.Registry.TryBind(new SpellBindContext(entity, new Player("Caster", 20), o => o, null, null))
            .Should().BeNull("a word after the kind that the selector does not read must not be dropped");
    }

    /// <summary>The same sweeps read in full bind (the control for the
    /// theory above).</summary>
    [Theory]
    [InlineData("Destroy all artifacts.")]
    [InlineData("Destroy all artifacts with mana value 3 or less.")]
    [InlineData("Destroy all nonland permanents your opponents control.")]
    [InlineData("Destroy all artifacts, creatures, and lands.")]
    [InlineData("Destroy all permanents except for artifacts and lands.")]
    [InlineData("Destroy all creatures.")]
    [InlineData("Puncture deals 2 damage to each creature without flying.")]
    [InlineData("Puncture deals X damage to each creature without flying and each player.")]
    [InlineData("Puncture deals 3 damage to each creature and each planeswalker.")]
    public void TheSameSweepReadInFull_Binds(string oracle)
    {
        var entity = new CardEntity { Name = "Puncture", OracleText = oracle, TypeLine = "Sorcery", ManaCost = "{X}{R}" };
        OracleSpellBinder.Registry.TryBind(new SpellBindContext(entity, new Player("Caster", 20), o => o, null, null))
            .Should().NotBeNull();
    }

    private static readonly Regex TemplateLoop = new(@"\bOrderedTemplates\b(?!\s*\.FirstOrDefault\(t => string\.Equals\(t\.Name)", RegexOptions.Compiled);

    /// <summary>Every search over the templates goes through the registry's
    /// <c>FirstBinding</c> / <c>FirstExtraction</c>, which end at a refusal;
    /// a loop of its own would let a lower template bind part of a refused
    /// text. Looking a template up by its name is not a search.</summary>
    [Fact]
    public void OnlyTheRegistrySearchesTheTemplates()
    {
        var root = Path.Combine(RepoRoot(), "Majik.Core");
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.EndsWith("SpellTemplates/SpellTemplateRegistry.cs", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                if (!trimmed.Contains("OrderedTemplates", StringComparison.Ordinal)) continue;
                // A lookup by name: "OrderedTemplates" then ".FirstOrDefault(t => string.Equals(t.Name" on the next line.
                var next = i + 1 < lines.Length ? lines[i + 1].Trim() : "";
                if (next.StartsWith(".FirstOrDefault(t => string.Equals(t.Name", StringComparison.Ordinal)) continue;
                if (!TemplateLoop.IsMatch(trimmed)) continue;
                found.Add($"{rel}: {trimmed}");
            }
        }
        found.Should().BeEmpty("a template search goes through SpellTemplateRegistry.FirstBinding or FirstExtraction (#4005)");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
