using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Keywords;

/// <summary>
/// Same-seed games are reproducible (issue 3546): a random choice the rules
/// make (CR 702.85a cascade's "in a random order", a library shuffle) draws
/// from the game's seeded <see cref="GameRandom"/>, not a fresh unseeded one.
/// </summary>
public class SeededRandomnessTests
{
    /// <summary>Runs <paramref name="scenario"/> twice, each time in a fresh
    /// game seeded with the same seed, and returns both results.</summary>
    private static (T First, T Second) Twice<T>(Func<TestGame, T> scenario)
    {
        T Run()
        {
            using var game = new TestGame(seed: 7);
            return scenario(game);
        }
        return (Run(), Run());
    }

    [Fact]
    public void Cascade_BottomsItsCardsInTheSameOrder_ForTheSameSeed()
    {
        // CR 702.85a — twelve lands then a 1-drop: the twelve lands go to the
        // bottom in a random order, from the game's seeded RNG.
        var (first, second) = Twice(game =>
        {
            var alice = game.Alice;
            var names = Enumerable.Range(0, 12).Select(i => $"Land {i}").ToList();
            foreach (var n in names)
            {
                var land = new Land(n);
                land.SetOwner(alice);
                game.Place(alice, land, ZoneType.Library);
            }
            var bolt = NamedCardFactory.Create("Lightning Bolt", alice);
            game.Place(alice, bolt, ZoneType.Library);

            var result = CascadeAction.Cascade(alice, sourceManaValue: 4);
            return result.Bottomed.Select(c => c.Name).ToList();
        });

        first.Should().HaveCount(12);
        second.Should().Equal(first, "the bottom order comes from the game's seeded RNG");
    }
}
