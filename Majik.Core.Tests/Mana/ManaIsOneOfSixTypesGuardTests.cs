using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Mana;

/// <summary>
/// Step 7.1 (#4598) — CR 106.1b: mana has one of six types (white, blue,
/// black, red, green, colorless). There is no "generic mana": generic is a
/// kind of cost (CR 107.4b). The pool cannot hold a unit of any other type,
/// and no implemented card's mana ability writes the mana it makes as a bare
/// number, so nothing relies on the reading a number is given (colorless).
/// </summary>
[Trait("Category", "Guard")]
public sealed class ManaIsOneOfSixTypesGuardTests(ITestOutputHelper output)
{
    [Fact]
    public void AUnitOfMana_CannotBeGeneric()
    {
        var make = () => new ManaUnit(ManaColor.Generic, default, null, null, ManaDuration.Step);

        make.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void NoImplementedManaAbility_WritesItsManaAsANumber()
    {
        var repo = new EmbeddedCardRepository();
        var numbered = new SortedSet<string>(StringComparer.Ordinal);
        int cards = 0, abilities = 0;
        foreach (var entity in repo.Search(null, implementedOnly: true, limit: int.MaxValue))
        {
            ICard card;
            using var game = new TestGame();
            try { card = game.Game.CreateCard(game.Alice, entity.Name); }
            catch { continue; }
            cards++;
            foreach (var ability in card.Abilities.OfType<IManaAbility>())
            {
                abilities++;
                var made = ability.ManaGenerated;
                if (made.Generic != made.Colorless) numbered.Add($"{entity.Name}: {made.ToBraceString()}");
            }
        }

        output.WriteLine($"{cards} cards built, {abilities} mana abilities read");
        cards.Should().BeGreaterThan(1000, "the sweep reads the implemented pool");
        abilities.Should().BeGreaterThan(1000);
        numbered.Should().BeEmpty("mana is written by its type: {C} for colorless (CR 106.1b, 107.4c)");
    }
}
