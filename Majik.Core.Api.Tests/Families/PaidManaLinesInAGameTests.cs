using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly
/// "{1}, {T}: Add {X}{Y}." (the Signets) or "{1}, {T}: Add one mana of any
/// color." (#4999): a mana ability with a mana cost (CR 605.1a, 602.2b).
/// Every card with a definition that prints the line is played in a real
/// game: with one mana of any type to pay {1} it taps and adds exactly the
/// printed mana (for "any color", one mana of the colour its controller
/// chooses, each of the five and no colourless mana, CR 105.1, 106.1b), the
/// paid mana is gone, and nothing uses the stack; with no mana to pay it does
/// nothing; tapped it does nothing. The citations are
/// <c>family:pay-and-tap-for-mana(1;UB)</c> and
/// <c>family:pay-and-tap-for-mana(1;any color)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PaidManaLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("pay-and-tap-for-mana", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(@"^\{1\}, \{T\}: Add ((?:\{[WUBRGC]\}){1,3})\.$", RegexOptions.CultureInvariant);

    /// <summary>The line of #4999: one mana of a colour chosen as the ability is activated.</summary>
    public const string AnyColorLine = "{1}, {T}: Add one mana of any color.";

    public const string AnyColor = "any color";

    private static readonly string[] Colors = ["W", "U", "B", "R", "G"];

    /// <summary>"1;UB" for "{1}, {T}: Add {U}{B}."; "1;any color" for
    /// "{1}, {T}: Add one mana of any color."; null for any other line.</summary>
    public static string? Read(string text) =>
        text == AnyColorLine ? "1;" + AnyColor
        : Shape.Match(text) is { Success: true } m
            ? "1;" + m.Groups[1].Value.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal)
            : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryPaidManaLine_TakesOneMana_AndAddsExactlyThePrintedMana(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var printed = line.Parameters.Split(';')[1];
        // "One mana of any color" is one choice of five (CR 105.1): each is played.
        var choices = printed == AnyColor ? Colors : [printed];

        foreach (var choice in choices)
        // Paid with colourless mana, and with mana of a colour it does not add.
        foreach (var paidWith in new[] { "C", "W", "U", "B", "R", "G" })
        {
            var mana = ManaCost.Parse(choice);
            using var game = new TestGame();
            var card = (Permanent)game.Place(game.Alice, name);
            var ability = Paid(card, mana);
            game.AddMana(game.Alice, paidWith);

            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));

            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana),
                $"{name} takes the {{{paidWith}}} for {{1}} and adds exactly {choice} (CR 605.1a, 107.4b)");
            card.IsTapped.Should().BeTrue("{T} is part of the cost (CR 107.5)");
            card.Zone.Should().Be(ZoneType.Battlefield);
            game.Services.Stack.GetAll().Should().BeEmpty("a mana ability does not use the stack (CR 605.3b)");
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
            game.Bob.ManaPool.IsEmpty.Should().BeTrue();

            // Tapped, it does nothing more, mana to pay or not (CR 602.5b).
            game.AddMana(game.Alice, "C");
            var before = game.Alice.ManaPool;
            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));
            game.Alice.ManaPool.Should().Be(before, $"{name} is tapped");
        }

        // With nothing to pay {1}, the cost cannot be paid: nothing happens (CR 602.2b, 118.3).
        foreach (var mana in choices.Select(ManaCost.Parse))
        {
            using var game = new TestGame();
            var card = (Permanent)game.Place(game.Alice, name);
            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, Paid(card, mana)));
            game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{name} is not paid for: it adds nothing");
            card.IsTapped.Should().BeFalse();
        }

        // It adds for {1} what the line prints and nothing else, and what it
        // adds for {T} alone is another line's (a land's "{T}: Add {C}.").
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Place(game.Alice, name);
            card.Abilities.OfType<ManaAbility>().Where(a => a.ExtraCost is not null || a.HasAdditionalCost)
                .Select(a => a.ManaGenerated).Should().BeEquivalentTo(choices.Select(ManaCost.Parse),
                    $"{name} adds {printed} for {{1}} and nothing else for a cost");
            var free = card.Abilities.OfType<ManaAbility>().Where(a => a.ExtraCost is null && !a.HasAdditionalCost).ToList();
            var freeLines = TapForManaLinesInAGameTests.All.Where(l => l.Card == name).SelectMany(l => l.Options).ToList();
            free.Select(a => a.ManaGenerated).Should().BeEquivalentTo(freeLines.Select(ManaCost.Parse),
                $"{name} prints {(freeLines.Count == 0 ? "no \"{T}: Add\" without a mana cost" : "\"{T}: Add\" for " + string.Join(", ", freeLines) + " only")}");
        }
    }

    private static ManaAbility Paid(ICard card, ManaCost mana) =>
        card.Abilities.OfType<ManaAbility>().Where(a => a.ManaGenerated == mana && a.ExtraCost is not null)
            .Should().ContainSingle($"{card.Name} has one mana ability that adds this mana for a cost").Subject;
}
