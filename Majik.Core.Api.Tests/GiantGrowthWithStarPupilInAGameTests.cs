using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>#5255 — Giant Growth on Heartfire Hero is cast with Star Pupil on the battlefield. The refusal seen was the harness: a Star Pupil placed with <c>Place</c> has no counter (0/0), dies at the next state-based check (CR 704.5f), and its dies trigger takes the target queued for the spell. A Star Pupil that entered (CR 614.1d) stays a 1/1.</summary>
public sealed class GiantGrowthWithStarPupilInAGameTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 8).ToArray();

    [Fact]
    public async Task GiantGrowth_OnHeartfireHero_IsCast_WithStarPupilOnTheBattlefield()
    {
        using var game = new TestGame(alice: new(Deck: Library), bob: new(Deck: Library));
        game.Enter(game.Alice, "Star Pupil");
        var hero = (Permanent)game.Place(game.Alice, "Heartfire Hero");
        var growth = game.Place(game.Alice, "Giant Growth", ZoneType.Hand);
        game.AddMana(game.Alice, "G");

        (await game.CastAsync(game.Alice, growth, hero)).Should().BeTrue("Giant Growth is cast targeting Heartfire Hero (CR 601.2c, 115.1)");
        await game.ResolveAsync();

        hero.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "valiant (CR 603.2)");
    }
}
