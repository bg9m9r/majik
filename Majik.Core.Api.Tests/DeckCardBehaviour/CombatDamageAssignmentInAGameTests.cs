using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4125 — combat damage in real games (CR 510.1, 510.2). A blocked creature
/// assigns all its combat damage among the creatures blocking it: a lone
/// blocker gets all of it, not just lethal damage. All combat damage in a
/// step is assigned first and dealt at once, so a blocker's damage is its
/// power before any combat damage of the step (wither counters it is dealt do
/// not lower it). Alice attacks in her turn; Bob blocks.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CombatDamageAssignmentInAGameTests
{
    private sealed record Seen(string Source, string Target, int Amount);

    private static async Task<(LiveTable T, List<Seen> Damage)> Fight(string[] attackers, string[] blockers, Func<LiveTable, IEnumerable<(Guid Blocker, Guid Attacker)>> blocks)
    {
        var t = LiveTable.Create(new Seat(Battlefield: attackers), new Seat(Battlefield: blockers));
        foreach (var name in attackers.Distinct())
            foreach (var c in t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == name))
                t.Attack.Add(c.InstanceId);
        t.Blocks.AddRange(blocks(t));
        var seen = new List<Seen>();
        t.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
        {
            lock (seen) seen.Add(new Seen(e.SourceCard?.Name ?? "?", e.TargetCard?.Name ?? e.TargetPlayer?.Name ?? "?", e.Amount));
        });

        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        lock (seen) return (t, seen.ToList());
    }

    private static Func<LiveTable, IEnumerable<(Guid, Guid)>> OneBlock(string blocker, string attacker) =>
        t => new[] { (t.In(t.Bob, ZoneType.Battlefield, blocker).InstanceId, t.In(t.Alice, ZoneType.Battlefield, attacker).InstanceId) };

    /// <summary>A lone blocker is assigned all the attacker's damage (CR
    /// 510.1c): Goblin Guide and Kor Firewalker (Burn) deal 2 to a Memnite,
    /// Plague Engineer (Yawgmoth; deathtouch, for which 1 is lethal) deals 2
    /// to Grizzly Bears.</summary>
    [Theory]
    [InlineData("Goblin Guide", "Memnite", 2)]
    [InlineData("Kor Firewalker", "Memnite", 2)]
    [InlineData("Plague Engineer", "Grizzly Bears", 2)]
    [InlineData("Orcish Bowmasters", "Memnite", 1)]
    public async Task ALoneBlocker_IsAssignedAllTheAttackersDamage(string attacker, string blocker, int damage)
    {
        var (t, seen) = await Fight(new[] { attacker }, new[] { blocker }, OneBlock(blocker, attacker));

        seen.Where(s => s.Source == attacker).Should().ContainSingle()
            .Which.Should().Be(new Seen(attacker, blocker, damage), $"{attacker} assigns all its damage to its lone blocker (CR 510.1c)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>A lifelinker blocked by a smaller creature gains its full
    /// power: Vampire Nighthawk (2/3, deathtouch, lifelink) blocked by a
    /// Ornithopter (0/2, flying) deals 2 and Alice gains 2 (CR 702.15b).</summary>
    [Fact]
    public async Task ALifelinker_GainsAllItsDamage_OnALoneBlocker()
    {
        var (t, seen) = await Fight(new[] { "Vampire Nighthawk" }, new[] { "Ornithopter" }, OneBlock("Ornithopter", "Vampire Nighthawk"));

        seen.Should().Contain(new Seen("Vampire Nighthawk", "Ornithopter", 2));
        t.Alice.LifeTotal.Should().Be(22, "lifelink gains the 2 damage Vampire Nighthawk dealt");
    }

    /// <summary>All combat damage in a step is dealt at once (CR 510.2).
    /// Boggart Ram-Gang (3/3, wither) blocked by Kitchen Finks (3/2): Finks
    /// gets three -1/-1 counters and deals 3, its power before the damage;
    /// Ram-Gang dies. Finks had -1/-1 counters, so persist does not return it.</summary>
    [Fact]
    public async Task CombatDamage_IsDealtSimultaneously_WitherDoesNotShrinkTheBlockersDamage()
    {
        var (t, seen) = await Fight(new[] { "Boggart Ram-Gang" }, new[] { "Kitchen Finks" }, OneBlock("Kitchen Finks", "Boggart Ram-Gang"));
        var ramGang = t.Alice.Zones.Graveyard.GetCards().Concat(t.Alice.Zones.Battlefield.GetCards()).Single(c => c.Name == "Boggart Ram-Gang");

        seen.Should().BeEquivalentTo(new[]
        {
            new Seen("Boggart Ram-Gang", "Kitchen Finks", 3),
            new Seen("Kitchen Finks", "Boggart Ram-Gang", 3),
        }, "each deals all its damage, its power as the step began");
        ramGang.Zone.Should().Be(ZoneType.Graveyard, "Kitchen Finks dealt it 3");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Kitchen Finks", "three -1/-1 counters on a 3/2");
    }

    /// <summary>Two blockers, no trample: lethal damage to the first, the rest
    /// to the second (CR 510.1c). Craw Wurm (6/4) blocked by Memnite then
    /// Grizzly Bears deals 1 and 5.</summary>
    [Fact]
    public async Task TwoBlockers_LethalToTheFirst_TheRestToTheLast()
    {
        var (t, seen) = await Fight(new[] { "Craw Wurm" }, new[] { "Memnite", "Grizzly Bears" }, t =>
        {
            var wurm = t.In(t.Alice, ZoneType.Battlefield, "Craw Wurm").InstanceId;
            return new[]
            {
                (t.In(t.Bob, ZoneType.Battlefield, "Memnite").InstanceId, wurm),
                (t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId, wurm),
            };
        });

        seen.Where(s => s.Source == "Craw Wurm").Sum(s => s.Amount).Should().Be(6, "a blocked creature assigns all its damage");
        seen.Should().Contain(new Seen("Craw Wurm", "Memnite", 1)).And.Contain(new Seen("Craw Wurm", "Grizzly Bears", 5));
        t.Bob.LifeTotal.Should().Be(20, "no trample");
    }

    /// <summary>Control: with trample, lethal to the blocker and the rest to
    /// the player (CR 702.19b). Ghor-Clan Rampager (4/4) blocked by Memnite.</summary>
    [Fact]
    public async Task Trample_LethalToTheBlocker_TheRestToThePlayer()
    {
        var (t, seen) = await Fight(new[] { "Ghor-Clan Rampager" }, new[] { "Memnite" }, OneBlock("Memnite", "Ghor-Clan Rampager"));

        seen.Should().Contain(new Seen("Ghor-Clan Rampager", "Memnite", 1));
        t.Bob.LifeTotal.Should().Be(17);
    }
}
