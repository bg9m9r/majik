using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #5110 — "Activate only once each turn" (CR 602.5b; boast, CR 702.142a) has
/// one mechanism: the count the object keeps, set by
/// <see cref="ActivatedAbility.OnceEachTurn"/> or
/// <see cref="ManaAbility.OnceEachTurnLine"/>. A card that limits its ability
/// with a flag or counter of its own carries neither, and fails here: the card
/// text is read, not the factory's code. A card with no factory has no code to
/// hand-roll a lock in; the line it does not build is its record's to prove.
/// </summary>
[Trait("Category", "Guard")]
public sealed class OnceEachTurnLockGuardTests
{
    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.CultureInvariant);

    // A line of the card itself: an ability it grants in quotes is another's.
    private static readonly Regex Limited = new(
        "^(?:Boast — [^\"]+|[^\"]*:[^\"]*Activate (?:this ability )?only [^.\"]*once each turn[^\"]*)$",
        RegexOptions.CultureInvariant);

    private static int LimitedLines(CardEntity row) =>
        (row.OracleText ?? "").Split('\n').Count(line => Limited.IsMatch(Reminder.Replace(line, "").Trim()));

    [Fact]
    public void EveryFactoryCard_PutsItsOnceEachTurnLimitOnTheMechanism()
    {
        var cards = EmbeddedCardRepository.Shared
            .Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => LimitedLines(row) > 0 && ImplementedCardNames.FactoryBackedNames.Contains(row.Name))
            .OrderBy(row => row.Name, StringComparer.Ordinal)
            .ToList();
        cards.Select(c => c.Name).Should().Contain(
            ["Blazing Rootwalla", "Hired Claw", "Quirion Ranger", "Steel Hellkite", "Three Tree Mascot",
                "Usher of the Fallen", "Wall of Roots", "Wirewood Symbiote"],
            "the guard reads the cards it was written for");

        var missing = new List<string>();
        var missingBoast = new List<string>();
        foreach (var row in cards)
        {
            using var game = new TestGame();
            var card = game.Place(game.Alice, row.Name, ZoneType.Hand);
            var limited = card.Abilities.OfType<ActivatedAbility>().Count(a => a.OnceEachTurn)
                + card.Abilities.OfType<ManaAbility>().Select(a => a.OnceEachTurnLine).OfType<string>().Distinct().Count();
            if (limited < LimitedLines(row)) missing.Add(row.Name);

            var boastLines = (row.OracleText ?? "").Split('\n')
                .Count(line => line.StartsWith(Majik.Core.Keywords.BoastAbility.Keyword + " — ", StringComparison.Ordinal));
            if (card.Abilities.OfType<ActivatedAbility>().Count(a => a.IsBoast) < boastLines)
                missingBoast.Add(row.Name);
        }

        missingBoast.Should().BeEmpty("CR 702.142: a printed boast uses the same restriction and activation identity");
        missing.Should().BeEmpty(
            "\"activate only once each turn\" is ActivatedAbility.OnceEachTurn (a mana ability: ManaAbility.OnceEachTurnLine), "
            + "never a flag, counter or event handler of the card's own");
    }
}
