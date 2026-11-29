using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Combat;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>#3729: the CR 702 keyword names a card snapshot lists, and the
/// engine marker keywords it leaves out.</summary>
public sealed class KeywordNamesTests
{
    [Theory]
    [InlineData("flying", "Flying")]
    [InlineData("first strike", "First strike")]
    [InlineData("DOUBLE STRIKE", "Double strike")]
    [InlineData("Ward", "Ward")]
    [InlineData("islandwalk", "Islandwalk")]
    [InlineData("plainscycling", "Plainscycling")]
    [InlineData("Basic landcycling", "Basic landcycling")]
    [InlineData("protection from red", "Protection from red")]
    [InlineData("Hexproof from black", "Hexproof from black")]
    [InlineData("Split second", "Split second")]
    public void AKeyword_HasItsPrintedName(string keyword, string printed)
    {
        KeywordNames.TryCanonical(keyword, out var shown).Should().BeTrue();
        shown.Should().Be(printed);
    }

    [Theory]
    [InlineData("CantBlock")]
    [InlineData("Unblockable")]
    [InlineData("Uncounterable")]
    [InlineData("AttacksEachCombat")]
    [InlineData("RevealElfOrPay3")]
    [InlineData("CantBeBlockedExceptByMinBlockers")]
    [InlineData(CombatDeclarationRules.CantAttackAloneKeyword)]
    [InlineData(CombatDeclarationRules.CantBlockAloneKeyword)]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Protection from ")]
    public void AnEngineMarker_IsNotAKeyword(string? marker)
    {
        KeywordNames.TryCanonical(marker, out _).Should().BeFalse();
    }
}
