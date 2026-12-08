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
/// "{1}, {T}: Add {X}{Y}." (the Signets): a mana ability with a mana cost
/// (CR 605.1a, 602.2b). Every card with a definition that prints the line is
/// played in a real game: with one mana of any type to pay {1} it taps and
/// adds exactly the two printed mana, the paid mana is gone, and nothing uses
/// the stack; with no mana to pay it does nothing; tapped it does nothing.
/// The citation is <c>family:pay-and-tap-for-mana(1;UB)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PaidManaLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("pay-and-tap-for-mana", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(@"^\{1\}, \{T\}: Add ((?:\{[WUBRGC]\}){1,3})\.$", RegexOptions.CultureInvariant);

    /// <summary>"1;UB" for "{1}, {T}: Add {U}{B}."; null for any other line.</summary>
    public static string? Read(string text) =>
        Shape.Match(text) is { Success: true } m
            ? "1;" + m.Groups[1].Value.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal)
            : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryPaidManaLine_TakesOneMana_AndAddsExactlyThePrintedMana(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var mana = ManaCost.Parse(line.Parameters.Split(';')[1]);

        // Paid with colourless mana, and with mana of a colour it does not add.
        foreach (var paidWith in new[] { "C", "W", "U", "B", "R", "G" })
        {
            using var game = new TestGame();
            var card = (Permanent)game.Place(game.Alice, name);
            var ability = Paid(card, mana);
            game.AddMana(game.Alice, paidWith);

            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));

            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana),
                $"{name} takes the {{{paidWith}}} for {{1}} and adds exactly {line.Parameters.Split(';')[1]} (CR 605.1a, 107.4b)");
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
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Place(game.Alice, name);
            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, Paid(card, mana)));
            game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{name} is not paid for: it adds nothing");
            card.IsTapped.Should().BeFalse();
        }

        // It has no mana ability without the {1}.
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Place(game.Alice, name);
            card.Abilities.OfType<ManaAbility>().Where(a => a.ExtraCost is null && !a.HasAdditionalCost)
                .Should().BeEmpty($"{name} prints no \"{{T}}: Add\" without a mana cost");
        }
    }

    private static ManaAbility Paid(ICard card, ManaCost mana) =>
        card.Abilities.OfType<ManaAbility>().Where(a => a.ManaGenerated == mana && a.ExtraCost is not null)
            .Should().ContainSingle($"{card.Name} has one mana ability that adds this mana for a cost").Subject;
}
