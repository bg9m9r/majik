using System.Text.Json;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 708.2 / 708.5 / 406.3 — no view of an opponent carries the id or name of
/// the card behind a face-down object (#5008): not the snapshot, not a prompt,
/// not the payload of any event that can name it.
/// </summary>
[Trait("Category", "Guard")]
public class FaceDownIdGuardTests
{
    private const string Secret = "Secret Bear";

    private readonly TestGame _game = new(carol: new());
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    /// <summary>Events whose payload names no object that can be face down: only
    /// players, steps and counts, or a card in a hand or library, or a card the
    /// event itself shows to everyone.</summary>
    private static readonly HashSet<string> NameNoFaceDownObject = new()
    {
        nameof(CardDrawnEvent), "CardRevealedEvent", "CardCycledEvent", "DiscardedEvent", "SurveilEvent",
        nameof(LifeChangedEvent), "LifePaidEvent", "CostsPaidEvent", "GameStateChangedEvent",
        "PhaseStateChangedEvent", "StepStartedEvent", nameof(TurnStartedEvent), "TurnEndedEvent",
        "ExtraPhaseAddedEvent", "ExtraTurnAddedEvent", "PlayerLostEvent", "CombatEndedEvent", "LibraryShuffledEvent", "LoopSafetyNetTrippedEvent",
        "PriorityPassedEvent", "PriorityReceivedEvent",
    };

    public static TheoryData<string> Kinds => new()
    {
        "manifest", "cloak", "face-down permanent", "face-down spell", "face-down exile",
    };

