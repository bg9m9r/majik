using FluentAssertions;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3698 — Tribal Flames in a real game through <see cref="GameFacade"/> with
/// deck-built cards and two remote seats: it deals damage equal to the number
/// of basic land types among lands its controller controls (domain), not a
/// cast-time X of 0.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task TribalFlames_DealsDamageEqualToDomain()
    {
        // Sacred Foundry (Mountain Plains) + Indatha Triome (Plains Swamp
        // Forest): four basic land types.
        var alice = new Seat { Hand = ["Tribal Flames"], Battlefield = ["Sacred Foundry", "Indatha Triome"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Tribal Flames", () => true) { Targets = ["Bob"] });

        t.Find(t.Alice, "Tribal Flames", ZoneType.Graveyard).Should().NotBeNull("Tribal Flames was cast and resolved");
        t.Bob.LifeTotal.Should().Be(16, "four basic land types among Alice's lands: Tribal Flames deals 4 (CR 702.16 domain)");
    }
}
