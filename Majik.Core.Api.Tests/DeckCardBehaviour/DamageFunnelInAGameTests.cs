using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 — noncombat damage goes through the one damage funnel in a real game
/// with deck-built cards: it has its source (the resolving spell or ability,
/// CR 609.7) and the game's replacement bus applies to it (CR 615). Each test
/// has a control the prevention does not cover. Every LiveTable game also
/// fails on damage with no source or damage marked outside the funnel.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DamageFunnelInAGameTests
{
    /// <summary>In Bob's main phase Alice casts Endure ("Prevent all damage
    /// that would be dealt to you and permanents you control this turn"), an
    /// instant. Bob then casts Prey Upon:
    /// his Grizzly Bears fights Alice's Savannah Lions. The Bears' 2 damage to
    /// the Lions is prevented; the Lions' 2 damage to the Bears is dealt (the
    /// control). Fight damage's source is the fighting creature (CR 701.12a).</summary>
    [Fact]
    public async Task AFightsDamage_ToACreature_IsPreventedByAShield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Endure" }, Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains", "Savannah Lions" }),
            new Seat(Hand: new[] { "Prey Upon" }, Battlefield: new[] { "Forest", "Grizzly Bears" }));
        var endure = t.In(t.Alice, ZoneType.Hand, "Endure");
        var prey = t.In(t.Bob, ZoneType.Hand, "Prey Upon");
        var lions = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Savannah Lions");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.TargetOrder.Enqueue(bears.InstanceId);
        t.TargetOrder.Enqueue(lions.InstanceId);
        var endureCast = false;
        var preyCast = false;

        GameCommand? Alice(PromptDto p)
        {
            if (endureCast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            endureCast = true;
            return LiveTable.Cast(endure);
        }

        GameCommand? Bob(PromptDto p)
        {
            if (preyCast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || endure.Zone != ZoneType.Graveyard) return null;
            preyCast = true;
            return LiveTable.Cast(prey);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        preyCast.Should().BeTrue();
        t.TargetOrder.Should().BeEmpty("Prey Upon's two targets were Bob's Bears and Alice's Lions");
        prey.Zone.Should().Be(ZoneType.Graveyard, "Prey Upon resolved");
        bears.Zone.Should().Be(ZoneType.Graveyard, "the Lions' fight damage to Bob's Bears is dealt");
        lions.Zone.Should().Be(ZoneType.Battlefield, "the Bears' fight damage to Alice's Lions is prevented (CR 615)");
        lions.Damage.Should().Be(0);
    }

    /// <summary>Alice casts Endure, then Lightning Bolt at Bob's Bonecrusher
    /// Giant. Bonecrusher's "becomes the target of a spell" trigger deals 2
    /// damage to Alice, which is prevented. Bolt's 3 damage kills Bonecrusher
    /// (the control).</summary>
    [Fact]
    public async Task ABecomesTargetTriggersDamage_ToAPlayer_IsPreventedByAShield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Endure", "Lightning Bolt" }, Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains", "Mountain" }),
            new Seat(Battlefield: new[] { "Bonecrusher Giant" }));
        var endure = t.In(t.Alice, ZoneType.Hand, "Endure");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Bonecrusher Giant");
        t.PreferTargets.Add(giant.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(endure), () => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard, "Lightning Bolt resolved");
        giant.Zone.Should().Be(ZoneType.Graveyard, "Bolt's 3 damage to the Giant is dealt");
        t.Alice.LifeTotal.Should().Be(20, "the Giant's 2 damage to Alice is prevented (CR 615)");
    }

    /// <summary>Alice casts Endure ("Prevent all damage that would be dealt
    /// to you and permanents you control this turn"), then Lightning Bolt at
    /// Bob. Bob's Eidolon of the Great Revel triggers on Bolt (Endure's mana
    /// value is 5, so it doesn't trigger on Endure) and its 2 damage to Alice
    /// is prevented. Bolt's damage to Bob is dealt (the control).</summary>
    [Fact]
    public async Task ATriggersDamage_ToAPlayer_IsPreventedByAShield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Endure", "Lightning Bolt" }, Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains", "Mountain" }),
            new Seat(Battlefield: new[] { "Eidolon of the Great Revel" }));
        var endure = t.In(t.Alice, ZoneType.Hand, "Endure");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(endure), () => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        endure.Zone.Should().Be(ZoneType.Graveyard, "Endure resolved");
        bolt.Zone.Should().Be(ZoneType.Graveyard, "Lightning Bolt resolved");
        t.Bob.LifeTotal.Should().Be(17, "Bolt's 3 damage to Bob is dealt");
        t.Alice.LifeTotal.Should().Be(20, "the Eidolon trigger's 2 damage to Alice is prevented (CR 615)");
    }

    /// <summary>Bob casts Endure in Alice's main phase. Alice then activates
    /// Grim Lavamancer ("{R}, {T}, Exile two cards from your graveyard: This
    /// creature deals 2 damage to any target") at Bob: the ability's damage is
    /// prevented. The two cards exiled as its cost show it resolved.</summary>
    [Fact]
    public async Task AnActivatedAbilitysDamage_ToAPlayer_IsPreventedByAShield()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Grim Lavamancer", "Mountain" }, Graveyard: new[] { "Opt", "Opt", "Opt", "Opt" }),
            new Seat(Hand: new[] { "Endure" }, Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains" }));
        var lavamancer = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grim Lavamancer");
        var endure = t.In(t.Bob, ZoneType.Hand, "Endure");
        t.PreferTargets.Add(t.Bob.Id);
        var endureCast = false;
        var activated = false;

        GameCommand? Alice(PromptDto p)
        {
            if (activated || !t.AliceTurn || !t.IsMain || t.StackCount > 0 || endure.Zone != ZoneType.Graveyard) return null;
            activated = true;
            var ability = lavamancer.EffectiveAbilities.OfType<Majik.Core.Abilities.IActivatedAbility>()
                .First(a => a is not Majik.Core.Abilities.IManaAbility);
            return new ActivateAbilityCommand(lavamancer.InstanceId, ability.Id);
        }

        GameCommand? Bob(PromptDto p)
        {
            if (endureCast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            endureCast = true;
            return LiveTable.Cast(endure);
        }

        await t.RunAsync(Alice, Bob);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        lavamancer.IsTapped.Should().BeTrue("Grim Lavamancer's ability was activated");
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Opt").Should().Be(2, "two cards were exiled as its cost");
        t.Bob.LifeTotal.Should().Be(20, "Grim Lavamancer's 2 damage to Bob is prevented (CR 615)");
    }
}
