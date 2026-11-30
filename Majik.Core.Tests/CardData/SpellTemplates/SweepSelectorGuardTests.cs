using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData.SpellTemplates;
using Xunit;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #4005 guard: spell templates choose the permanents of an "all" / "each"
/// effect through the one selector (<see cref="EveryBattlefield"/> and
/// <see cref="SweepDescription"/>). A template that walks one player's
/// battlefield itself is how board wipes came to hit only their caster's
/// permanents. The walks that remain are each listed here with the text they
/// serve: "you control" / "target player controls" effects, a per-player
/// sacrifice, and walks over every player that predate the selector. The
/// list is shrink-only.
/// </summary>
public class SweepSelectorGuardTests
{
    private static readonly Regex OnePlayersBattlefield = new(
        @"\b[\w.]+\.Zones\.Battlefield\.GetCards\(\)", RegexOptions.Compiled);

    /// <summary>"file: trimmed line" -> the text it serves.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Templates/Bespoke/GleefulDemolitionTemplate.cs: .SelectMany(p => p.Zones.Battlefield.GetCards())"] = "target candidates over every player (ctx.AllPlayers)",
        ["Templates/Bespoke/MassDamageFromSourcePowerTemplate.cs: foreach (var c in pl.Zones.Battlefield.GetCards().OfType<Creature>())"] = "each creature, over every player (ChosenSpellParams.AllPlayers)",
        ["Templates/Bespoke/SacrificeCostTemplates.cs: foreach (var c in pl.Zones.Battlefield.GetCards().OfType<Creature>().ToList())"] = "each creature, over every player (ChosenSpellParams.AllPlayers)",
        ["Templates/Misc/EdictTemplates.cs: var candidates = victim.Zones.Battlefield.GetCards().OfType<Permanent>()"] = "each opponent sacrifices one of the permanents they control",
        ["Templates/Bespoke/DazzlingDenialTemplate.cs: foreach (var permanent in caster.Zones.Battlefield.GetCards())"] = "if you control a Bird",
        ["Templates/Bespoke/LoreCounterOnSagaTemplate.cs: (controller, _) => controller.Zones.Battlefield.GetCards()"] = "target Saga you control",
        ["Templates/Counters/CountersSpellFactory.cs: foreach (var c in caster.Zones.Battlefield.GetCards().OfType<Creature>())"] = "each creature you control (three helpers)",
        ["Templates/Counters/VarPumpPerCreatureTemplate.cs: var n = caster.Zones.Battlefield.GetCards().OfType<Creature>().Count();"] = "+1/+1 for each creature you control",
        ["Templates/Misc/StubBindTemplates.cs: foreach (var p in caster.Zones.Battlefield.GetCards().OfType<Creature>())"] = "untap all creatures you control",
        ["Templates/Misc/StubBindTemplates.cs: foreach (var c in caster.Zones.Battlefield.GetCards().OfType<Creature>())"] = "a +1/+1 counter on each creature you control",
        ["Templates/Tokens/MultiTargetCopyTokenTemplate.cs: return target.Zones.Battlefield.GetCards().OfType<Creature>().ToList();"] = "creatures target player controls",
        ["Templates/Tokens/MultiTargetCopyTokenTemplate.cs: return caster.Zones.Battlefield.GetCards()"] = "token you control",
        ["Templates/Tokens/MultiTargetCopyTokenTemplate.cs: return caster.Zones.Battlefield.GetCards().OfType<Creature>().ToList();"] = "creature you control",
        ["Templates/Tokens/PopulateTemplate.cs: var pick = caster.Zones.Battlefield.GetCards()"] = "creature token you control",
    };

    [Fact]
    public void SpellTemplates_WalkOnePlayersBattlefield_OnlyWhereTheTextNamesThatPlayer()
    {
        var root = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "SpellTemplates");
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel == "EveryBattlefield.cs") continue; // the selector itself
            foreach (var line in File.ReadLines(file))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                if (OnePlayersBattlefield.IsMatch(trimmed)) found.Add($"{rel}: {trimmed}");
            }
        }

        found.Except(Allowed.Keys).Should().BeEmpty(
            "an all/each effect selects through EveryBattlefield and SweepDescription (#4005); list a new one-player walk only with the text that limits it to that player");
        Allowed.Keys.Except(found).Should().BeEmpty("a listed walk is gone: remove its entry");
    }

    [Theory]
    [InlineData("creatures")]
    [InlineData("non-Pirate creature")]
    [InlineData("Dragon creatures")]
    [InlineData("non-Dragon creatures")]
    [InlineData("creature without flying")]
    [InlineData("creatures that entered this turn")]
    [InlineData("creatures [with mana value 2 or less]")]
    [InlineData("creature your opponents control")]
    [InlineData("attacking creatures")]
    [InlineData("creature except for creatures you control with flying")]
    public void SweepDescription_ReadsEveryDescriptionAnImplementedSweeperPrints(string text) =>
        SweepDescription.Parse(text).Should().NotBeNull();

    [Theory]
    [InlineData("other creatures")]
    [InlineData("creature with power 4 or greater")]
    [InlineData("white and/or blue creature")]
    [InlineData("tapped creatures")]
    public void SweepDescription_DoesNotGuessAtWordsItCannotRead(string text) =>
        SweepDescription.Parse(text).Should().BeNull("a sweep it cannot read is not bound rather than choosing other creatures");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
