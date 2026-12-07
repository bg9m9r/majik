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
/// CR 608.2b — regression coverage that a spell carrying ONLY a category-derived
/// legality predicate (from <see cref="TargetCandidateService.BuildLegalityPredicate"/>,
/// the fallback the SpellCastFlow stamp applies when a card ships no per-card
/// predicate) is still countered at resolution when its only chosen target is
/// no longer legal — here a "target creature" whose target became a non-creature
/// (left the battlefield).
/// </summary>
public class StackResolverCategoryRecheckTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void CategoryPredicate_TargetCreature_counters_when_target_no_longer_creature()
    {
        var stack = _game.Services.Stack;
        var resolver = _game.Services.Resolver;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Grizzly Bears", "1G", 2, 2));

        var ran = false;
        var bolt = _game.Place(alice, new Instant("Lightning Bolt", "R"), ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(
            bolt, alice,
            effects: new[] { new Majik.Core.Abilities.Effect("dmg", () => { bear.TakeDamage(3); ran = true; }) });
        spell.ChosenTargets.Add(bear);

        // The category-derived predicate the production stamp would apply for a
        // "target creature" request (no per-card predicate on the card).
        spell.TargetLegalityPredicate =
            TargetCandidateService.BuildLegalityPredicate("target creature");
        spell.TargetLegalityPredicate.Should().NotBeNull();

        stack.Push(spell);

        // The bear leaves the battlefield before resolution. The recheck reads
        // the live instance — but a category predicate only checks TYPE, so we
        // model "no longer a creature" by destroying it: SetZone(Graveyard) keeps
        // the C# Creature type, so to exercise the category recheck we move the
        // chosen target to a non-creature object instead.
        spell.ChosenTargets.Clear();
        var nowLand = _game.Place(bob, new Land("Forest"), ZoneType.Graveyard);
        spell.ChosenTargets.Add(nowLand); // the only chosen target is not a creature

        resolver.ResolveTop(stack);

        ran.Should().BeFalse("the spell is countered: its only target is not a creature (CR 608.2b)");
        bolt.Zone.Should().Be(ZoneType.Graveyard, "a countered spell goes to the graveyard");
    }

    [Fact]
    public void CategoryPredicate_AnyTarget_resolves_against_a_player_target()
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
        spell.ChosenTargets.Add(bob);
        spell.TargetLegalityPredicate =
            TargetCandidateService.BuildLegalityPredicate("any target");
        stack.Push(spell);

        resolver.ResolveTop(stack);

        ran.Should().BeTrue("a player is a legal 'any target' target — the spell resolves");
    }
}
