using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Services;

/// <summary>
/// CR 701.6 / 608.2b — a SpellCounteredEvent says what countered the spell:
/// the resolving spell or ability whose effect countered it (with that
/// object's stack entry id), or nothing when the rules countered it because
/// every target had become illegal.
/// </summary>
public class SpellCounteredAttributionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void ACounterspell_IsTheCounteringSource()
    {
        var stack = _game.Services.Stack;
        var events = _game.Record<SpellCounteredEvent>();

        var bolt = _game.PushSpell(_bob, new Instant("Lightning Bolt", "R"));
        var counterspell = _game.PushSpell(_alice, new Instant("Counterspell", "UU"),
            new Effect("Counter target spell.", () => Majik.Core.CardData.OracleSpellBinder.RemoveFromStack(stack, bolt)));
        var counterEntry = stack.TopEntryId;

        _game.Services.Resolver.ResolveTop(stack);

        var e = events.Should().ContainSingle().Subject;
        e.CounteredSpell.Should().BeSameAs(bolt);
        e.CounteringController.Should().BeSameAs(_alice);
        e.CounteringObject.Should().BeSameAs(counterspell);
        e.CounteringEntryId.Should().Be(counterEntry);
        e.Reason.Should().Be(SpellCounterReason.CounteredByEffect);
    }

    [Fact]
    public void ASpellWhoseTargetsAreAllIllegal_IsCounteredByTheRules_WithNoSource()
    {
        var stack = _game.Services.Stack;
        var events = _game.Record<SpellCounteredEvent>();

        var bear = _game.Place(_bob, new Creature("Bear", "1G", 2, 2));
        var bolt = _game.PushSpell(_alice, new Instant("Lightning Bolt", "R"),
            new Effect("dmg", () => bear.TakeDamage(3)));
        bolt.AnnouncedTargets = [[bear]];
        bolt.RetargetRequests = [Majik.Core.Players.Agents.TargetRequest.For(Majik.Core.Targeting.TargetSpec.Creature())];
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        _game.Services.Resolver.ResolveTop(stack);

        var e = events.Should().ContainSingle().Subject;
        e.CounteredSpell.Should().BeSameAs(bolt);
        e.CounteringController.Should().BeNull("no spell or ability countered it (CR 608.2b)");
        e.CounteringObject.Should().BeNull();
        e.CounteringEntryId.Should().BeNull();
        e.Reason.Should().Be(SpellCounterReason.AllTargetsIllegal);
    }

    [Fact]
    public void ARepeatedTriggerRemovedByItsInterveningIf_NamesItsOwnStackEntry()
    {
        var stack = _game.Services.Stack;
        var events = _game.Record<TriggeredAbilityCounteredEvent>();

        var source = _game.Place(_bob, new Creature("Pinger", "R", 1, 1));
        var trigger = new TriggeredAbility(source, _bob, Triggers.OnEnterBattlefieldSelf(source),
            interveningIf: () => false);
        stack.Push(trigger);
        stack.Push(trigger);
        var top = stack.TopEntryId;
        top.Should().NotBe(trigger.Id, "a repeat push has its own entry id");

        _game.Services.Resolver.ResolveTop(stack);

        events.Should().ContainSingle().Which.EntryId.Should().Be(top);
    }
}
