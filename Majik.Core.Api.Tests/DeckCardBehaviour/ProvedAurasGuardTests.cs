using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4191, #4895 guard: an Aura is playable only when every printed line is
/// proved in a real game (owner decision, 2026-12-07). Each Aura on
/// <see cref="UnimplementedCards.ProvedAuras"/> names the tests of
/// <see cref="AuraSpellsInAGameTests"/> that prove its lines, and each named
/// test exists. A new entry fails here until its tests are named.
/// </summary>
public sealed class ProvedAurasGuardTests
{
    /// <summary>Per proved Aura: every printed line after "Enchant ...", and
    /// the real-game test that proves it.</summary>
    private static readonly Dictionary<string, (string Line, string Test)[]> Proofs = new(StringComparer.Ordinal)
    {
        ["All That Glitters"] =
        [
            ("Enchanted creature gets +1/+1 for each artifact and/or enchantment you control.", nameof(AuraSpellsInAGameTests.AllThatGlitters_PumpsPerArtifactAndEnchantment)),
            ("Enchanted creature gets +1/+1 for each artifact and/or enchantment you control.", nameof(AuraSpellsInAGameTests.AllThatGlitters_OnAnOpponentsCreature_CountsItsControllersPermanents)),
        ],
        ["Curiosity"] =
        [
            ("Whenever enchanted creature deals damage to an opponent, you may draw a card.", nameof(AuraSpellsInAGameTests.Curiosity_AsksYouMay_AndDrawsOnYes)),
            ("Whenever enchanted creature deals damage to an opponent, you may draw a card.", nameof(AuraSpellsInAGameTests.Curiosity_OnAnOpponentsCreature_DoesNotTriggerWhenItDamagesYou)),
        ],
        ["Dead Weight"] =
        [
            ("Enchanted creature gets -2/-2.", nameof(AuraSpellsInAGameTests.DeadWeight_KillsATwoTwo)),
        ],
        ["Ethereal Armor"] =
        [
            ("Enchanted creature gets +1/+1 for each enchantment you control and has first strike.", nameof(AuraSpellsInAGameTests.EtherealArmor_PumpsPerEnchantment_AndGrantsFirstStrike)),
            ("Enchanted creature gets +1/+1 for each enchantment you control and has first strike.", nameof(AuraSpellsInAGameTests.EtherealArmor_FirstStrike_KillsTheBlockerBeforeItDealsDamage)),
        ],
        ["Madcap Skills"] =
        [
            ("Enchanted creature gets +3/+0 and has menace.", nameof(AuraSpellsInAGameTests.MadcapSkills_PumpsAndGrantsMenace)),
            ("Enchanted creature gets +3/+0 and has menace.", nameof(AuraSpellsInAGameTests.MadcapSkills_Menace_OneCreatureCannotBlockTheEnchantedCreature)),
            ("Enchanted creature gets +3/+0 and has menace.", nameof(AuraSpellsInAGameTests.MadcapSkills_Menace_TwoCreaturesCanBlockTheEnchantedCreature)),
        ],
    };

    [Fact]
    public void EveryProvedAura_HasARealGameTestOfEveryPrintedLine()
    {
        Proofs.Keys.Should().BeEquivalentTo(UnimplementedCards.ProvedAuras);
        var tests = typeof(AuraSpellsInAGameTests).GetMethods().Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, proofs) in Proofs)
        {
            var printed = (EmbeddedCardRepository.Shared.GetByName(name)!.OracleText ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\s*\([^)]*\)", "").Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("Enchant ", StringComparison.Ordinal))
                .ToList();
            proofs.Select(p => p.Line).Distinct().Should().BeEquivalentTo(printed, $"every printed line of {name} is proved");
            foreach (var (_, test) in proofs) tests.Should().Contain(test);
        }
    }
}
