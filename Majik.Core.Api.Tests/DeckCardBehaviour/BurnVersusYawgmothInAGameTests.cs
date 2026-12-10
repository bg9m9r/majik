using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3827 / #3825 — the Burn deck's spells against the Yawgmoth deck's creature
/// lands (an earthbent land and Dryad Arbor), and its Humans against
/// Yawgmoth's protection from Humans. Real games: Alice plays the Yawgmoth
/// deck's cards on her turn, Bob plays Burn on his.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BurnVersusYawgmothInAGameTests
{
    public static TheoryData<string, string> Cases => new()
    {
        { "Lightning Bolt", "earthbend" }, { "Lightning Bolt", "arbor" },
        { "Skewer the Critics", "earthbend" }, { "Skewer the Critics", "arbor" },
        { "Searing Blaze", "earthbend" }, { "Searing Blaze", "arbor" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task BurnSpell_AtAnAnimatedLandOrDryadArbor_KillsItLikeAnyCreature(string spell, string landKind)
    {
        var aliceBf = landKind == "earthbend"
            ? new[] { "Underground Mortuary", "Forest", "Forest", "Wastes" }
            : new[] { "Dryad Arbor" };
        var t = LiveTable.Create(
            new Seat(Hand: landKind == "earthbend" ? ["Badgermole Cub"] : [], Battlefield: aliceBf),
            new Seat(Hand: [spell], Battlefield: ["Mountain", "Mountain", "Mountain"]));
        var target = (Permanent)t.In(t.Alice, ZoneType.Battlefield, landKind == "earthbend" ? "Underground Mortuary" : "Dryad Arbor");
        var burn = t.In(t.Bob, ZoneType.Hand, spell);
        t.PreferTargets.Add(target.InstanceId);
        if (spell == "Searing Blaze") { t.TargetOrder.Enqueue(t.Alice.Id); t.TargetOrder.Enqueue(target.InstanceId); }
        var cub = landKind == "earthbend" ? t.In(t.Alice, ZoneType.Hand, "Badgermole Cub") : null;
        var castCub = false; var cast = false;
        var aliceStart = t.Alice.LifeTotal;

        await t.RunAsync(maxTurns: 2,
            alice: p =>
            {
                if (cub is not null && t.AliceTurn && t.IsMain && t.StackCount == 0 && !castCub) { castCub = true; return LiveTable.Cast(cub); }
                return null;
            },
            bob: p =>
            {
                if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || cast) return null;
                cast = true;
                return LiveTable.Cast(burn);
            });

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        if (cub is not null)
        {
            // Earthbend: "When this land dies or is exiled, return it to the battlefield tapped."
            target.Zone.Should().Be(ZoneType.Battlefield, "the earthbent land died and returned (CR 701.59a)");
            target.IsTapped.Should().BeTrue("it returned tapped");
            target.IsEffectivelyCreature().Should().BeFalse($"it is a new object, no longer a creature: {spell} killed it");
        }
        else target.Zone.Should().Be(ZoneType.Graveyard, $"{spell} killed the 1/1 Dryad Arbor");
        t.Alice.LifeTotal.Should().Be(spell == "Searing Blaze" ? aliceStart - 1 : aliceStart);
    }

    [Theory]
    [InlineData("Monastery Swiftspear", 0)]
    [InlineData("Goblin Guide", 2)]
    public async Task Yawgmoth_BlocksAttacker_ProtectionFromHumansPreventsOnlyAHumansDamage(string attacker, int expectedDamage)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Yawgmoth, Thran Physician"]),
            new Seat(Battlefield: [attacker]));
        var yawg = t.In(t.Alice, ZoneType.Battlefield, "Yawgmoth, Thran Physician");
        var atk = t.In(t.Bob, ZoneType.Battlefield, attacker);
        t.Blocks.Add((yawg.InstanceId, atk.InstanceId));
        t.BobAttacks.Add((atk.InstanceId, () => t.Alice.Id));
        var toYawg = 0;
        t.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e => { if (e.TargetCard?.InstanceId == yawg.InstanceId) lock (t.Problems) toYawg += e.Amount; });

        await t.RunAsync(maxTurns: 2, alice: _ => null);

        t.Problems.Should().BeEmpty();
        toYawg.Should().Be(expectedDamage);
        t.Alice.LifeTotal.Should().Be(20, "Yawgmoth blocked");
        atk.Zone.Should().Be(ZoneType.Graveyard, "Yawgmoth deals 2: it kills the 1/2 Swiftspear and the 2/2 Guide");
    }
}
