using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

public class StackResolverTargetRecheckTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void TargetStillLegal_SpellResolvesNormally()
    {
        var stack = _game.Services.Stack;
        var resolver = _game.Services.Resolver;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));

        var ran = false;
        var bolt = _game.Place(alice, new Instant("Bolt", "R"), ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(
            bolt, alice,
            effects: new[] { new Majik.Core.Abilities.Effect("dmg", () => { bear.TakeDamage(3); ran = true; }) });
        spell.AnnouncedTargets = [[bear]];
        spell.RetargetRequests = [Majik.Core.Players.Agents.TargetRequest.For(Majik.Core.Targeting.TargetSpec.Creature())];
        stack.Push(spell);

        resolver.ResolveTop(stack);

        ran.Should().BeTrue();
        bear.Damage.Should().Be(3);
    }

    [Fact]
    public void AllTargetsIllegal_AtResolution_SpellIsCountered()
    {
        var stack = _game.Services.Stack;
        var resolver = _game.Services.Resolver;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));

        var ran = false;
        var bolt = _game.Place(alice, new Instant("Bolt", "R"), ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(
            bolt, alice,
            effects: new[] { new Majik.Core.Abilities.Effect("dmg", () => { bear.TakeDamage(3); ran = true; }) });
        spell.AnnouncedTargets = [[bear]];
        spell.RetargetRequests = [Majik.Core.Players.Agents.TargetRequest.For(Majik.Core.Targeting.TargetSpec.Creature())];
        stack.Push(spell);

        // Bear leaves before resolution.
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        resolver.ResolveTop(stack);

        ran.Should().BeFalse();
        bear.Damage.Should().Be(0);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }
}
