using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3715 — Generous Ent: "When this creature enters, create a Food token."
/// (CR 603.6a, 111.10b). A real game through <see cref="GameFacade"/> with a
/// deck-built Generous Ent cast by a remote seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class GenerousEntInAGameTests
{
    [Fact]
    public async Task GenerousEnt_Enters_AndItsControllerGetsAFood_NoOneGainsLife()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Generous Ent" }, Battlefield: new[] { "Forest", "Forest", "Forest", "Forest", "Forest", "Forest" }),
            new Seat());
        var ent = t.In(t.Alice, ZoneType.Hand, "Generous Ent");
        int aliceLife = t.Alice.LifeTotal, bobLife = t.Bob.LifeTotal;

        await t.RunAsync(t.InMain(() => ent.Zone == ZoneType.Hand ? LiveTable.Cast(ent) : null), maxTurns: 1);

        ent.Zone.Should().Be(ZoneType.Battlefield);
        var food = t.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Food").Subject;
        food.HasSubtype(CardSubtype.Food).Should().BeTrue();
        food.HasType(CardType.Artifact).Should().BeTrue();
        ((Permanent)food).IsToken.Should().BeTrue();
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Food");
        t.Alice.LifeTotal.Should().Be(aliceLife);
        t.Bob.LifeTotal.Should().Be(bobLife);
        t.Problems.Should().BeEmpty();
    }
}
