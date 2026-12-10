using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4999 — the family of printed lines that are wholly "[mana cost], {T}:
/// Surveil N." on a land: an activated ability that adds no mana, so it uses
/// the stack (CR 602.2, 605.1a). Every card with a definition that prints
/// the line is played in a real game: the whole cost is paid as the ability
/// is activated (the printed mana, with mana of the printed colours only,
/// and {T}; CR 602.2b, 107.4), nothing is looked at until it resolves, and
/// then its controller surveils exactly N (CR 701.25): the cards she puts
/// into her graveyard go there and the rest stay on top in her order.
/// Without the mana, with mana of other colours, or tapped, it cannot be
/// activated. What surveil does beyond the card (replacement effects, a
/// short library, the other seats) is the surveil family's mechanism proof
/// (<see cref="KeywordActionMechanismTests"/>). Activation by a controller who
/// does not own the land is not covered: every activated and mana ability of
/// the engine still keeps the owner (#5026). The citation is
/// <c>family:pay-and-tap-to-surveil(2RW;1)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PayAndTapToSurveilLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Kishla Village"] = "#5392 a game builds it with no \"{3}{G}, {T}: Surveil 2.\" ability",
        ["Tocasia's Dig Site"] = "#5392 a game builds it with no \"{3}, {T}: Surveil 1.\" ability",
    };

    public static readonly LineFamily Family = new("pay-and-tap-to-surveil", Read, NotYet);

    private static readonly Regex Shape = new(@"^((?:\{(?:[0-9]|[WUBRG])\})+), \{T\}: Surveil ([1-9][0-9]?)\.$", RegexOptions.CultureInvariant);

    /// <summary>"2RW;1" for a land's "{2}{R}{W}, {T}: Surveil 1."; null for
    /// any other line, a card that is no land, or a number of cards the
    /// surveil family's proof does not cover.</summary>
    public static string? Read(CardEntity card, string text)
    {
        if (!card.TypeLine.Split('—')[0].Contains("Land", StringComparison.Ordinal)) return null;
        if (Shape.Match(text) is not { Success: true } m) return null;
        if (int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) > KeywordActionFamilies.Get(KeywordActionFamilies.Surveil).MaxAmount) return null;
        return m.Groups[1].Value.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal) + ";" + m.Groups[2].Value;
    }

    public static TheoryData<string> Cards() => Family.Cards();

    private static readonly string[] Library = ["Plains", "Island", "Swamp", "Mountain", "Forest", "Wastes"];

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryPaidSurveilLine_PaysItsCost_AndSurveilsThePrintedNumberAsItResolves(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var cost = line.Parameters.Split(';')[0];
        var n = int.Parse(line.Parameters.Split(';')[1], CultureInfo.InvariantCulture);
        var total = ManaCost.Parse(cost).TotalValue;

        // Its controller puts every card she looks at into her graveyard, then keeps them all.
        foreach (var bin in new[] { true, false })
        {
            using var game = new TestGame(alice: new(Deck: Library), bob: new(Deck: Library));
            var land = (Permanent)game.Place(game.Alice, name);
            var ability = Surveil(land);
            var seen = game.Record<KeywordActionEvent>();
            var top = game.Alice.Zones.Library.GetCards().Take(n).ToList();
            var kept = top.AsEnumerable().Reverse().ToList();
            game.Script(game.Alice).QueueSurveilDecision(bin
                ? new SurveilAction.SurveilDecision(top, [])
                : new SurveilAction.SurveilDecision([], kept));
            // One mana more than the cost, of a colour the cost can take: it is not spent.
            game.AddMana(game.Alice, cost);
            game.AddMana(game.Alice, "C");

            (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue($"{name} is untapped and its controller has {cost}");

            // CR 602.2b — the whole cost is paid as the ability is activated.
            land.IsTapped.Should().BeTrue("{T} is part of the cost (CR 107.5)");
            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("C")), $"{name} costs exactly {cost}");
            // CR 605.1a — it adds no mana, so it uses the stack and can be responded to.
            game.Services.Stack.GetAll().Should().ContainSingle("the ability waits on the stack");
            seen.Should().BeEmpty("nothing is looked at until the ability resolves");
            game.Alice.Zones.Library.GetCards().Take(n).Should().Equal(top);

            await game.ResolveAsync();

            var done = seen.Should().ContainSingle($"{name} surveils once").Subject;
            (done.Action, done.Player, done.Amount).Should().Be((KeywordActionFamilies.Surveil, game.Alice, n), $"{name}'s controller surveils {n} (CR 701.25a)");
            done.Objects.Should().Equal(top, "she looks at the top cards of her own library");
            if (bin)
            {
                top.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard, "she put them into her graveyard");
                game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length - n);
            }
            else
            {
                game.Alice.Zones.Library.GetCards().Take(n).Should().Equal(kept, "she put them back in the order she chose");
                game.Alice.Zones.Graveyard.GetCards().Should().BeEmpty();
            }
            land.Zone.Should().Be(ZoneType.Battlefield, "the line does not sacrifice the land");
            land.IsTapped.Should().BeTrue();
            game.Players.SelectMany(p => p.Zones.Hand.GetCards()).Should().BeEmpty("surveil draws nothing");
            game.Bob.Zones.Library.GetCards().Should().HaveCount(Library.Length, "an opponent's library is not looked at");
            game.Bob.Zones.Graveyard.GetCards().Should().BeEmpty();
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));

            // Tapped, it cannot be activated again, mana or not (CR 602.5b, 107.5).
            game.AddMana(game.Alice, cost);
            var pool = game.Alice.ManaPool;
            (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse($"{name} is tapped");
            game.Alice.ManaPool.Should().Be(pool);
            game.Services.Stack.GetAll().Should().BeEmpty();
        }

        // Without all of the mana, the cost cannot be paid (CR 602.2b, 118.3): one mana short,
        // and for a cost with coloured mana, the right amount in colourless mana (CR 107.4a).
        var short1 = string.Concat(Enumerable.Repeat("C", total - 1));
        var unpayable = new List<string> { "", short1 };
        if (cost.Any(c => "WUBRG".Contains(c, StringComparison.Ordinal))) unpayable.Add(short1 + "C");
        foreach (var mana in unpayable)
        {
            using var game = new TestGame(alice: new(Deck: Library));
            var land = (Permanent)game.Place(game.Alice, name);
            var seen = game.Record<KeywordActionEvent>();
            if (mana.Length > 0) game.AddMana(game.Alice, mana);
            var pool = game.Alice.ManaPool;

            (await game.ActivateAsync(game.Alice, Surveil(land))).Should().BeFalse($"\"{mana}\" does not pay {cost}");

            land.IsTapped.Should().BeFalse($"{name} is not paid for (CR 732.1)");
            game.Alice.ManaPool.Should().Be(pool);
            game.Services.Stack.GetAll().Should().BeEmpty();
            await game.ResolveAsync();
            seen.Should().BeEmpty();
        }
    }

    private static IActivatedAbility Surveil(ICard land) =>
        land.Abilities.OfType<IActivatedAbility>().Should()
            .ContainSingle(a => !(a is IManaAbility), $"{land.Name} has the one activated ability that adds no mana").Subject;
}
