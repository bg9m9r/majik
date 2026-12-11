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
/// (compared with main's copy of this file). A handler that puts both faces' abilities on the card and has no way to cast or play
/// the other one is on the second list, and no card is authored as a definition in such a layout before its item is done.
/// </summary>
[Trait("Category", "Guard")]
public sealed partial class DefinitionLayoutGuardTests
{
    private const string ThisFile = "Majik.Core.Tests/Definitions/DefinitionLayoutGuardTests.cs";

    private static readonly Layout[] NoHandlerYet =
    [
        Layout.Split, // #5483
        Layout.Prepare, // #5488
        Layout.Mutate, // #5540
    ];

    /// <summary>The builder makes the card with both faces' abilities, and the card it makes is castable as its front only
    /// (CR 712.8a, 715.3): its printed lines can be played in a game, the whole card cannot.</summary>
    private static readonly Layout[] OtherFaceOutOfReach =
    [
        Layout.Adventure, // #5484
        Layout.ModalDfc, // #5485
    ];

    [GeneratedRegex(@"^        Layout\.(\w+), // #\d+\s*$", RegexOptions.Multiline)]
    private static partial Regex Listed();

    private static IReadOnlyList<string> Incomplete(IEnumerable<CardDefinition> definitions) =>
    [
        .. definitions.Where(d => DefinitionBuild.PrintedFaceCount(d.Layout) is null || OtherFaceOutOfReach.Contains(d.Layout))
            .Select(d => $"{d.Name} ({d.Layout})"),
    ];

    [Fact]
    public void NoCardIsADefinition_InALayoutThatIsNotPlayedWhole()
    {
        var authored = NamedCardFactory.GeneratedDefinitionNames.Select(n => NamedCardFactory.DefinitionOf(n)!).ToList();

        authored.Should().NotBeEmpty("a guard over no card proves nothing");
        Incomplete(authored).Should().BeEmpty("a definition has one route, so what its layout can't cast or play yet is lost");
    }

    [Theory]
    [InlineData("Oakhame Ranger // Bring Back", "Oakhame Ranger // Bring Back (Adventure)")]
    [InlineData("Malakir Rebirth // Malakir Mire", "Malakir Rebirth // Malakir Mire (ModalDfc)")]
    [InlineData("Wear // Tear", "Wear // Tear (Split)")]
    [InlineData("Grizzly Bears", null)]
    public void ACardWhoseOtherFaceIsOutOfReach_WouldBeNamed(string card, string? named) =>
        Incomplete([EmbeddedCardRepository.Shared.GetByName(card)!.Print]).Should().BeEquivalentTo(named is null ? [] : [named]);

    /// <summary>The reason each entry is there: the card built from its definition has a second face and no option to cast it.
    /// An entry whose card has gained one fails here, and leaves the list with its item.</summary>
    [Fact]
    public void AnAdventurerCard_BuiltFromItsDefinition_OffersNoCastOfItsInset()
    {
        var game = new TestGame();
        var row = EmbeddedCardRepository.Shared.GetByName("Oakhame Ranger // Bring Back")!;
        var card = (Majik.Core.Cards.Card)DefinitionBuild.Build(row.Print, new CardBuildContext(game.Alice, row, game.Services));

        card.PrintedDefinition!.Faces.Should().HaveCount(2);
        card.AdventureSpec.Should().BeNull("when #5484 gives the definition card its inset, Adventure leaves OtherFaceOutOfReach");
    }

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
    public void TheListsOnlyShrink()
    {
        foreach (var (list, entries) in new[] { (nameof(NoHandlerYet), NoHandlerYet), (nameof(OtherFaceOutOfReach), OtherFaceOutOfReach) })
        {
            var here = Names(Ratchet.Working.Read(ThisFile), list);
            here.Should().BeEquivalentTo(entries.Select(l => l.ToString()),
                "the comparison with main reads this file, and every entry names its open item");
            // Null in a tree with no history; main without the list is the change that adds it.
            if (Ratchet.Base?.Read(ThisFile) is { } main && Names(main, list) is { Count: > 0 } before)
                here.Except(before).Should().BeEmpty($"no layout is added to {list}");
        }
    }

    private static IReadOnlyList<string> Names(string? source, string list)
    {
        var text = (source ?? "").ReplaceLineEndings("\n");
        var start = text.IndexOf($"Layout[] {list} =", StringComparison.Ordinal);
        return start < 0 ? [] : Listed().Matches(text[start..text.IndexOf("];", start, StringComparison.Ordinal)]).Select(m => m.Groups[1].Value).ToList();
    }
}
