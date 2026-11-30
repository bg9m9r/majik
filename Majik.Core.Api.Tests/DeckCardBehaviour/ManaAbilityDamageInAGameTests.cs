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
/// <para>Worship and Solitary Confinement register their effects only when
/// built with the game's replacement bus, which the deck build does not do
/// yet (#4006, the class of permanents whose replacements are registered
/// only in unit tests), so each test registers the card's own effect on the
/// game's bus for the deck-built card on the battlefield.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaAbilityDamageInAGameTests
{
    private static async Task<LiveTable> BoltWithForge(string[] battlefield, int life, string[]? hand = null,
        Func<LiveTable, object>? replacement = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [.. hand ?? [], "Lightning Bolt"], Battlefield: ["Battlefield Forge", .. battlefield], Library: ["Memnite", "Memnite"]),
            new Seat());
        t.Alice.LifeTotal = life;
        // Auto-pay does not choose a source that costs her last life; she
        // names the Forge herself (CR 605.3a).
        t.Alice.AutoPayKeepsLastLife = false;
        var registered = false;
        var forge = t.In(t.Alice, ZoneType.Battlefield, "Battlefield Forge");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        t.PreferNames.Add("Memnite");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { forge.InstanceId });
        var sent = false;
        await t.RunAsync(p =>
        {
            if (!registered)
            {
                // The game's services exist once it has started.
                registered = true;
                if (replacement?.Invoke(t) is { } effect)
                    Majik.Core.Services.ZoneServiceRegistry.Get(t.Alice)!.Replacements!
                        .Register((Majik.Core.Effects.IReplacementEffect<Majik.Core.Effects.DamageIntent>)effect);
            }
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
        var t = await BoltWithForge(["Worship", "Memnite"], life: 1, replacement: table =>
            new Majik.Core.CardData.Factories.WorshipDamageReplacement((Enchantment)table.In(table.Alice, ZoneType.Battlefield, "Worship")));
        t.Alice.HasLost.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(1, "Worship reduces the Forge's damage so her life total stays at 1 (CR 615)");
    }

    [Fact]
    public async Task SolitaryConfinement_PreventsTheDamage()
    {
        var t = await BoltWithForge(["Solitary Confinement"], life: 20, hand: ["Memnite", "Memnite"], replacement: table =>
            new Majik.Core.Effects.PreventAllDamageToPlayerShield((Permanent)table.In(table.Alice, ZoneType.Battlefield, "Solitary Confinement")));
        t.In(t.Alice, ZoneType.Battlefield, "Solitary Confinement").Should().NotBeNull();
        t.Alice.LifeTotal.Should().Be(20, "all damage that would be dealt to her is prevented");
    }
}
