using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #3928 — CR 400.7: "if a creature dealt damage this way would die this
/// turn, exile it instead" (Anger of the Gods, Magma Spray, Lava Coil, Pillar
/// of Flame, Scorching Dragonfire, Elspeth's Smite, Spikefield Hazard, Torch
/// the Tower) names the object that was dealt damage. The same card back on
/// the battlefield (flickered, or returned by undying) is a new object that
/// dies normally. (In a real game the rider is not registered yet for these
/// cards: Majik-Gaming-LLC/majik#3979; this pins the replacement itself.)
/// </summary>
public sealed class ExileInsteadNamesTheDamagedObjectTests
{
    private static Creature OnBattlefield()
    {
        var c = new Creature("Hill Giant", "3R", 3, 3) { Zone = ZoneType.Hand };
        c.Zone = ZoneType.Battlefield;
        return c;
    }

    [Fact]
    public void TheDamagedCreature_IsExiledInstead()
    {
        var giant = OnBattlefield();
        var replacement = new AngerOfTheGodsExileInsteadReplacement(new HashSet<Creature> { giant });

        var dies = new ZoneMoveIntent(giant, ZoneType.Battlefield, ZoneType.Graveyard);
        replacement.Applies(dies, Array.Empty<object>()).Should().BeTrue();
        replacement.Replace(dies, Array.Empty<object>())!.ToZone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public void TheSameCard_FlickeredAfterTheDamage_DiesNormally()
    {
        var giant = OnBattlefield();
        var replacement = new AngerOfTheGodsExileInsteadReplacement(new HashSet<Creature> { giant });

        giant.Zone = ZoneType.Exile;        // Ephemerate
        giant.Zone = ZoneType.Battlefield;  // returns as a new object

        replacement.Applies(new ZoneMoveIntent(giant, ZoneType.Battlefield, ZoneType.Graveyard), Array.Empty<object>())
            .Should().BeFalse("the returned Giant is a new object that was not dealt damage this way (CR 400.7)");
    }
}
