using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4131 review (5) — "This land deals 1 damage to you" on a mana ability is
/// damage dealt by the land (CR 120.3, 605.3), not life paid: it goes through
/// the damage funnel with the land as its source, so a replacement (Worship,
/// CR 615) or prevention (Solitary Confinement) applies to it. Battlefield
/// Forge is named as the only source of Lightning Bolt's {R} in a real game.
/// <para>Worship and Solitary Confinement are the deck-built cards: their
/// effects are held on the game's bus while they are on the battlefield
/// (#4006, #4217), so no test adds them by hand.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaAbilityDamageInAGameTests
{
    private static async Task<LiveTable> BoltWithForge(string[] battlefield, int life, string[]? hand = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [.. hand ?? [], "Lightning Bolt"], Battlefield: ["Battlefield Forge", .. battlefield], Library: ["Memnite", "Memnite"]),
            new Seat());
        t.Alice.LifeTotal = life;
        // Auto-pay does not choose a source that costs her last life; she
        // names the Forge herself (CR 605.3a).
        t.Alice.AutoPayKeepsLastLife = false;
        var forge = t.In(t.Alice, ZoneType.Battlefield, "Battlefield Forge");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        t.PreferNames.Add("Memnite");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { forge.InstanceId });
        var sent = false;
        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == bolt.InstanceId) != true) return null;
            sent = true;
            return LiveTable.Cast(bolt);
        });
        sent.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(17, "Lightning Bolt was cast with the Forge's {R}");
        return t;
    }

    [Fact]
    public async Task WithoutAReplacement_ForgeDealsOneDamage()
    {
        var t = await BoltWithForge([], life: 20);
        t.Alice.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task Worship_KeepsAliceAtOne()
    {
        var t = await BoltWithForge(["Worship", "Memnite"], life: 1);
        t.Alice.HasLost.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(1, "Worship reduces the Forge's damage so her life total stays at 1 (CR 615)");
    }

    [Fact]
    public async Task SolitaryConfinement_PreventsTheDamage()
    {
        var t = await BoltWithForge(["Solitary Confinement"], life: 20, hand: ["Memnite", "Memnite"]);
        t.In(t.Alice, ZoneType.Battlefield, "Solitary Confinement").Should().NotBeNull();
        t.Alice.LifeTotal.Should().Be(20, "all damage that would be dealt to her is prevented");
    }

    [Fact]
    public async Task Worship_CastInTheGame_ThenTheForgesDamageAtOneLife_LeavesAliceAtOne()
    {
        // #4217: Worship cast from hand in the game (paid with Plains), then
        // Lightning Bolt paid with Battlefield Forge's {R} while Alice is at 1.
        var t = LiveTable.Create(
            new Seat(Hand: ["Worship", "Lightning Bolt"],
                Battlefield: ["Battlefield Forge", "Plains", "Plains", "Plains", "Plains", "Memnite"],
                Library: ["Memnite", "Memnite"]),
            new Seat());
        t.Alice.LifeTotal = 1;
        t.Alice.AutoPayKeepsLastLife = false;
        var forge = t.In(t.Alice, ZoneType.Battlefield, "Battlefield Forge");
        var plains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Plains").Select(c => c.InstanceId).ToArray();
        var worship = t.In(t.Alice, ZoneType.Hand, "Worship");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        t.PreferNames.Add("Memnite");
        t.ManaAnswer = _ => new ChooseManaCommand(worship.Zone == ZoneType.Battlefield ? new[] { forge.InstanceId } : plains);
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0 && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == worship.InstanceId) == true)
            { step = 1; return LiveTable.Cast(worship); }
            if (step == 1 && worship.Zone == ZoneType.Battlefield
                && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == bolt.InstanceId) == true)
            { step = 2; return LiveTable.Cast(bolt); }
            return null;
        });
        step.Should().Be(2, "Worship was cast, then Lightning Bolt");
        t.Problems.Should().BeEmpty();
        worship.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(17, "Lightning Bolt was cast with the Forge's {R}");
        t.Alice.HasLost.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(1, "Worship reduces the Forge's damage so her life total stays at 1 (CR 615)");
    }
}