    // Alice makes one face-down object: the object, and the card behind it.
    private (Permanent Object, Card Card) Hide(string kind)
    {
        var zones = _game.Services.Zones;
        var bear = new Creature(Secret, "{2}{G}", 2, 2);
        bear.SetOwner(Alice);
        bear.SetController(Alice);
        using var scope = _game.Game.EnterScope();
        switch (kind)
        {
            case "manifest":
                _game.Place(Alice, bear, ZoneType.Library);
                return (ManifestEffect.Resolve(Alice, zones)!, bear);
            case "cloak":
                _game.Place(Alice, bear, ZoneType.Library);
                return (CloakEffect.Cloak(Alice, zones)!, bear);
            case "face-down permanent":
                _game.Place(Alice, bear);
                bear.MarkFaceDown();
                return (bear, bear);
            case "face-down spell":
                _game.Place(Alice, bear, ZoneType.Hand);
                bear.MarkFaceDown();
                zones.MoveCard(bear, ZoneType.Hand, ZoneType.Stack, Alice);
                _game.Services.Stack.Push(new Spell(bear, Alice));
                return (bear, bear);
            case "face-down exile":
                _game.Place(Alice, bear, ZoneType.Library);
                zones.ExileFaceDown(bear, ZoneType.Library, new[] { Alice }, Alice);
                return (bear, bear);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    // Every kind of event that can name an object, built around this one.
    private IReadOnlyList<GameEvent> EventsNaming(Permanent hidden)
    {
        var bystander = new Creature("Bystander", "{1}", 1, 1);
        bystander.SetController(Bob);
        _game.Place(Bob, bystander);
        var shockCard = new Instant("Shock", "{R}");
        shockCard.SetController(Bob);
        _game.Place(Bob, shockCard, ZoneType.Stack);

        var spell = new Spell(hidden, Alice);
        var shock = new Spell(shockCard, Bob);
        var says = new IEffect[] { new Effect(Secret + " stirs.", () => { }) };
        var trigger = new TriggeredAbility(hidden, Alice,
            new EventTriggerCondition<LifeChangedEvent>((_, _) => true), effects: says);
        var activated = new ActivatedAbility(hidden, Alice, effects: says);

        // The declaration events read the game's combat, so each is built from
        // one: the object attacking and blocked, blocking, and attacked. Off
        // the battlefield it is in none of them (CR 506.4).
        var attacking = LiveAttack.Declare(Alice, Bob, hidden);
        LiveAttack.Block(bystander, hidden);
        var blocking = LiveAttack.Declare(Bob, Alice, bystander);
        LiveAttack.Block(hidden, bystander);
        LiveAttack.Begin(Bob); // a new one: Declare adds to a running combat
        var attacked = LiveAttack.Declare(Bob, hidden, bystander);

        var mana = ManaCost.Parse("G");
        var face = CardObservation.Capture(_game.Game, hidden, hidden.Zone);
        return new GameEvent[]
        {
            new CardMovedEvent(hidden, hidden.Zone, hidden.Zone),
            new PermanentFaceChanged(hidden, Majik.Core.Primitives.FaceChangeKind.Transform, face, face),
            new SpellCastEvent(spell),
            new StackObjectAddedEvent(spell),
            new StackObjectAddedEvent(trigger),
            new StackObjectAddedEvent(activated),
            new StackObjectResolvedEvent(spell),
            new StackObjectResolvedEvent(activated),
            new DamageDealtEvent(hidden, null, null, Bob, 2, DamageType.Spell),
            new DamageDealtEvent(shockCard, null, hidden, null, 2, DamageType.Spell),
            new CombatDamageDealtEvent(hidden, Bob, 2),
            new CombatDamageDealtEvent(bystander, hidden, 2),
            new CounterAddedEvent(hidden, CounterType.PlusOnePlusOne, 1),
            new ContinuousEffectAddedEvent(new HiddenSourceEffect(hidden)),
            new ContinuousEffectRemovedEvent(new HiddenSourceEffect(hidden)),
            new AbilityActivatedEvent(activated),
            new AttackersDeclaredEvent(attacking),
            new BlockersDeclaredEvent(attacking),
            new BlockersDeclaredEvent(blocking),
            new AttackersDeclaredEvent(attacked),
            new CreatureAttacksEvent(hidden, Bob),
            new CreatureAttacksEvent(bystander, hidden),
            new CreatureBlocksEvent(hidden, bystander),
            new CreatureBlocksEvent(bystander, hidden),
            new PermanentSacrificedEvent(hidden, Alice, false),
            new PermanentTappedEvent(hidden),
            new SpellCounteredEvent(spell, Bob),
            new SpellCounteredEvent(shock, Alice) { CounteringObject = trigger, CounteringEntryId = Guid.NewGuid() },
            new TriggeredAbilityCounteredEvent(trigger, "countered"),
            new TriggeredAbilityTriggeredEvent(trigger, new LifeChangedEvent(Alice, 20, 19)),
            new ManaAbilityActivatedEvent(new ManaAbility(hidden, Alice, mana), Alice, mana),
            new TargetsChosenEvent(shock, new ITarget[] { Target.Permanent(hidden) }),
        };
    }

    private string SnapshotJson(Player viewer) => JsonSerializer.Serialize(StateSnapshotter.Snapshot(
        Guid.NewGuid(), 1, null, Alice, new[] { Alice, Bob, Carol }, _game.Services.Stack, viewer));

    // What GameFacade sends a seat: its own payload when the event has one.
    private string Delivered(GameEvent e, Player viewer) => EventPayloadBuilder.Build(
        e, EventPayloadBuilder.RequiresPerViewerMasking(e) ? viewer : null, null, _game.Services.Stack).GetRawText();

    private string TargetPromptJson(Player viewer, Permanent candidate)
    {
        var agent = new RemoteAgent(viewer, _ => candidate);
        var context = new Majik.Core.Game.GameContext(viewer, new[] { Alice, Bob, Carol }, viewer, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, _game.Services.Stack);
        _ = agent.ChooseTargetsAsync(context, new TargetRequest(
            "target", 1, 1, new object[] { candidate }, BotIntent.None));
        return JsonSerializer.Serialize(agent.PendingPayload);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void NoOpponentsView_CarriesTheCardBehindAFaceDownObject(string kind)
    {
        var moves = new List<GameEvent>();
        _game.Services.EventBus.Subscribe<CardMovedEvent>(moves.Add);
        var (hidden, card) = Hide(kind);
        var events = moves.ToList().Concat(EventsNaming(hidden)).ToList();
        AddAbilitiesBy(hidden);
        var cardId = card.InstanceId.ToString();

        SnapshotJson(Alice).Should().Contain(Secret, "its controller may look at it");

        foreach (var opponent in new[] { Bob, Carol })
        {
            SnapshotJson(opponent).Should()
                .Contain(StateSnapshotter.IdFor(hidden, opponent).ToString())
                .And.NotContain(cardId).And.NotContain(Secret);
            TargetPromptJson(opponent, hidden).Should()
                .Contain(StateSnapshotter.IdFor(hidden, opponent).ToString())
                .And.NotContain(cardId).And.NotContain(Secret);
            foreach (var e in events)
            {
                Delivered(e, opponent).Should().NotContain(cardId, "{0} is sent to opponents", e.GetType().Name)
                    .And.NotContain(Secret, "{0} is sent to opponents", e.GetType().Name);
            }
        }
    }

    // The check above passes for a declaration that names nothing: a face-down
    // permanent is in each of these, under the opponent's own id for it.
    [Theory]
    [InlineData("manifest")]
    [InlineData("cloak")]
    [InlineData("face-down permanent")]
    public void EachCombatDeclaration_NamesAFaceDownPermanentByTheViewersId(string kind)
    {
        var (hidden, _) = Hide(kind);
        var declarations = EventsNaming(hidden)
            .Where(e => e is AttackersDeclaredEvent or BlockersDeclaredEvent).ToList();

        declarations.Should().HaveCount(4);
        foreach (var opponent in new[] { Bob, Carol })
        {
            var id = StateSnapshotter.IdFor(hidden, opponent).ToString();
            foreach (var e in declarations)
            {
                Delivered(e, opponent).Should().Contain(id, "{0} names it", e.GetType().Name);
            }
        }
    }

    [Fact]
    public void EveryEventWithATypedPayload_IsBuiltHere_OrNamesNoFaceDownObject()
    {
        var (hidden, _) = Hide("face-down permanent");

        EventPayloadCoverageTests.MigratedEvents
            .Except(EventsNaming(hidden).Select(e => e.GetType().Name))
            .Except(NameNoFaceDownObject)
            .Should().BeEmpty("a payload that can name a face-down object takes its id from "
                + "StateSnapshotter.IdFor, is listed in EventPayloadBuilder.CardsNamed and is built in EventsNaming");
    }

    // #5351 — what an ability was added by is named only as the viewer may know it:
    // a keyword counter on the face-down object, and a keyword its ability gives
    // another creature, carry neither the card's id nor its name (CR 708.2).
    private void AddAbilitiesBy(Permanent hidden)
    {
        if (hidden.Zone != ZoneType.Battlefield) return;
        hidden.Counters.Add(new CounterType("Flying"), 1);
        var onlooker = new Creature("Onlooker", "{1}", 1, 1);
        onlooker.SetController(Bob);
        _game.Place(Bob, onlooker);
        using (DamageSourceScope.Enter(new ActivatedAbility(hidden, Alice)))
            _game.Services.Effects.Register(AbilityEffects.GrantUntilEndOfTurn(onlooker, "Trample"));
        _game.Services.Effects.OriginsOf(onlooker).OfKeyword("Trample")!.By.Should().BeSameAs(hidden);
        _game.Services.Effects.OriginsOf(hidden).OfKeyword("Flying")!.By.Should().BeSameAs(hidden);
    }

    private sealed class HiddenSourceEffect : ContinuousEffect
    {
        private readonly Permanent _source;
        public HiddenSourceEffect(Permanent source) => _source = source;
        public override Layer Layer => Layer.PT_Modify;
        public override Permanent? Source => _source;
        public override bool AppliesTo(Creature creature) => false;
        public override void Apply(CreatureCharacteristics chars) { }
    }
}
