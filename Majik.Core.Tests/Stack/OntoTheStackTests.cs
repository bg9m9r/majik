using FluentAssertions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.StackObjects;

/// <summary>
/// #5300 — every way a spell or ability gets targets announces them once
/// through <c>OntoTheStack</c>: a cast (CR 601.2c), a copy put on the stack with
/// its targets (CR 707.10), and a target changed while it is on the stack
/// (CR 115.7). Triggered abilities are proved in real games
/// (<c>BecomesTargetedInAGameTests</c>).
/// </summary>
public sealed class OntoTheStackTests
{
    private readonly TestGame _game = new();

    private static object[] Chosen(TargetsChosenEvent e) => e.Targets.OfType<Target>().Select(t => t.TargetObject!).ToArray();

    [Fact]
    public async Task ACast_IsAnnouncedAsCast_ThenItsTargetsBecomeTargeted()
    {
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");
        var order = new List<string>();
        _game.Services.EventBus.Subscribe<SpellCastEvent>(_ => order.Add("cast"));
        _game.Services.EventBus.Subscribe<StackObjectAddedEvent>(_ => order.Add("on the stack"));
        var chosen = _game.Record<TargetsChosenEvent>();
        _game.Services.EventBus.Subscribe<TargetsChosenEvent>(_ => order.Add("targets"));

        (await _game.CastAsync(_game.Alice, bolt, _game.Bob)).Should().BeTrue();

        order.Should().Equal(new[] { "on the stack", "cast", "targets" },
            "the client folds the targets into the cast line, so they follow the cast");
        chosen.Should().ContainSingle().Which.Should().Match<TargetsChosenEvent>(e => Chosen(e).SequenceEqual(new object[] { _game.Bob }));
    }

    [Fact]
    public void ACopy_PutOnTheStack_AnnouncesTheTargetsItKeeps()
    {
        var card = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        var spell = _game.PushSpell(_game.Alice, card);
        spell.ChosenTargets.Add(_game.Bob);
        var chosen = _game.Record<TargetsChosenEvent>();

        using (_game.Game.EnterScope()) SpellCopier.PushCopyOfTopSpell(_game.Services.Stack, spell);

        var copy = _game.Services.Stack.Top;
        copy.Should().NotBeSameAs(spell);
        chosen.Should().ContainSingle("CR 707.10 — the copy's target becomes the copy's target as it is put on")
            .Which.StackObject.Should().BeSameAs(copy);
        Chosen(chosen[0]).Should().Equal(_game.Bob);
    }

    [Fact]
    public void ARedirect_AnnouncesOnlyTheNewTarget()
    {
        var card = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        var spell = _game.PushSpell(_game.Alice, card);
        spell.ChosenTargets.Add(_game.Bob);
        var chosen = _game.Record<TargetsChosenEvent>();

        using (_game.Game.EnterScope()) spell.TryRedirectTarget(0, _game.Alice).Should().BeTrue();

        chosen.Should().ContainSingle("CR 115.7 — the new target becomes a target of the spell")
            .Which.StackObject.Should().BeSameAs(spell);
        Chosen(chosen[0]).Should().Equal(_game.Alice);
    }

    [Fact]
    public async Task CopyAndRedirectTargetingTriggersOccurOnceAndHeroicNeedsACast()
    {
        var heroic = _game.Place(_game.Alice, "Akroan Crusader");
        var ward = _game.Place(_game.Bob, "Tolarian Terror");
        var oldTarget = _game.Place(_game.Bob, "Grizzly Bears");
        var growth = _game.Place(_game.Alice, "Giant Growth", ZoneType.Hand);
        var secondGrowth = _game.Place(_game.Alice, "Giant Growth", ZoneType.Hand);
        _game.AddMana(_game.Alice, "GG");
        var stack = _game.Services.Stack;
        var order = new List<string>();
        _game.Services.EventBus.Subscribe<StackObjectAddedEvent>(_ => order.Add("stack"));
        _game.Services.EventBus.Subscribe<TargetsChosenEvent>(_ => order.Add("targets"));
        var announced = _game.Record<TargetsChosenEvent>();
        var casts = _game.Record<SpellCastEvent>();

        (await _game.CastAsync(_game.Alice, growth, oldTarget)).Should().BeTrue();
        var original = (Majik.Core.Spells.Spell)stack.Top!;
        _game.Services.Triggers.PendingCount.Should().Be(0);
        original.TryRedirectTarget(0, ward, _game.Context()).Should().BeTrue();
        _game.Services.Triggers.PendingCount.Should().Be(1);

        var agent = _game.Script(_game.Alice);
        agent.QueueTargets([heroic]);
        order.Clear();
        await SpellCopier.PushCopyOfTopSpellAsync(stack, original,
            Majik.Core.Decisions.AgentDecisions.Of(agent), _game.Context());
        order.Should().Equal("stack", "targets");
        _game.Services.Triggers.PendingCount.Should().Be(1);
        casts.Should().ContainSingle();

        (await _game.CastAsync(_game.Alice, secondGrowth, heroic)).Should().BeTrue();
        _game.Services.Triggers.PendingCount.Should().Be(1, "the qualifying cast queues heroic");
        stack.GetAll().OfType<Majik.Core.Abilities.TriggeredAbility>()
            .Should().ContainSingle(ability => ReferenceEquals(ability.Source, ward));
        announced.Select(Chosen).Should().BeEquivalentTo(new object[][] { [oldTarget], [ward], [heroic], [heroic] },
            options => options.WithStrictOrdering());
        casts.Should().HaveCount(2);

        await _game.ResolveAsync();
        _game.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(card => card.Name == "Soldier");
    }

    [Fact]
    public void AnObjectWithNoTargets_AnnouncesNothing()
    {
        var card = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        var spell = _game.PushSpell(_game.Alice, card);
        var chosen = _game.Record<TargetsChosenEvent>();

        using (_game.Game.EnterScope()) SpellCopier.PushCopyOfTopSpell(_game.Services.Stack, spell);

        chosen.Should().BeEmpty("CR 601.2c — an untargeted object makes nothing a target");
    }
}
