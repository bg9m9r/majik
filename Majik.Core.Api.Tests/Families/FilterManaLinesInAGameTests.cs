using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4999 — the family of printed lines that are wholly "{A/B}, {T}: Add
/// {A}{A}, {A}{B}, or {B}{B}." (the filter lands): a mana ability whose cost
/// is one hybrid mana and {T} (CR 605.1a, 602.2b). Every card with a
/// definition that prints the line is played in a real game: the hybrid
/// symbol is paid with one mana of either of its colours and no other (CR
/// 107.4e), the land taps, exactly the two mana of the chosen combination
/// are added, the paid mana is gone and nothing uses the stack; with mana
/// of another colour or colourless mana, with no mana, or tapped, it adds
/// nothing. Activation by a controller who does not own the land is not
/// covered: every activated and mana ability of the engine still keeps the
/// owner (#5026). The citation is <c>family:filter-mana(W/U)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class FilterManaLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("filter-mana", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(
        @"^\{([WUBRG])/([WUBRG])\}, \{T\}: Add \{([WUBRG])\}\{([WUBRG])\}, \{([WUBRG])\}\{([WUBRG])\}, or \{([WUBRG])\}\{([WUBRG])\}\.$",
        RegexOptions.CultureInvariant);

    /// <summary>"W/U" for "{W/U}, {T}: Add {W}{W}, {W}{U}, or {U}{U}."; null for any other line.</summary>
    public static string? Read(string text)
    {
        if (Shape.Match(text) is not { Success: true } m) return null;
        var (a, b) = (m.Groups[1].Value, m.Groups[2].Value);
        var printed = string.Concat(Enumerable.Range(3, 6).Select(i => m.Groups[i].Value));
        return a != b && printed == a + a + a + b + b + b ? $"{a}/{b}" : null;
    }

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryFilterLandLine_TakesOneManaOfEitherColour_AndAddsTheChosenTwo(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var colours = line.Parameters.Split('/');
        var (a, b) = (colours[0], colours[1]);
        var outputs = new[] { a + a, a + b, b + b };
        var others = new[] { "W", "U", "B", "R", "G", "C" }.Except(colours).ToArray();

        foreach (var output in outputs)
        {
            var mana = ManaCost.Parse(output);

            // CR 107.4e — the hybrid symbol is paid with one mana of either colour.
            foreach (var paidWith in colours)
            {
                using var game = new TestGame();
                var card = (Permanent)game.Place(game.Alice, name);
                var ability = Filter(card, mana);
                game.AddMana(game.Alice, paidWith);

                (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability)))
                    .Should().BeTrue($"{name} is paid for with {{{paidWith}}}");

                game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana),
                    $"{name} takes the {{{paidWith}}} for {{{a}/{b}}} and adds exactly {output} (CR 605.1a)");
                card.IsTapped.Should().BeTrue("{T} is part of the cost (CR 107.5)");
                card.Zone.Should().Be(ZoneType.Battlefield);
                game.Services.Stack.GetAll().Should().BeEmpty("a mana ability does not use the stack (CR 605.3b)");
                (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
                game.Bob.ManaPool.IsEmpty.Should().BeTrue();

                // Tapped, it does nothing more, mana to pay or not (CR 602.5b).
                game.AddMana(game.Alice, paidWith);
                var before = game.Alice.ManaPool;
                foreach (var again in card.Abilities.OfType<ManaAbility>().ToList())
                    await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, again));
                game.Alice.ManaPool.Should().Be(before, $"{name} is tapped");
            }

            // No other mana pays a hybrid symbol: not another colour, not colourless (CR 107.4e, 118.3).
            foreach (var wrong in others)
            {
                using var game = new TestGame();
                var card = (Permanent)game.Place(game.Alice, name);
                game.AddMana(game.Alice, wrong + wrong);
                var before = game.Alice.ManaPool;

                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, Filter(card, mana)));

                game.Alice.ManaPool.Should().Be(before, $"{{{wrong}}} does not pay {{{a}/{b}}}: {name} adds nothing and takes nothing");
                card.IsTapped.Should().BeFalse($"{name} is not paid for");
            }

            // With nothing to pay with, the cost cannot be paid (CR 602.2b, 118.3).
            using (var game = new TestGame())
            {
                var card = (Permanent)game.Place(game.Alice, name);
                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, Filter(card, mana)));
                game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{name} is not paid for: it adds nothing");
                card.IsTapped.Should().BeFalse();
            }
        }

        // The three printed combinations are all the line offers, and none of them is free.
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Place(game.Alice, name);
            var paid = card.Abilities.OfType<ManaAbility>().Where(x => x.ExtraCost is not null || x.HasAdditionalCost).ToList();
            paid.Select(x => x.ManaGenerated).Should().BeEquivalentTo(outputs.Select(ManaCost.Parse),
                $"{name} prints {a}{a}, {a}{b} and {b}{b} for its hybrid cost and nothing else");
            card.Abilities.OfType<ManaAbility>().Except(paid).Select(x => x.ManaGenerated).Should().OnlyContain(
                free => free.TotalValue == 1, $"{name} adds two mana only for {{{a}/{b}}}");
        }
    }

    private static ManaAbility Filter(ICard card, ManaCost mana) =>
        card.Abilities.OfType<ManaAbility>().Where(x => x.ManaGenerated == mana && x.ExtraCost is not null)
            .Should().ContainSingle($"{card.Name} has one mana ability that adds this mana for a cost").Subject;
}
