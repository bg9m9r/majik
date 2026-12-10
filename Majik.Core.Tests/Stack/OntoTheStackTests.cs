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

        using (_game.Game.EnterScope()) spell.RedirectTarget(0, _game.Alice);

        chosen.Should().ContainSingle("CR 115.7 — the new target becomes a target of the spell")
            .Which.StackObject.Should().BeSameAs(spell);
        Chosen(chosen[0]).Should().Equal(_game.Alice);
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
