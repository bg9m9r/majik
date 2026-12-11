using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// CR 110.4. "Permanent card" has one list of types, <see cref="CurrentTypes.IsPermanentCard"/>.
/// A hand-written copy leaves Battle out, so a Siege is not returned or put onto the battlefield.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PermanentCardTypesGuardTests
{
    // A chain of "has this type" tests joined by "or", over one or several lines.
    private const string Test = @"(?:[\w.]+\.)?HasType\((?:\w+,\s*)?(?:[\w.]+\.)?CardType\.\w+\)";
    private static readonly Regex Chain = new(Test + @"(?:\s*\|\|\s*" + Test + ")+", RegexOptions.Compiled);
    private static readonly string[] OldPermanentTypes = ["Artifact", "Creature", "Enchantment", "Planeswalker"];

    [Fact]
    public void NoSourceListsThePermanentTypesWithoutBattle()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Majik.sln"))) root = root.Parent;
        root.Should().NotBeNull();

        var offenders =
            from project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" }
            from file in Directory.EnumerateFiles(Path.Combine(root!.FullName, project), "*.cs", SearchOption.AllDirectories)
            let code = Regex.Replace(File.ReadAllText(file), @"//[^\n]*", "")
            from Match chain in Chain.Matches(code)
            let named = Regex.Matches(chain.Value, @"CardType\.(\w+)").Select(m => m.Groups[1].Value).ToHashSet()
            where OldPermanentTypes.All(named.Contains) && !named.Contains("Battle")
            select Path.GetFileName(file);

        offenders.Should().BeEmpty("use CurrentTypes.IsPermanentCard or IsNonlandPermanentCard (CR 110.4)");
    }

    [Theory]
    [InlineData(CardType.Artifact, true)]
    [InlineData(CardType.Battle, true)]
    [InlineData(CardType.Creature, true)]
    [InlineData(CardType.Enchantment, true)]
    [InlineData(CardType.Land, true)]
    [InlineData(CardType.Planeswalker, true)]
    [InlineData(CardType.Instant, false)]
    [InlineData(CardType.Sorcery, false)]
    public void APermanentCardHasAPermanentType(CardType type, bool permanent)
    {
        var card = new Card("Probe", "", [type]);

        CurrentTypes.IsPermanentCard(card).Should().Be(permanent);
        CurrentTypes.IsNonlandPermanentCard(card).Should().Be(permanent && type != CardType.Land);
    }
}
