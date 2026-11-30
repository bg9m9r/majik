using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 with #3892 — protection's damage prevention (CR 702.16e) reaches
/// noncombat damage, because a sweeper's damage now goes through the one
/// funnel and so through the replacement bus that carries
/// <c>ProtectionDamagePrevention</c>. Real games with deck-built cards, each
/// with a control creature the protection does not cover.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class NoncombatProtectionInAGameTests
{
    /// <summary>Alice casts a red sweeper with her own Kor Firewalker
    /// (protection from red) and Savannah Lions on the battlefield. The
    /// sweeper's damage to the Firewalker is prevented; the Lions die.</summary>
    [Theory]
    [InlineData("Brotherhood's End", "Mountain", "Mountain", "Mountain")]
    [InlineData("Pyroclasm", "Mountain", "Mountain")]
    public async Task ARedSweeper_DealsNoDamage_ToACreatureWithProtectionFromRed(string sweeper, params string[] lands)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { sweeper }, Battlefield: lands.Concat(new[] { "Kor Firewalker", "Savannah Lions" }).ToArray()),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, sweeper);
        var firewalker = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Kor Firewalker");
        var lions = t.In(t.Alice, ZoneType.Battlefield, "Savannah Lions");

        await t.RunAsync(t.InMain(() => spell.Zone == ZoneType.Hand ? LiveTable.Cast(spell) : null), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        spell.Zone.Should().Be(ZoneType.Graveyard, $"{sweeper} was cast and resolved");
        lions.Zone.Should().Be(ZoneType.Graveyard, $"{sweeper}'s damage is dealt to a creature without protection (the control)");
        firewalker.Zone.Should().Be(ZoneType.Battlefield, "damage from a red source to a creature with protection from red is prevented (CR 702.16e)");
        firewalker.Damage.Should().Be(0);
    }

    /// <summary>In Bob's turn he removes a +1/+1 counter from Walking Ballista
    /// to deal 1 damage to Alice's Savannah Lions. In response Alice casts
    /// Apostle's Blessing on the Lions (protection from artifacts). The
    /// ping does nothing: its target now has protection from its source
    /// (CR 702.16b, 608.2b), so no damage is dealt.</summary>
    [Fact]
    public async Task ABallistaPing_AfterProtectionIsGrantedInResponse_DealsNoDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Apostle's Blessing" }, Battlefield: new[] { "Plains", "Plains", "Savannah Lions" }),
            new Seat(Battlefield: new[] { "Walking Ballista" }));
        var blessing = t.In(t.Alice, ZoneType.Hand, "Apostle's Blessing");
        var lions = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Savannah Lions");
        var ballista = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Walking Ballista");
        ballista.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 2);
        t.PreferTargets.Add(lions.InstanceId);
        var pinged = false;
        var blessed = false;

        GameCommand? Alice(PromptDto p)
        {
            if (blessed || !pinged || t.AliceTurn || t.StackCount != 1) return null;
            blessed = true;
            return LiveTable.Cast(blessing);
        }

        GameCommand? Bob(PromptDto p)
        {
            if (pinged || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var ping = ballista.EffectiveAbilities.OfType<IActivatedAbility>()
                .Single(a => a is not IManaAbility && !a.Costs.OfType<ManaCostCost>().Any());
            pinged = true;
            return new ActivateAbilityCommand(ballista.InstanceId, ping.Id);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        pinged.Should().BeTrue();
        blessed.Should().BeTrue("Alice answered the ping with Apostle's Blessing");
        blessing.Zone.Should().Be(ZoneType.Graveyard, "Apostle's Blessing resolved first");
        ballista.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1, "the ping's cost was paid");
        lions.Zone.Should().Be(ZoneType.Battlefield);
        lions.Damage.Should().Be(0, "the Lions have protection from artifacts when the ping resolves");
    }
}
