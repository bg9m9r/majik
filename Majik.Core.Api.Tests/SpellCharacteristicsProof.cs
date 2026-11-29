using FluentAssertions;
using Majik.Core.Cards.Types;

namespace Majik.Core.Api.Tests;

/// <summary>
/// The proof of a spell's characteristics line (line 0 of the deck
/// validation table) in real games: the mana cost's colour requirement and
/// its generic part, payable with mana of any colour (CR 107.4b, 202.1, 601.2f-h), and the timing its card type
/// gives it (CR 304.1 / 307.1: an instant on the opponent's turn; a sorcery
/// not offered then).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <param name="card">The spell, in Alice's hand.</param>
    /// <param name="colour">A basic land type whose mana pays the coloured part.</param>
    /// <param name="otherColour">A basic land type whose mana cannot pay it.</param>
    /// <param name="manaValue">The cost Alice pays (X = 0 for an X spell).</param>
    /// <param name="instant">Whether the spell can be cast on the opponent's turn.</param>
    /// <param name="bobsBattlefield">What the spell needs on Bob's side to be castable.</param>
    /// <param name="mode">The mode of a modal spell.</param>
    private static async Task ProveSpellCharacteristics(
        string card, CardSubtype colour, CardSubtype otherColour, int manaValue, bool instant,
        string[] bobsBattlefield, int mode = 0)
    {
        Task<bool> Offered(CardSubtype land, int lands, bool onBobsTurn) =>
            OfferedWith(Lands(land, lands), onBobsTurn);

        async Task<bool> OfferedWith(CardSubtype[] lands, bool onBobsTurn)
        {
            var alice = new Seat { Hand = [card], Lands = lands };
            var bob = new Seat { Battlefield = bobsBattlefield };
            var t = Build(alice, bob);
            var step = new Step(true, card, () => (t.Facade.ActivePlayerId == t.Bob.Id) == onBobsTurn)
            { Mode = mode, Expected = false };
            var done = await Play(t, alice, bob, 1, onBobsTurn ? 1 : 0, step);
            var cast = done.Contains(step);
            if (cast) t.Cast.Should().Contain(card, $"{card} was offered and cast");
            return cast;
        }

        (await Offered(colour, manaValue, onBobsTurn: false))
            .Should().BeTrue($"{card} is cast on Alice's turn with {manaValue} {colour}");
        (await Offered(otherColour, manaValue, onBobsTurn: false))
            .Should().BeFalse($"{otherColour} mana cannot pay {card}'s coloured cost");
        if (manaValue > 1)
        {
            (await Offered(colour, manaValue - 1, onBobsTurn: false))
                .Should().BeFalse($"{manaValue - 1} lands cannot pay {card}'s generic part");
            // The generic part is paid with any mana: one land of the colour
            // and the rest of another colour.
            (await OfferedWith([colour, .. Lands(otherColour, manaValue - 1)], onBobsTurn: false))
                .Should().BeTrue($"{card}'s generic part is paid with {otherColour} mana");
        }
        (await Offered(colour, manaValue, onBobsTurn: true))
            .Should().Be(instant, instant
                ? $"{card} is an instant: it is cast on the opponent's turn"
                : $"{card} is a sorcery: it is not offered on the opponent's turn");
    }
}
