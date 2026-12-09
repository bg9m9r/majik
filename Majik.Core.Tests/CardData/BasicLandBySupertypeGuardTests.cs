using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3538: "basic land card" is a land with the basic supertype (CR 205.4c),
/// whatever its name: snow-covered basics and Wastes are basic. Eleven card
/// effects used to check the six basic names instead (Path to Exile,
/// Assassin's Trophy, Field of Ruin and others). They now call
/// <see cref="BasicLand.Is"/>, and this scan keeps a name set from coming back.
/// </summary>
[Trait("Category", "Guard")]
public class BasicLandBySupertypeGuardTests
{
    private static readonly Regex NameSet = new(
        @"""Plains""\s*,\s*""Island""\s*,\s*""Swamp""\s*,\s*""Mountain""\s*,\s*""Forest""",
        RegexOptions.Compiled);

    [Fact]
    public void NoCardEffect_ChecksBasicLandsByName()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        var root = Path.Combine(dir!.FullName, "Majik.Core", "CardData");
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => NameSet.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Should().BeEmpty("a basic land is found by supertype and type (BasicLand.Is), never by name");
    }

    [Theory]
    [InlineData("Snow-Covered Island", true, true)]
    [InlineData("Wastes", true, true)]
    [InlineData("Plains", false, false)]
    [InlineData("Arid Mesa", false, false)]
    public void ABasicLand_IsOneWithTheBasicSupertype(string name, bool basicSupertype, bool expected) =>
        BasicLand.Is(new Land(name, basicSupertype ? new[] { CardSupertype.Basic } : null)).Should().Be(expected);
}
