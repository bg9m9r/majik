using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4580 (structural step 5.7) — CR 400.7: what outlives a resolution refers to
/// an object, never to a later object of the same card. One rule
/// (<see cref="TrackedObject"/>) decides it for a continuous effect, a delayed
/// triggered ability and an attachment. Real games.
/// </summary>
public sealed class ObjectTrackingInAGameTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    // ── Delayed triggered abilities (CR 603.7c) ─────────────────────────────

    private async Task<Creature> SneakInBears()
    {
        var sneak = (Permanent)_game.Place(Alice, "Sneak Attack");
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears", ZoneType.Hand);
        _game.AddMana(Alice, "R");
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueFromHand(bears);
        (await _game.ActivateAsync(Alice, sneak.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Battlefield, "Sneak Attack put it onto the battlefield");
        return bears;
    }

    [Fact]
    public async Task SneakAttack_SacrificesTheCreatureItPutOntoTheBattlefield_AtTheNextEndStep()
    {
        var bears = await SneakInBears();

        await _game.BeginStepAsync(StepStateType.End);
        await _game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Graveyard, "\"sacrifice it at the beginning of the next end step\"");
    }

    [Fact]
    public async Task SneakAttack_DoesNotSacrificeTheCreature_OnceItLeftAndCameBack()
    {
        var bears = await SneakInBears();
        var cloudshift = _game.Place(Alice, "Cloudshift", ZoneType.Hand);
        _game.AddMana(Alice, "W");
        (await _game.CastAsync(Alice, cloudshift, bears)).Should().BeTrue();
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Battlefield, "Cloudshift returned it");

        await _game.BeginStepAsync(StepStateType.End);
        await _game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield,
            "CR 603.7c / 400.7: \"it\" is the creature Sneak Attack put onto the battlefield, and the one "
            + "Cloudshift returned is a new object");
    }

    [Fact]
    public async Task ADelayedReturn_DoesNotReturnALaterObjectOfTheCard()
    {
        // Flickerwisp: "exile another target permanent. Return that card to the
        // battlefield under its owner's control at the beginning of the next end step."
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var wisp = _game.Place(Alice, "Flickerwisp", ZoneType.Hand);
        _game.Script(Alice).QueueTargets([bears]);
        _game.Enter(Alice, wisp);
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Exile, "Flickerwisp exiled it");

        // It leaves exile and is exiled again by something else: the card in
        // exile at the end step is not the object Flickerwisp exiled.
        _game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Graveyard);
        _game.Services.Zones.MoveCard(bears, ZoneType.Graveyard, ZoneType.Exile);

        await _game.BeginStepAsync(StepStateType.End);
        await _game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Exile,
            "CR 603.7c / 400.7: \"that card\" is the object Flickerwisp exiled; a later object of the card stays where it is");
    }

    [Fact]
    public async Task ADelayedReturn_ReturnsTheObjectItExiled()
    {
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var wisp = _game.Place(Alice, "Flickerwisp", ZoneType.Hand);
        _game.Script(Alice).QueueTargets([bears]);
        _game.Enter(Alice, wisp);
        await _game.ResolveAsync();

        await _game.BeginStepAsync(StepStateType.End);
        await _game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield, "it returns at the beginning of the next end step");
    }

    [Fact]
    public async Task ADelayedAbility_OnALaterTurn_ReadsTheObjectItWasCreatedFor()
    {
        // The source has two +1/+1 counters when the ability is created. It dies,
        // comes back as a new object and dies again; a turn begins. The ability
        // still asks about the object that made it (CR 603.7, 608.2h).
        var source = (Creature)_game.Place(Alice, "Grizzly Bears");
        Majik.Core.Services.CountersService.Add(source, Majik.Core.Counters.CounterType.PlusOnePlusOne, 2);
        var createdFor = source.Ref;
        int? countersRead = null;
        int? powerRead = null;
        _game.Services.Triggers.RegisterDelayed(new DelayedTriggeredAbility(
            source, Alice,
            Triggers.OnStepBegin(Bob, StepStateType.Upkeep),
            About.NoObject,
            effects:
            [
                Fx.Inline("read the source as it last existed", rc =>
                {
                    var view = rc.SourceView(source);
                    countersRead = view.Status.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne);
                    powerRead = view.Power;
                    return ValueTask.CompletedTask;
                }),
            ]));

        _game.Services.Zones.MoveCard(source, ZoneType.Battlefield, ZoneType.Graveyard);
        _game.Services.Zones.MoveCard(source, ZoneType.Graveyard, ZoneType.Battlefield);
        _game.Services.Zones.MoveCard(source, ZoneType.Battlefield, ZoneType.Graveyard);

        await _game.RunTurnAsync(Bob);

        countersRead.Should().Be(2, "the object the ability was created for had two counters; the later one had none");
        powerRead.Should().Be(4);

        await _game.RunTurnAsync(Alice);
        _game.Game.LastKnown(createdFor).Should().BeNull(
            "the ability has resolved: nothing refers to that object any more, and a turn has begun since");
    }

    [Fact]
    public async Task ADelayedAbility_KeepsWhatItNames_AcrossATurn()
    {
        var source = (Creature)_game.Place(Alice, "Grizzly Bears");
        var named = (Creature)_game.Place(Bob, "Hill Giant");
        var sourceObject = source.Ref;
        var namedObject = named.Ref;
        // "At the beginning of your next upkeep": Alice's, two turns from now.
        _game.Services.Triggers.RegisterDelayed(new DelayedTriggeredAbility(
            source, Alice,
            Triggers.OnStepBegin(Alice, StepStateType.Upkeep),
            About.Watching(named)));

        _game.Services.Zones.MoveCard(source, ZoneType.Battlefield, ZoneType.Graveyard);
        _game.Services.Zones.MoveCard(named, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.RunTurnAsync(Bob);

        _game.Game.LastKnown(sourceObject).Should().NotBeNull("the waiting ability may still ask about its source (CR 608.2h)");
        _game.Game.LastKnown(namedObject).Should().NotBeNull("and about the object it names");
    }

    // ── Continuous effects (CR 611.2c) ──────────────────────────────────────

    private sealed class Shrink : ContinuousEffect
    {
        private readonly Permanent _source;
        private readonly Permanent _target;

        public Shrink(Permanent source, Permanent target)
        {
            _source = source;
            _target = target;
            Tracks(target);
        }

        public override Layer Layer => Layer.PT_Modify;
        public override Permanent? Source => _source;
        public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, _target);
        public override void Apply(CreatureCharacteristics chars) => chars.Power -= 1;
    }

    [Fact]
    public async Task AnEffect_KeepsItsSourcesLastKnownInformation_ForAsLongAsItLasts()
    {
        // "Until your next turn, target creature gets -1/-0", from a permanent
        // that then leaves: the effect goes on, and may ask about its source.
        var source = (Creature)_game.Place(Alice, "Grizzly Bears");
        var target = (Creature)_game.Place(Bob, "Hill Giant");
        var sourceObject = source.Ref;
        _game.Services.Effects.Register(new Shrink(source, target).UntilNextTurnOf(Alice));
        _game.Services.Zones.MoveCard(source, ZoneType.Battlefield, ZoneType.Graveyard);

        await _game.RunTurnAsync(Bob);

        target.Power.Should().Be(2, "the effect lasts until Alice's next turn");
        _game.Game.LastKnown(sourceObject).Should().NotBeNull(
            "CR 608.2h: a registered effect refers to its source object, so that object's last known information "
            + "outlives the turn it left in");

        await _game.RunTurnAsync(Alice, turn: 3);
        await _game.RunTurnAsync(Bob, turn: 4);

        target.Power.Should().Be(3, "the effect ended as Alice's next turn began");
        _game.Game.LastKnown(sourceObject).Should().BeNull("nothing refers to the object any more");
    }

    [Fact]
    public void AnEffect_StopsApplying_WhenItsObjectChangesZones_AndDoesNotFollowTheCardBack()
    {
        var source = (Creature)_game.Place(Alice, "Grizzly Bears");
        var target = (Creature)_game.Place(Bob, "Hill Giant");
        var effect = new Shrink(source, target);
        _game.Services.Effects.Register(effect);
        target.Power.Should().Be(2);

        _game.Services.Zones.MoveCard(target, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(target, ZoneType.Exile, ZoneType.Battlefield);

        target.Power.Should().Be(3, "CR 611.2c / 400.7: the effect applied to the object that left");
        effect.IsLive().Should().BeFalse();
    }

    // ── Attachments (CR 704.5m, 704.5n) ─────────────────────────────────────

    [Fact]
    public void AnEquipment_WhoseCreatureLeft_IsUnattachedByStateBasedActions_NotByTheMove()
    {
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        var blade = (Permanent)_game.Place(Alice, "Bonesplitter");
        blade.AttachTo(bears);
        bears.Power.Should().Be(4, "Bonesplitter gives +2/+0");
        var actions = _game.Record<StateBasedActionExecutedEvent>();

        _game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Battlefield);

        blade.AttachedTo.Should().BeNull("the creature it was attached to is gone (CR 400.7)");
        blade.IsAttachedToAnObjectThatIsGone.Should().BeTrue(
            "nothing took the link off as the creature left: it names an object that no longer exists");
        bears.Attachments.Should().BeEmpty("the creature that came back is a new object");
        bears.Power.Should().Be(2);

        _game.CheckStateBasedActions().Should().BeTrue("CR 704.5n: the Equipment becomes unattached");

        blade.IsAttachedToAnObjectThatIsGone.Should().BeFalse();
        blade.Zone.Should().Be(ZoneType.Battlefield, "an Equipment stays on the battlefield (CR 301.5c)");
        actions.Should().ContainSingle(a => a.ActionDescription.Contains("Bonesplitter unattached"));
        _game.CheckStateBasedActions().Should().BeFalse("nothing is left to do");
    }

    [Fact]
    public void AnAura_WhoseCreatureLeft_IsPutIntoTheGraveyardByStateBasedActions()
    {
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var pacifism = (Permanent)_game.Place(Alice, "Pacifism");
        pacifism.AttachTo(bears);

        _game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Battlefield);

        pacifism.Zone.Should().Be(ZoneType.Battlefield, "state-based actions have not been checked yet");
        pacifism.AttachedTo.Should().BeNull("the creature it enchanted is gone (CR 400.7)");

        _game.CheckStateBasedActions().Should().BeTrue();

        pacifism.Zone.Should().Be(ZoneType.Graveyard, "CR 704.5m: an Aura attached to nothing is put into its owner's graveyard");
        bears.Attachments.Should().BeEmpty();
    }

    [Fact]
    public void TheCreatureThatLeft_IsRememberedWithWhatWasAttachedToIt()
    {
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        var blade = (Permanent)_game.Place(Alice, "Bonesplitter");
        blade.AttachTo(bears);
        var moves = _game.Record<CardMovedEvent>();

        _game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard);

        var died = moves.Single(m => ReferenceEquals(m.DepartedCard, bears));
        died.LeftWithAttached(blade).Should().BeTrue("CR 603.10a: it left with the Equipment attached");
        died.LastKnown!.Attachments.Should().Equal(blade);

        // Its last known information does not change with what happens later.
        _game.Services.Zones.MoveCard(blade, ZoneType.Battlefield, ZoneType.Graveyard);
        died.LastKnown!.Attachments.Should().Equal(blade);
    }

    [Fact]
    public async Task AnAuraSpell_ThatResolves_IsAttachedAsThePermanentItBecomes()
    {
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        var skills = (Permanent)_game.Place(Alice, "Madcap Skills", ZoneType.Hand);
        _game.AddMana(Alice, "1R");
        (await _game.CastAsync(Alice, skills, bears)).Should().BeTrue();
        await _game.ResolveAsync();

        skills.Zone.Should().Be(ZoneType.Battlefield);
        skills.AttachedTo.Should().BeSameAs(bears, "CR 303.4a: the Aura enters attached to its target");
        bears.Attachments.Should().Equal(new[] { skills }, "the creature names the Aura as the permanent it is now");
        _game.CheckStateBasedActions().Should().BeFalse();
    }

    // ── The rule itself ─────────────────────────────────────────────────────

    [Fact]
    public void TheRule_AgreesWithTheGame_ForEveryZoneChange()
    {
        var zones = Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None).ToArray();
        foreach (var from in zones)
        {
            foreach (var to in zones.Where(z => z != from))
            {
                var card = (Card)_game.Place(Alice, "Grizzly Bears", from);
                var tracked = TrackedObject.Of(card)!;
                tracked.Current.Should().BeSameAs(_game.Game.TryGet(tracked.Ref));
                tracked.Current.Should().BeSameAs(card);

                _game.Services.Zones.MoveCard(card, from, to);

                tracked.Current.Should().BeNull($"CR 400.7: from {from} to {to} it became a new object");
                tracked.IsGone.Should().BeTrue();
                _game.Game.TryGet(tracked.Ref).Should().BeNull("Game.TryGet says the same");
                TrackedObject.Of(card)!.Current.Should().BeSameAs(card, "taken now, it names the new object");
            }
        }
    }

    [Fact]
    public void TheRule_AgreesWithTheGame_WhenACardLeavesTheGameWithItsOwner()
    {
        // #4778 — CR 800.4a: a player leaves a game that goes on and every
        // object they own leaves it. That is a zone change like any other
        // (CR 400.7): whatever referred to the object refers to nothing.
        using var table = new TestGame(carol: new());
        var bob = table.Bob;
        var zones = Enum.GetValues<ZoneType>().Where(z => z is not (ZoneType.None or ZoneType.Sideboard)).ToArray();
        var followed = zones.Select(from =>
        {
            var card = (Card)table.Place(bob, "Grizzly Bears", from);
            return (From: from, Card: card, Tracked: TrackedObject.Of(card)!);
        }).ToList();
        var awaited = TrackedObject.NextOnTheBattlefield(followed.Single(f => f.From == ZoneType.Stack).Card)!;
        var outside = (Card)table.Place(bob, "Grizzly Bears", ZoneType.Sideboard);
        foreach (var (_, card, tracked) in followed)
        {
            tracked.Current.Should().BeSameAs(card);
            table.Game.TryGet(tracked.Ref).Should().BeSameAs(card);
        }

        table.Game.Leave(bob, Majik.Core.Game.LeaveReason.Lost);

        foreach (var (from, card, tracked) in followed)
        {
            card.HasLeftTheGame.Should().BeTrue($"the card in his {from} left the game");
            tracked.Current.Should().BeNull($"CR 400.7 / 800.4a: from {from} it left the game");
            tracked.IsGone.Should().BeTrue();
            table.Game.TryGet(tracked.Ref).Should().BeNull("Game.TryGet says the same");
            var takenNow = TrackedObject.Of(card)!;
            takenNow.Current.Should().BeNull("a card that has left the game is no object of it");
            takenNow.IsGone.Should().BeTrue();
            table.Game.TryGet(card.Ref).Should().BeNull("Game.TryGet says the same");
        }
        awaited.Current.Should().BeNull();
        awaited.IsGone.Should().BeTrue("the spell will never become the permanent");
        outside.HasLeftTheGame.Should().BeFalse("CR 400.11a: a sideboard is outside the game already");
    }

    [Fact]
    public void ThePermanentACardBecomes_IsFollowedOntoTheBattlefield_ThroughTheStackOnly()
    {
        // CR 400.7a — an effect on a permanent spell applies to the permanent it becomes.
        var cast = (Card)_game.Place(Alice, "Grizzly Bears", ZoneType.Hand);
        var awaited = TrackedObject.NextOnTheBattlefield(cast)!;
        awaited.Current.Should().BeNull("it is not on the battlefield yet");
        awaited.IsGone.Should().BeFalse();

        _game.Services.Zones.MoveCard(cast, ZoneType.Hand, ZoneType.Stack);
        awaited.Current.Should().BeNull();
        awaited.IsGone.Should().BeFalse("a spell may still become the permanent");

        _game.Services.Zones.MoveCard(cast, ZoneType.Stack, ZoneType.Battlefield);
        awaited.Current.Should().BeSameAs(cast);
        awaited.Ref.Should().Be(cast.Ref);

        _game.Services.Zones.MoveCard(cast, ZoneType.Battlefield, ZoneType.Hand);
        awaited.Current.Should().BeNull("that permanent is gone");
        awaited.IsGone.Should().BeTrue();

        // Countered: it never becomes the permanent.
        var countered = (Card)_game.Place(Alice, "Grizzly Bears", ZoneType.Stack);
        var never = TrackedObject.NextOnTheBattlefield(countered)!;
        _game.Services.Zones.MoveCard(countered, ZoneType.Stack, ZoneType.Graveyard);
        never.IsGone.Should().BeTrue();
        _game.Services.Zones.MoveCard(countered, ZoneType.Graveyard, ZoneType.Battlefield);
        never.IsGone.Should().BeTrue("the permanent it becomes later is not the one the spell would have become");
        never.Current.Should().BeNull();
    }

    [Fact]
    public void AnObjectNamedAtRegistration_IsNamedOnce()
    {
        // An effect names its objects as it is first registered. A copy of the
        // game registers the effect again; that must not make it follow the card.
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        var tracked = TrackedObject.Of(bears)!;
        tracked.TakeNow();
        tracked.Current.Should().BeSameAs(bears);

        _game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard);
        _game.Services.Zones.MoveCard(bears, ZoneType.Graveyard, ZoneType.Battlefield);
        tracked.TakeNow();

        tracked.Current.Should().BeNull("CR 400.7: registered again, it still names the object that ended");
        tracked.IsGone.Should().BeTrue();
    }
}
