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

    [Fact]
    public async Task TribalFlames_DamagesAPlaneswalker_AsItsSource()
    {
        // Sacred Foundry (Mountain Plains) + Mountain: two basic land types. Liliana of
        // the Veil enters with loyalty 3 (CR 306.5b).
        var alice = new Seat { Hand = ["Tribal Flames"], Battlefield = ["Sacred Foundry", "Mountain"] };
        var bob = new Seat { Battlefield = ["Liliana of the Veil"] };
        var t = Build(alice, bob);
        var liliana = (Majik.Core.Cards.Planeswalker)t.Find(t.Bob, "Liliana of the Veil", ZoneType.Battlefield)!;
        var dealt = new List<Majik.Core.Domain.DomainEvents.DamageDealtEvent>();
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.DamageDealtEvent>(dealt.Add);
        var before = liliana.Loyalty;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Tribal Flames", () => true) { Targets = ["Liliana of the Veil"] });

        liliana.Loyalty.Should().Be(before - 2, "damage dealt to a planeswalker removes that much loyalty (CR 120.3c, 306.7)");
        t.Bob.LifeTotal.Should().Be(20);
        dealt.Should().ContainSingle(e => ReferenceEquals(e.TargetCard, liliana))
            .Which.SourceCard!.Name.Should().Be("Tribal Flames", "the spell is the damage's source (CR 120.3)");
    }
}
