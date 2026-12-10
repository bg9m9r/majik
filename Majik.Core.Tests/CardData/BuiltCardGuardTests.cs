using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4593 — <c>BuiltCard</c> asks which class a card was built as. That is a
/// question for definition building only: during a game an object's types are
/// its layer-computed ones (CR 205.1b, 613.1d), read through
/// <c>CurrentTypes</c>. So every use stays under <c>Majik.Core/CardData</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class BuiltCardGuardTests
{
    [Fact]
    public void BuiltCard_IsUsedOnlyInDefinitionBuilding()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var cardData = Path.Combine(core, "CardData") + Path.DirectorySeparatorChar;

        var outside = Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => !f.StartsWith(cardData, StringComparison.OrdinalIgnoreCase))
            .Where(f => File.ReadAllText(f).Contains("BuiltCard."))
            .Select(f => Path.GetRelativePath(core, f))
            .ToList();

        outside.Should().BeEmpty(
            "an effect, a cost, a target filter or a rule reads CurrentTypes or IsEffectivelyCreature, never the class a card was built as");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
