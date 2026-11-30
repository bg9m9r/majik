using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 — CR 615.12: where damage can't be prevented, prevention effects
/// (shields and protection, CR 702.16e) are skipped, through the one damage
/// funnel. Real games with deck-built cards. In Bob's turn he casts Endure
/// ("Prevent all damage that would be dealt to you and permanents you control
/// this turn"); Alice then deals damage to him at instant speed.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CantBePreventedInAGameTests
{
    /// <summary>Skullcrack: "Damage can't be prevented this turn. Skullcrack
    /// deals 3 damage to target player or planeswalker." Its 3 damage gets
    /// past Bob's Endure.</summary>
    [Fact]
    public async Task Skullcrack_ThroughAShield_DealsThreeDamage()
    {
        var t = await AfterBobsEndure(new[] { "Skullcrack" }, new[] { "Mountain", "Mountain" }, "Skullcrack");

        t.Bob.LifeTotal.Should().Be(17, "damage can't be prevented this turn, so Endure prevents none of it");
    }

    /// <summary>Control: Lightning Bolt into the same shield is prevented.</summary>
    [Fact]
    public async Task LightningBolt_IntoAShield_IsPrevented()
    {
        var t = await AfterBobsEndure(new[] { "Lightning Bolt" }, new[] { "Mountain" }, "Lightning Bolt");

        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>Wild Slash: "Ferocious — If you control a creature with power 4
    /// or greater, damage can't be prevented this turn. Wild Slash deals 2
    /// damage to any target." With Alice's Questing Beast (4/4) the 2 damage
    /// gets past Endure; without it, it is prevented.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WildSlash_WithFerocious_GetsPastAShield(bool ferocious)
    {
        var field = ferocious ? new[] { "Mountain", "Questing Beast" } : new[] { "Mountain" };
        var t = await AfterBobsEndure(new[] { "Wild Slash" }, field, "Wild Slash");

        t.Bob.LifeTotal.Should().Be(ferocious ? 18 : 20);
    }

    /// <summary>Bonecrusher Giant's Stomp: "Damage can't be prevented this
    /// turn. Stomp deals 2 damage to any target." Cast as an Adventure, its 2
    /// damage gets past Endure.</summary>
    [Fact]
    public async Task Stomp_ThroughAShield_DealsTwoDamage()
    {
        var t = await AfterBobsEndure(new[] { "Bonecrusher Giant" }, new[] { "Mountain", "Mountain" }, "Bonecrusher Giant", adventure: true);

        t.Bob.LifeTotal.Should().Be(18);
    }

    /// <summary>Sunspine Lynx: "Damage can't be prevented." While Alice's Lynx
    /// is on the battlefield, her Lightning Bolt gets past Bob's Endure.</summary>
    [Fact]
    public async Task SunspineLynx_OnTheBattlefield_LetsABoltPastAShield()
    {
        var t = await AfterBobsEndure(new[] { "Lightning Bolt" }, new[] { "Mountain", "Sunspine Lynx" }, "Lightning Bolt");

        t.Bob.LifeTotal.Should().Be(17);
    }

    /// <summary>Protection is a prevention too (CR 702.16e, 615.12): after
    /// Skullcrack, Pyroclasm's 2 damage to Alice's own Kor Firewalker
    /// (protection from red) is dealt, and it dies. Without Skullcrack it
    /// survives (<see cref="NoncombatProtectionInAGameTests"/>).</summary>
    [Fact]
    public async Task AfterSkullcrack_Pyroclasm_KillsAKorFirewalker()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Skullcrack", "Pyroclasm" },
                Battlefield: new[] { "Mountain", "Mountain", "Mountain", "Mountain", "Kor Firewalker" }),
            new Seat());
        var skullcrack = t.In(t.Alice, ZoneType.Hand, "Skullcrack");
        var pyroclasm = t.In(t.Alice, ZoneType.Hand, "Pyroclasm");
        var firewalker = t.In(t.Alice, ZoneType.Battlefield, "Kor Firewalker");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(
            () => skullcrack.Zone == ZoneType.Hand ? LiveTable.Cast(skullcrack) : null,
            () => pyroclasm.Zone == ZoneType.Hand ? LiveTable.Cast(pyroclasm) : null), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        skullcrack.Zone.Should().Be(ZoneType.Graveyard);
        pyroclasm.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(17);
        firewalker.Zone.Should().Be(ZoneType.Graveyard, "protection's prevention is skipped where damage can't be prevented");
    }

    /// <summary>In Bob's turn, Bob casts Endure, then Alice casts
    /// <paramref name="spell"/> at him.</summary>
    private static async Task<LiveTable> AfterBobsEndure(string[] aliceHand, string[] aliceField, string spell, bool adventure = false)
    {
        var t = LiveTable.Create(
            new Seat(Hand: aliceHand, Battlefield: aliceField),
            new Seat(Hand: new[] { "Endure" }, Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains" }));
        var endure = t.In(t.Bob, ZoneType.Hand, "Endure");
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        t.PreferTargets.Add(t.Bob.Id);

        GameCommand? Bob(PromptDto p) =>
            endure.Zone == ZoneType.Hand && !t.AliceTurn && t.IsMain && t.StackCount == 0 ? LiveTable.Cast(endure) : null;

        GameCommand? Alice(PromptDto p)
        {
            if (card.Zone != ZoneType.Hand || t.AliceTurn || t.StackCount > 0 || endure.Zone != ZoneType.Graveyard) return null;
            if (!adventure) return LiveTable.Cast(card);
            var option = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == "Adventure");
            return option is null ? null : new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        endure.Zone.Should().Be(ZoneType.Graveyard, "Bob cast Endure");
        card.Zone.Should().Be(adventure ? ZoneType.Exile : ZoneType.Graveyard, $"Alice cast {spell} after it");
        return t;
    }
}
