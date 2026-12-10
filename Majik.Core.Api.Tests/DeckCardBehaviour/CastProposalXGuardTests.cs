using System.Reflection;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4437 guard (CR 601.3a). CostReduction.LeastAllowedX answers
/// whether an {X} spell may be begun by trying X only up to a bound. These
/// pin that bound: for every implemented spell with {X} in its mana cost it
/// agrees with trying every X, and every mana-value restriction the registry
/// takes is part of the bound.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class CastProposalXGuardTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static IReadOnlyList<Card> ImplementedXSpells() =>
        ImplementedCardNames.All
            .Select(Repo.GetByName)
            .Where(e => e is not null && ManaCost.Parse(e.ManaCost ?? "").HasX && !(e.ManaCost ?? "").Contains("//"))
            .Select(e => (Card)DeckCardShellBuilder.Build(e!))
            .ToList();

    private static IEnumerable<(string Name, Action<Player> Register)> Restrictions()
    {
        void Even(Player p) => CastingRestrictions.AddEvenManaValueCastBlock(new object(), p);
        void Exact(int n) => CastingRestrictions.AddNoncreatureManaValueBlock(new object(), n);
        void AtLeast(int n) => CastingRestrictions.AddNoncreatureManaValueAtLeastBlock(new object(), n);

        yield return ("none", _ => { });
        yield return ("even", Even);
        for (var n = 0; n <= 9; n++)
        {
            var number = n;
            yield return ($"exact {number}", _ => Exact(number));
            yield return ($"even, exact {number}", p => { Even(p); Exact(number); });
            yield return ($"at least {number}", _ => AtLeast(number));
            yield return ($"even, at least {number}", p => { Even(p); AtLeast(number); });
        }
        yield return ("every number to 9", _ => { for (var n = 0; n <= 9; n++) Exact(n); });
        yield return ("even, every odd number to 9", p => { Even(p); for (var n = 1; n <= 9; n += 2) Exact(n); });
        yield return ("X cost block", _ => CastingRestrictions.AddNoncreatureXCostBlock(new object()));
    }

    [Fact]
    public void TheSmallestLegalX_IsTheOneFoundByTryingEveryX()
    {
        var spells = ImplementedXSpells();
        spells.Select(s => s.Name).Should().Contain(["Endless One", "Hydroid Krasis", "Chalice of the Void"]);
        var player = new TestGame().Bob;
        var wrong = new List<string>();

        foreach (var (name, register) in Restrictions())
        {
            using var scope = CastingRestrictions.PushScope();
            register(player);
            foreach (var spell in spells)
            {
                var expected = Enumerable.Range(0, 60).Cast<int?>()
                    .FirstOrDefault(x => Majik.Core.Costs.CostReduction.IsXAllowed(spell, player, x!.Value));
                var actual = Majik.Core.Costs.CostReduction.LeastAllowedX(spell, player);
                if (actual != expected)
                    wrong.Add($"{spell.Name} {spell.ManaCost} under {name}: {actual?.ToString() ?? "none"}, not {expected?.ToString() ?? "none"}");
            }
        }

        wrong.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, null)]
    public void ACostThatDeclaresX_LeavesNoOtherChoice(int declared, int? expected)
    {
        // CR 107.3b — a Shoal's pitch cost fixes X; {X}{G}{G} is odd for X = 1.
        var player = new TestGame().Bob;
        using var scope = CastingRestrictions.PushScope();
        CastingRestrictions.AddEvenManaValueCastBlock(new object(), player);
        var shoal = NourishingShoalFactory.Create(player);
        var pitch = NourishingShoalFactory.BuildAlternativeCost(declared, shoal);

        Majik.Core.Costs.CostReduction.LeastAllowedX(shoal, player, pitch).Should().Be(expected);
    }

    [Fact]
    public void EveryManaValueRestriction_IsPartOfTheSearchBound()
    {
        var adders = typeof(CastingRestrictions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.StartsWith("Add", StringComparison.Ordinal) && m.Name.Contains("ManaValue", StringComparison.Ordinal)
                && m.GetParameters().Any(p => p.ParameterType == typeof(int)))
            .ToList();
        adders.Should().NotBeEmpty();

        var bob = new TestGame().Bob;
        foreach (var add in adders)
        {
            using var scope = CastingRestrictions.PushScope();
            add.Invoke(null, add.GetParameters()
                .Select(p => p.ParameterType == typeof(int) ? 41 : p.ParameterType == typeof(Player) ? bob : new object())
                .ToArray());

            CastingRestrictions.HighestRestrictedManaValue.Should().Be(41, "{0} names a mana value", add.Name);
        }
    }
}
