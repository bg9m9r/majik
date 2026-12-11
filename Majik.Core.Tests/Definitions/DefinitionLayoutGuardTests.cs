using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Definitions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// #5538. A layout a pool card uses has a handler in <see cref="DefinitionBuild"/>, or is on the list
/// below beside its open item. The list only shrinks: a layout that gets its handler leaves it, and none is added to it
/// (compared with main's copy of this file).
/// </summary>
[Trait("Category", "Guard")]
public sealed partial class DefinitionLayoutGuardTests
{
    private const string ThisFile = "Majik.Core.Tests/Definitions/DefinitionLayoutGuardTests.cs";

    private static readonly Layout[] NoHandlerYet =
    [
        Layout.Split, // #5483
        Layout.Adventure, // #5484
        Layout.Leveler, // #5382
        Layout.Class, // #5540
        Layout.Saga, // #5540
        Layout.Case, // #5540
        Layout.Prepare, // #5488
        Layout.Mutate, // #5540
        Layout.Prototype, // #5382
    ];

    [GeneratedRegex(@"^        Layout\.(\w+), // #\d+\s*$", RegexOptions.Multiline)]
    private static partial Regex Listed();

    [Fact]
    public void EveryLayoutOfThePool_HasAHandlerOrIsListed()
    {
        // The definition's layout: a reversible printing is read as its ordinary card.
        var used = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Select(row => row.Print.Layout).Distinct();

        used.Where(layout => DefinitionBuild.PrintedFaceCount(layout) is null)
            .Should().BeEquivalentTo(NoHandlerYet,
                "a new layout needs a handler in DefinitionBuild, and one that got its handler leaves the list");
    }

    [Fact]
    public void TheListOnlyShrinks()
    {
        Names(Ratchet.Working.Read(ThisFile)).Should().BeEquivalentTo(NoHandlerYet.Select(l => l.ToString()),
            "the comparison with main reads this file, and every entry names its open item");
        // Null in a tree with no history, and on the change that adds the list.
        if (Ratchet.Base?.Read(ThisFile) is not { } main) return;

        Names(Ratchet.Working.Read(ThisFile)).Except(Names(main)).Should().BeEmpty("no layout is added to the list");
    }

    private static IReadOnlyList<string> Names(string? source) =>
        Listed().Matches((source ?? "").ReplaceLineEndings("\n")).Select(m => m.Groups[1].Value).ToList();
}
