using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4942 — a keyword line printed beside a predefined token line a family
/// proves (<see cref="PredefinedTokenLinesInAGameTests"/>) and that no keyword
/// line family reads (<see cref="KeywordLineFamilyGuardTests"/>).
/// </summary>
public sealed class KeywordLinesBesidePredefinedTokensInAGameTests
{
    /// <summary>CR 702.108a — whenever its controller casts a noncreature
    /// spell it gets +1/+1 until end of turn; a creature spell does not
    /// count.</summary>
    [Theory]
    [Validates("Meticulous Artisan", 1)]
    [InlineData("Meticulous Artisan")]
    public async Task Prowess_ANoncreatureSpellGivesItPlusOnePlusOneUntilEndOfTurn(string card)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock", "Memnite"], Battlefield: [card, "Mountain"]), new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var printed = (creature.GetPower(), creature.GetToughness());
        (int, int)? afterMemnite = null, afterShock = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Memnite")),
            () =>
            {
                afterMemnite = (creature.GetPower(), creature.GetToughness());
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"));
            },
            () =>
            {
                afterShock = (creature.GetPower(), creature.GetToughness());
                return null;
            }));

        t.Problems.Should().BeEmpty();
        afterMemnite.Should().Be(printed);
        afterShock.Should().Be((printed.Item1 + 1, printed.Item2 + 1));
        (creature.GetPower(), creature.GetToughness()).Should().Be(printed, "the turn has ended");
    }
}
