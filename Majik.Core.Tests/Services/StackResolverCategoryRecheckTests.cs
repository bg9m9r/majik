using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Services;

/// <summary>
/// CR 608.2b — a spell whose only chosen target no longer meets its
/// requirement is countered at resolution: here a "target creature" whose
/// target is a non-creature card.
/// </summary>
public class StackResolverCategoryRecheckTests
{
    private readonly TestGame _game = new();

    [Fact]
    public async Task CategoryRecheck_TargetCreature_counters_when_target_no_longer_creature()
    {
        var stack = _game.Services.Stack;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Grizzly Bears", "1G", 2, 2));

        var ran = false;
        var bolt = _game.Place(alice, new Instant("Lightning Bolt", "R"), ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(
            bolt, alice,
            effects: new[] { new Majik.Core.Abilities.Effect("dmg", () => { bear.TakeDamage(3); ran = true; }) });
        spell.AnnouncedTargets = [[bear]];
        spell.RetargetRequests = [Majik.Core.Players.Agents.TargetRequest.For(Majik.Core.Targeting.TargetSpec.Creature())];

        stack.Push(spell);

        // The only chosen target at resolution is not a creature.
        var nowLand = _game.Place(bob, new Land("Forest"), ZoneType.Graveyard);
        spell.AnnouncedTargets = [[nowLand]];

        // Resolved in the game, which is what the requirement is judged in.
        await _game.ResolveAsync();

        ran.Should().BeFalse("the spell is countered: its only target is not a creature (CR 608.2b)");
        bolt.Zone.Should().Be(ZoneType.Graveyard, "a countered spell goes to the graveyard");
    }

    [Fact]
    public void CategoryRecheck_AnyTarget_resolves_against_a_player_target()
    {
        var stack = _game.Services.Stack;
        var resolver = _game.Services.Resolver;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var ran = false;
        var bolt = _game.Place(alice, new Instant("Lightning Bolt", "R"), ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(
            bolt, alice,
            effects: new[] { new Majik.Core.Abilities.Effect("dmg", () => { bob.LoseLife(3); ran = true; }) });
        spell.AnnouncedTargets = [[bob]];
        spell.RetargetRequests =
            [Majik.Core.Players.Agents.TargetRequest.For(Majik.Core.Targeting.TargetSpec.Target("any target"))];
        stack.Push(spell);

        resolver.ResolveTop(stack);

        ran.Should().BeTrue("a player is a legal 'any target' target — the spell resolves");
    }
}
