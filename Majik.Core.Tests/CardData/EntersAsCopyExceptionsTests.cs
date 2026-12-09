using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>CR 707.9b — the "except …" of a card bound from its text is part of the copy
/// effect, which otherwise takes every copiable value (CR 707.2).</summary>
public sealed class EntersAsCopyExceptionsTests : IDisposable
{
    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    [Theory]
    [InlineData("Clone", "Original", 6, 6, "Dragon", true)]
    [InlineData("Phantasmal Image", "Original", 6, 6, "Dragon,Illusion", true)]
    [InlineData("Visage Bandit", "Original", 6, 6, "Dragon,Shapeshifter,Rogue", true)]
    [InlineData("Quicksilver Gargantuan", "Original", 7, 7, "Dragon", true)]
    [InlineData("Auton Soldier", "Original", 6, 6, "Dragon", false)]
    [InlineData("Chameleon, Master of Disguise", "Chameleon, Master of Disguise", 6, 6, "Dragon", true)]
    public void ACardThatEntersAsACopy_HasTheCopiedValuesWithItsExceptions(
        string card, string name, int power, int toughness, string subtypes, bool legendary)
    {
        _game.Place(_game.Alice, new Creature(
            "Original", "{4}{R}", 6, 6, supertypes: [CardSupertype.Legendary], subtypes: [CardSubtype.Dragon]));

        var copy = (Permanent)_game.Enter(_game.Alice, card);

        var chars = (Majik.Core.Effects.CreatureCharacteristics)_game.Services.Effects.Compute(copy);
        chars.Name.Should().Be(name);
        (chars.Power, chars.Toughness).Should().Be((power, toughness));
        chars.Subtypes.Select(s => s.ToString()).Should().BeEquivalentTo(subtypes.Split(','));
        chars.Supertypes.Contains(CardSupertype.Legendary).Should().Be(legendary);
    }
}
