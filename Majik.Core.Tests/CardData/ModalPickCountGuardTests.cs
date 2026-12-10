using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// CR 700.2 — guard for the class: an instant or sorcery whose printed header asks for more than
/// one mode ("Choose two —", "Choose one or both —", "Choose one or more —") binds to a definition
/// that lets the caster choose that many, whichever factory or template builds it. Kozilek's
/// Command's own factory left the bounds at their (1, 1) default once spells bound by their whole
/// text (#4064), so a game asked for one mode. The minimum is the printed pick exactly; the
/// maximum is at least the printed pick (escalate and entwine raise it).
/// </summary>
[Trait("Category", "Guard")]
public class ModalPickCountGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();
    /// <summary>Spells an engine gap keeps below their printed pick, with the item that fixes it.
    /// A listed spell that passes fails the test, so it leaves the list.</summary>
    private static readonly Dictionary<string, string> KnownGaps = new()
    {
        ["Collective Brutality"] = "Majik-Gaming-LLC/majik#4295: escalate with a cost that is not mana withholds the extra modes",
        ["Collective Effort"] = "Majik-Gaming-LLC/majik#4295: escalate with a cost that is not mana withholds the extra modes",
    };

    private static readonly Regex Header = new(@"^Choose (two|three|one or both|one or more) —", RegexOptions.Multiline);

    [Fact]
    public void EveryMultiModeSpell_LetsTheCasterChooseThePrintedNumberOfModes()
    {
        var factory = new ScryfallCardFactory(Repo);
        var problems = new List<string>();
        var checkedCount = 0;
        foreach (var entity in Repo.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            if (entity.OracleText is not { } text || Header.Match(text) is not { Success: true } m) continue;
            if (entity.TypeLine is not { } type || !(type.Contains("Instant") || type.Contains("Sorcery"))) continue;
            var caster = new Player("Alice", 20);
            var (def, _) = factory.LookupSpellDefinitionWithSource(entity.Name, caster, o => o, card: factory.Create(entity.Name, caster));
            if (def is null || def.Modes.Count == 0) continue;
            checkedCount++;
            var (min, max) = ModalChooseOneTemplate.ModeBounds(m.Groups[1].Value, def.Modes.Count);
            var wrong = def.MinModes != min || def.MaxModes < max;
            if (KnownGaps.TryGetValue(entity.Name, out var gap))
            {
                if (!wrong) problems.Add($"{entity.Name} now allows its printed pick: remove it from KnownGaps ({gap})");
                continue;
            }
            if (wrong)
                problems.Add($"{entity.Name}: \"Choose {m.Groups[1].Value}\" over {def.Modes.Count} modes needs ({min}, {max}), the definition says ({def.MinModes}, {def.MaxModes})");
        }
        output.WriteLine($"{checkedCount} multi-mode spells checked");
        checkedCount.Should().BeGreaterThan(10, "the embedded pool has many such spells");
        problems.Should().BeEmpty();
    }
}
