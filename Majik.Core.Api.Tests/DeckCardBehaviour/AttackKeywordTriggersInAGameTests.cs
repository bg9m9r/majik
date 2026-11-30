using FluentAssertions;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4218 — attack triggers that read the attacking creatures (exalted, CR
/// 702.83; battle cry, CR 702.91; mentor, CR 702.134) read the game's own
/// combat (CR 508.1), so their bonus lands in a real game.
/// </summary>
public sealed class AttackKeywordTriggersInAGameTests
{
    private static async Task<LiveTable> AttackWith(string[] battlefield, params string[] attackers)
    {
        var t = LiveTable.Create(new Seat(Battlefield: battlefield), new Seat());
        foreach (var name in attackers)
            t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, name).InstanceId);
        await t.RunAsync(_ => null, maxTurns: 1);
        t.Problems.Should().BeEmpty();
        return t;
    }

    // Burn (#3827) / Yawgmoth (#3825): Noble Hierarch's exalted. Goblin Guide
    // (2/2) attacks alone and gets +1/+1: Bob takes 3.
    [Fact]
    public async Task GoblinGuide_AttackingAlone_WithNobleHierarch_Deals3()
    {
        var t = await AttackWith(new[] { "Goblin Guide", "Noble Hierarch" }, "Goblin Guide");
        t.Bob.LifeTotal.Should().Be(17, "exalted gives the lone attacker +1/+1 (CR 702.83a)");
    }

    // Exalted does nothing when two creatures attack (CR 702.83a "alone").
    [Fact]
    public async Task TwoAttackers_WithNobleHierarch_GetNoExalted()
    {
        var t = await AttackWith(new[] { "Goblin Guide", "Memnite", "Noble Hierarch" }, "Goblin Guide", "Memnite");
        t.Bob.LifeTotal.Should().Be(17, "Goblin Guide 2 + Memnite 1, no exalted");
    }

    // Signal Pest (0/1) and Memnite (1/1) attack: battle cry gives Memnite
    // +1/+0, so Memnite deals 2 and Signal Pest none.
    [Fact]
    public async Task SignalPest_AndMemnite_Attacking_MemniteDeals2()
    {
        var t = await AttackWith(new[] { "Signal Pest", "Memnite" }, "Signal Pest", "Memnite");
        t.Bob.LifeTotal.Should().Be(18, "battle cry gives each other attacker +1/+0 (CR 702.91a)");
    }

    /// <summary>The inventory: each card's attack trigger, with Memnite (1/1)
    /// beside it, and Bob's life after the attack. Exalted cards stay home
    /// and Memnite attacks alone; battle cry cards attack with Memnite.</summary>
    [Theory]
    [InlineData("Cathedral of War", false, 18)]   // exalted on a land: Memnite 2
    [InlineData("Ignoble Hierarch", false, 18)]   // exalted: Memnite 2
    [InlineData("Noble Hierarch", false, 18)]     // exalted: Memnite 2
    [InlineData("Goblin Wardriver", true, 16)]    // battle cry: Wardriver 2 + Memnite 2
    [InlineData("Sanguine Evangelist", true, 16)] // battle cry: Evangelist 2 + Memnite 2
    public async Task AttackKeyword_GivesItsBonus(string card, bool attacks, int bobLife)
    {
        var t = attacks
            ? await AttackWith(new[] { card, "Memnite" }, card, "Memnite")
            : await AttackWith(new[] { card, "Memnite" }, "Memnite");
        t.Bob.LifeTotal.Should().Be(bobLife);
    }
}
