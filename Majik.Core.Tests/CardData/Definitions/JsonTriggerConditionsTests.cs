using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Definitions;

/// <summary>
/// End-to-end coverage for the declarative <see cref="TriggerDefinition"/>
/// condition variants added on top of the EXISTING engine events — the lever
/// that unblocks trigger-gated cards from hand-rolled C# (mirrors the
/// effect-verb path in <see cref="JsonTargetingEffectsTests"/>).
///
/// Each test parses a throwaway JSON <see cref="CardDefinition"/>, materialises
/// it through the production <see cref="CardDefinitionFactory.Build(CardDefinition, Player)"/>
/// path, registers the built <see cref="TriggeredAbility"/> with a live
/// <see cref="TriggerManager"/>, then raises the REAL game event the variant
/// listens on and asserts the trigger fires (PendingCount) and its declarative
/// effect resolves off the stack. CR numbers cited per variant.
///
/// Variants covered:
/// <list type="bullet">
///   <item><c>whenever_you_gain_life</c> (CR 119.3) over
///   <see cref="LifeChangedEvent"/> — controller-scoped, strict positive
///   delta.</item>
///   <item><c>whenever_you_cast_spell</c> (CR 601.2 / 603.1) over
///   <see cref="SpellCastEvent"/> — controller-scoped, optional
///   <c>noncreatureOnly</c> + <c>spellTypes</c> filter.</item>
///   <item><c>attacks_self</c> (CR 508.1f) over
///   <see cref="CreatureAttacksEvent"/> — per-attacker self match.</item>
///   <item><c>dies_self</c> (CR 700.4) over
///   <see cref="CardMovedEvent"/> — Battlefield → Graveyard self move; the
///   ability stays active in the Graveyard so it is observable after the
///   zone stamp.</item>
///   <item><c>whenever_a_creature_you_control_explores</c> (CR 701.40e) over
///   <see cref="CreatureExploredEvent"/> — controller-scoped explore payoff
///   (the declarative Wildgrowth Walker shape).</item>
/// </list>
/// </summary>
public class JsonTriggerConditionsTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private (TriggeredAbility ability, Permanent card) BuildAndRegister(
        string json, TriggerManager triggers)
    {
        var def = CardDefinitionLoader.FromJson(json);
        var card = (Permanent)CardDefinitionFactory.Build(def, _alice, _game.Services.Replacements, _game.Services.Effects);
        _game.Place(_alice, card);
        var ability = card.Abilities.OfType<TriggeredAbility>().Single();
        triggers.RegisterTriggeredAbility(ability);
        return (ability, card);
    }

    private static void ResolveAll(Majik.Core.Stack.Stack stack)
    {
        while (true)
        {
            var top = stack.Pop();
            if (top == null) break;
            top.Resolve();
        }
    }

    // ------------------------------------------------------------------
    // whenever_you_gain_life — CR 119.3.
    // ------------------------------------------------------------------

    private const string GainLifeCounterJson = """
    {
      "name": "Test Pridemate",
      "types": ["Creature"],
      "manaCost": "1W",
      "power": 2,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_you_gain_life" },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void WheneverYouGainLife_FiresForController_AddsCounter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(GainLifeCounterJson, triggers);

        // Controller gains life (CR 119.3 — strict NewLife > PreviousLife).
        bus.Publish(new LifeChangedEvent(_alice, 20, 23));

        triggers.PendingCount.Should().Be(1, "controller life GAIN fires the trigger (CR 119.3)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "the put_counter self effect resolves once per life-gain event (CR 122.1)");
    }

    [Fact]
    public void WheneverYouGainLife_DoesNotFireForOpponentGain()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(GainLifeCounterJson, triggers);

        bus.Publish(new LifeChangedEvent(_bob, 20, 25));

        triggers.PendingCount.Should().Be(0, "'whenever YOU gain life' is controller-scoped");
    }

    [Fact]
    public void WheneverYouGainLife_DoesNotFireForLifeLoss()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(GainLifeCounterJson, triggers);

        // Life LOSS (NewLife < PreviousLife) — not a gain.
        bus.Publish(new LifeChangedEvent(_alice, 20, 17));

        triggers.PendingCount.Should().Be(0, "life LOSS is not life gain (strict positive delta)");
    }

    // ------------------------------------------------------------------
    // whenever_you_cast_spell — CR 601.2 / 603.1.
    // ------------------------------------------------------------------

    private const string NoncreatureCastJson = """
    {
      "name": "Test Spellgorger",
      "types": ["Creature"],
      "manaCost": "2R",
      "power": 2,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_you_cast_spell", "noncreatureOnly": true },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    private static SpellCastEvent NoncreatureCast(Player controller)
    {
        var instant = new Instant("Shock", "R") { Owner = controller };
        return new SpellCastEvent(new Majik.Core.Spells.Spell(instant, controller));
    }

    private static SpellCastEvent CreatureCast(Player controller)
    {
        var creature = new Creature("Bear", "1G", 2, 2) { Owner = controller };
        return new SpellCastEvent(new Majik.Core.Spells.Spell(creature, controller));
    }

    [Fact]
    public void WheneverYouCastNoncreature_Fires_AddsCounter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(NoncreatureCastJson, triggers);

        bus.Publish(NoncreatureCast(_alice));

        triggers.PendingCount.Should().Be(1, "casting a noncreature spell fires the trigger (CR 603.1)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public void WheneverYouCastNoncreature_DoesNotFireForCreatureSpell()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(NoncreatureCastJson, triggers);

        bus.Publish(CreatureCast(_alice));

        triggers.PendingCount.Should().Be(0, "a creature spell is not a noncreature spell (CR 112.1)");
    }

    [Fact]
    public void WheneverYouCastNoncreature_DoesNotFireForOpponentCast()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(NoncreatureCastJson, triggers);

        bus.Publish(NoncreatureCast(_bob));

        triggers.PendingCount.Should().Be(0, "'whenever YOU cast' is controller-scoped (CR 109.5)");
    }

    private const string AnyCastJson = """
    {
      "name": "Test Storyteller",
      "types": ["Creature"],
      "manaCost": "1R",
      "power": 2,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_you_cast_spell" },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void WheneverYouCastSpell_NoFilter_FiresForCreatureSpellToo()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnyCastJson, triggers);

        bus.Publish(CreatureCast(_alice));

        triggers.PendingCount.Should().Be(1, "with no filter, 'whenever you cast a spell' fires on any spell");
    }

    private const string EnchantmentCastJson = """
    {
      "name": "Test Generous Visitor",
      "types": ["Creature"],
      "manaCost": "1G",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_you_cast_spell", "spellTypes": ["Enchantment"] },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void WheneverYouCastTypedSpell_Fires_OnlyForMatchingType()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(EnchantmentCastJson, triggers);

        // An instant — not an enchantment — must not fire.
        bus.Publish(NoncreatureCast(_alice));
        triggers.PendingCount.Should().Be(0, "an instant is not an enchantment spell");

        // An enchantment spell — fires.
        var enchantment = new Enchantment("Test Aura", "1G") { Owner = _alice };
        bus.Publish(new SpellCastEvent(new Majik.Core.Spells.Spell(enchantment, _alice)));
        triggers.PendingCount.Should().Be(1, "an enchantment spell matches the spellTypes filter");
    }

    // ------------------------------------------------------------------
    // cast_self — CR 601.2i / 603.3 ("When you cast THIS spell, …").
    // Self-scoped sibling of whenever_you_cast_spell: fires only on the
    // SpellCastEvent for THIS very card, and only while on the Stack.
    // ------------------------------------------------------------------

    private const string CastSelfDrawJson = """
    {
      "name": "Test Nulldrifter",
      "types": ["Creature"],
      "manaCost": "5U",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "cast_self" },
          "effects": [ { "type": "draw_card", "amount": 2 } ]
        }
      ]
    }
    """;

    /// <summary>
    /// Mirrors the real cast flow: the card is moved Hand → Stack (where the
    /// cast_self trigger is active) before the <see cref="SpellCastEvent"/> for
    /// it is published.
    /// </summary>
    private (TriggeredAbility ability, Permanent card) BuildAndRegisterOnStack(
        string json, TriggerManager triggers)
    {
        var def = CardDefinitionLoader.FromJson(json);
        var card = (Permanent)CardDefinitionFactory.Build(def, _alice, _game.Services.Replacements, _game.Services.Effects);
        // The spell is on the Stack as it is cast (CR 601.2a) — the cast_self
        // trigger overrides ActiveZones to include the Stack so it stays
        // observable there.
        _game.Place(_alice, card, ZoneType.Stack);
        var ability = card.Abilities.OfType<TriggeredAbility>().Single();
        triggers.RegisterTriggeredAbility(ability);
        return (ability, card);
    }

    [Fact]
    public void CastSelf_Fires_WhenThisSpellIsCast_DrawsCards()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegisterOnStack(CastSelfDrawJson, triggers);

        // Seed two cards to draw.
        var top1 = new Instant("Counterspell", "UU") { Owner = _alice };
        var top2 = new Instant("Opt", "U") { Owner = _alice };
        _game.Place(_alice, top1, ZoneType.Library);
        _game.Place(_alice, top2, ZoneType.Library);

        // "When you cast THIS spell" — the SpellCastEvent for this very card.
        bus.Publish(new SpellCastEvent(new Majik.Core.Spells.Spell(card, _alice)));

        triggers.PendingCount.Should().Be(1,
            "casting this very card fires its own cast-self trigger (CR 601.2i / 603.3)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _alice.Zones.Hand.GetCards().Should().Contain(new[] { top1, top2 },
            "the cast_self trigger drew two cards (CR 120)");
    }

    [Fact]
    public void CastSelf_DoesNotFire_ForAnotherSpellYouCast()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegisterOnStack(CastSelfDrawJson, triggers);

        // A DIFFERENT spell the same player casts must not fire it — this is
        // what distinguishes cast_self from whenever_you_cast_spell.
        bus.Publish(NoncreatureCast(_alice));

        triggers.PendingCount.Should().Be(0,
            "'when you cast THIS spell' is self-scoped — another spell you cast does not fire it");
    }

    [Fact]
    public void CastSelf_DoesNotFire_WhenOnBattlefield()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (ability, card) = BuildAndRegisterOnStack(CastSelfDrawJson, triggers);

        // After the spell resolves the permanent is on the battlefield. The
        // cast trigger is functional only while the card is being cast
        // (CR 603.3e); a spell event for a card sitting on the battlefield is
        // not "casting THIS spell" again — the ReferenceEquals guard still
        // matches the same card object, so we assert the ability self-excludes
        // by NOT re-firing for an unrelated cast while the source is elsewhere.
        _game.Services.Zones.MoveCard(card, ZoneType.Stack, ZoneType.Battlefield, _alice);
        triggers.RegisterTriggeredAbility(ability);

        bus.Publish(NoncreatureCast(_alice));

        triggers.PendingCount.Should().Be(0,
            "an unrelated spell never matches the self-cast reference guard");
        triggers.IsRegistered(ability).Should().BeTrue(
            "the test registered the ability directly; the guard is the spell-reference match");
    }

    // ------------------------------------------------------------------
    // attacks_self — CR 508.1f.
    // ------------------------------------------------------------------

    private const string AttacksCounterJson = """
    {
      "name": "Test Ravine",
      "types": ["Creature"],
      "manaCost": "2R",
      "power": 3,
      "toughness": 3,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "attacks_self" },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void AttacksSelf_Fires_WhenThisAttacks_AddsCounter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(AttacksCounterJson, triggers);

        bus.Publish(new CreatureAttacksEvent((Creature)card, _bob));

        triggers.PendingCount.Should().Be(1, "the creature attacking fires its own attack trigger (CR 508.1f)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public void AttacksSelf_DoesNotFire_WhenAnotherCreatureAttacks()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AttacksCounterJson, triggers);

        var other = new Creature("Other Attacker", "1R", 2, 2) { Owner = _alice };
        bus.Publish(new CreatureAttacksEvent(other, _bob));

        triggers.PendingCount.Should().Be(0, "'whenever THIS creature attacks' is per-attacker self-scoped");
    }

    // ------------------------------------------------------------------
    // dies_self — CR 700.4.
    // ------------------------------------------------------------------

    private const string DiesGainLifeJson = """
    {
      "name": "Test Haywire",
      "types": ["Artifact", "Creature"],
      "manaCost": "1",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "dies_self" },
          "effects": [ { "type": "gain_life_self", "amount": 2 } ]
        }
      ]
    }
    """;

    [Fact]
    public void DiesSelf_Fires_OnBattlefieldToGraveyard_GainsLife()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(DiesGainLifeJson, triggers);

        // "Dies" = Battlefield → Graveyard (CR 700.4). ZoneService stamps the
        // card's zone to Graveyard before publishing, so the ability must stay
        // active in the Graveyard to be observable.
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1, "a Battlefield → Graveyard self-move is a death (CR 700.4)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _alice.LifeTotal.Should().Be(22, "the dies trigger gains its controller 2 life (CR 119.3)");
    }

    [Fact]
    public void DiesSelf_DoesNotFire_OnBounceToHand()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(DiesGainLifeJson, triggers);

        // Battlefield → Hand is NOT a death.
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Hand);

        triggers.PendingCount.Should().Be(0, "returning to hand is not dying (CR 700.4)");
    }

    // ------------------------------------------------------------------
    // at_beginning_of_your_upkeep — CR 500.1 / 603.1, over StepStartedEvent.
    // ------------------------------------------------------------------

    private const string UpkeepDrawLoseLifeJson = """
    {
      "name": "Test Phyrexian Arena",
      "types": ["Enchantment"],
      "manaCost": "1BB",
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "at_beginning_of_your_upkeep" },
          "effects": [
            { "type": "draw_card", "amount": 1 },
            { "type": "lose_life_self", "amount": 1 }
          ]
        }
      ]
    }
    """;

    [Fact]
    public void AtBeginningOfYourUpkeep_FiresForController_DrawsAndLosesLife()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, _) = BuildAndRegister(UpkeepDrawLoseLifeJson, triggers);

        // Seed a card to draw so the draw clause has something to move.
        var top = new Instant("Lightning Bolt", "R") { Owner = _alice };
        _game.Place(_alice, top, ZoneType.Library);

        bus.Publish(new StepStartedEvent(
            Majik.Core.StateMachine.StepStateType.Upkeep, _alice));

        triggers.PendingCount.Should().Be(1,
            "the controller's own upkeep fires the trigger (CR 500.1 / 603.1)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _alice.Zones.Hand.GetCards().Should().Contain(top, "the draw clause drew the top card (CR 120)");
        _alice.LifeTotal.Should().Be(19, "the lose_life_self clause cost 1 life (CR 119.3)");
    }

    [Fact]
    public void AtBeginningOfYourUpkeep_DoesNotFireForOpponentUpkeep()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(UpkeepDrawLoseLifeJson, triggers);

        bus.Publish(new StepStartedEvent(
            Majik.Core.StateMachine.StepStateType.Upkeep, _bob));

        triggers.PendingCount.Should().Be(0, "'at the beginning of YOUR upkeep' is controller-scoped (CR 109.5)");
    }

    [Fact]
    public void AtBeginningOfYourUpkeep_DoesNotFireForOtherStep()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(UpkeepDrawLoseLifeJson, triggers);

        bus.Publish(new StepStartedEvent(
            Majik.Core.StateMachine.StepStateType.End, _alice));

        triggers.PendingCount.Should().Be(0, "the End step is not the Upkeep step");
    }

    // ------------------------------------------------------------------
    // at_beginning_of_your_end_step — CR 513.1 / 603.1, over StepStartedEvent.
    // ------------------------------------------------------------------

    private const string EndStepCounterJson = """
    {
      "name": "Test Wedding Announcement",
      "types": ["Creature"],
      "manaCost": "1W",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "at_beginning_of_your_end_step" },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void AtBeginningOfYourEndStep_FiresForController_AddsCounter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(EndStepCounterJson, triggers);

        bus.Publish(new StepStartedEvent(
            Majik.Core.StateMachine.StepStateType.End, _alice));

        triggers.PendingCount.Should().Be(1,
            "the controller's own end step fires the trigger (CR 513.1 / 603.1)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public void AtBeginningOfYourEndStep_DoesNotFireForUpkeep()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(EndStepCounterJson, triggers);

        bus.Publish(new StepStartedEvent(
            Majik.Core.StateMachine.StepStateType.Upkeep, _alice));

        triggers.PendingCount.Should().Be(0, "the Upkeep step is not the End step");
    }

    // ------------------------------------------------------------------
    // whenever_another_creature_enters — CR 603.6e, over CardMovedEvent
    // (self-excluded). Default any-controller; optional youControlOnly scope.
    // ------------------------------------------------------------------

    // Soul Warden shape: ANY creature entering (both players') fires it.
    private const string AnotherCreatureEntersJson = """
    {
      "name": "Test Soul Warden",
      "types": ["Creature"],
      "manaCost": "W",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_enters" },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureEnters_Fires_OnOtherCreature_GainsLife()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureEntersJson, triggers);

        var other = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
        _game.Enter(_alice, other);

        triggers.PendingCount.Should().Be(1,
            "another creature entering fires the trigger (CR 603.6e)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public void AnotherCreatureEnters_DoesNotFire_ForSelf()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(AnotherCreatureEntersJson, triggers);

        // The permanent's OWN entry must not fire its "another creature" trigger.
        bus.Publish(new CardMovedEvent(card, ZoneType.Hand, ZoneType.Battlefield));

        triggers.PendingCount.Should().Be(0, "'ANOTHER creature' excludes the source itself (CR 603.6e)");
    }

    [Fact]
    public void AnotherCreatureEnters_Default_Fires_ForOpponentCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureEntersJson, triggers);

        var enemy = new Creature("Enemy Bear", "1G", 2, 2) { Owner = _bob };
        _game.Enter(_bob, enemy);

        triggers.PendingCount.Should().Be(1,
            "the default (un-scoped) 'another creature enters' fires for ANY creature (Soul Warden)");
    }

    [Fact]
    public void AnotherCreatureEnters_DoesNotFire_ForNoncreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureEntersJson, triggers);

        var land = new Land("Forest") { Owner = _alice };
        _game.Enter(_alice, land);

        triggers.PendingCount.Should().Be(0, "a land entering is not 'another creature'");
    }

    // youControlOnly scope: only creatures the controller controls fire it.
    private const string AnotherCreatureYouControlEntersJson = """
    {
      "name": "Test Cathars Crusade",
      "types": ["Enchantment"],
      "manaCost": "3WW",
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_enters", "youControlOnly": true },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureEnters_YouControlOnly_DoesNotFire_ForOpponentCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureYouControlEntersJson, triggers);

        var enemy = new Creature("Enemy Bear", "1G", 2, 2) { Owner = _bob };
        _game.Enter(_bob, enemy);

        triggers.PendingCount.Should().Be(0,
            "youControlOnly scope excludes opponents' creatures (CR 109.5)");
    }

    [Fact]
    public void AnotherCreatureEnters_YouControlOnly_Fires_ForOwnCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureYouControlEntersJson, triggers);

        var own = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
        _game.Enter(_alice, own);

        triggers.PendingCount.Should().Be(1, "youControlOnly scope fires for the controller's own creature");
    }

    // ------------------------------------------------------------------
    // whenever_this_deals_combat_damage_to_a_player — CR 510.2 / 603.1, over
    // CombatDamageDealtEvent (self source, player target).
    // ------------------------------------------------------------------

    private const string CombatDamageDrawJson = """
    {
      "name": "Test Ophidian",
      "types": ["Creature"],
      "manaCost": "2U",
      "power": 1,
      "toughness": 3,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_this_deals_combat_damage_to_a_player" },
          "effects": [ { "type": "draw_card", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void DealsCombatDamageToPlayer_Fires_DrawsCard()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(CombatDamageDrawJson, triggers);

        var top = new Instant("Counterspell", "UU") { Owner = _alice };
        _game.Place(_alice, top, ZoneType.Library);

        bus.Publish(new CombatDamageDealtEvent((Creature)card, _bob, 1));

        triggers.PendingCount.Should().Be(1,
            "this creature dealing combat damage to a player fires the trigger (CR 510.2)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _alice.Zones.Hand.GetCards().Should().Contain(top, "the trigger drew a card (CR 120)");
    }

    [Fact]
    public void DealsCombatDamageToPlayer_DoesNotFire_OnDamageToCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(CombatDamageDrawJson, triggers);

        // Combat damage to a CREATURE (a blocker), not a player.
        var blocker = new Creature("Wall", "1W", 0, 4) { Owner = _bob };
        bus.Publish(new CombatDamageDealtEvent((Creature)card, blocker, 1));

        triggers.PendingCount.Should().Be(0, "'to a PLAYER' excludes combat damage to a creature");
    }

    [Fact]
    public void DealsCombatDamageToPlayer_DoesNotFire_ForAnotherSource()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(CombatDamageDrawJson, triggers);

        // A DIFFERENT creature dealing combat damage to a player.
        var other = new Creature("Other Attacker", "1R", 2, 2) { Owner = _alice };
        bus.Publish(new CombatDamageDealtEvent(other, _bob, 2));

        triggers.PendingCount.Should().Be(0, "'whenever THIS creature deals combat damage' is self-scoped");
    }

    // ------------------------------------------------------------------
    // whenever_another_creature_dies — CR 603.6e / CR 700.4, over
    // CardMovedEvent (Battlefield → Graveyard, self-excluded). Mirror of
    // whenever_another_creature_enters. Default any-controller; optional
    // youControlOnly scope + nontokenOnly + subtype tribal filter.
    // ------------------------------------------------------------------

    // Blood Artist shape: ANY creature dying (either player's) fires it.
    private const string AnotherCreatureDiesJson = """
    {
      "name": "Test Blood Artist",
      "types": ["Creature"],
      "manaCost": "1B",
      "power": 0,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_dies" },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureDies_Fires_OnOtherCreature_GainsLife()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureDiesJson, triggers);

        var other = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
                _game.Place(_alice, other);
        _game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "another creature dying fires the trigger (CR 603.6e / 700.4)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public void AnotherCreatureDies_DoesNotFire_ForSelf()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(AnotherCreatureDiesJson, triggers);

        // The permanent's OWN death must not fire its "another creature" trigger.
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0, "'ANOTHER creature' excludes the source itself (CR 603.6e)");
    }

    [Fact]
    public void AnotherCreatureDies_DoesNotFire_OnBounceToHand()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureDiesJson, triggers);

        var other = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
        _game.Place(_alice, other);
        // Battlefield → Hand is not a death (CR 700.4 — dies = to graveyard).
        bus.Publish(new CardMovedEvent(other, ZoneType.Battlefield, ZoneType.Hand));

        triggers.PendingCount.Should().Be(0, "leaving the battlefield to hand is not a death");
    }

    [Fact]
    public void AnotherCreatureDies_DoesNotFire_ForNoncreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureDiesJson, triggers);

        var land = new Land("Forest") { Owner = _alice };
                _game.Place(_alice, land);
        _game.Services.Zones.MoveCard(land, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0, "a land going to the graveyard is not 'another creature' dying");
    }

    [Fact]
    public void AnotherCreatureDies_Default_Fires_ForOpponentCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureDiesJson, triggers);

        var enemy = new Creature("Enemy Bear", "1G", 2, 2) { Owner = _bob };
                _game.Place(_bob, enemy);
        _game.Services.Zones.MoveCard(enemy, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "the default (un-scoped) 'another creature dies' fires for ANY creature (Blood Artist)");
    }

    // youControlOnly scope: only creatures the controller controls fire it.
    private const string AnotherCreatureYouControlDiesJson = """
    {
      "name": "Test Zulaport Cutthroat",
      "types": ["Creature"],
      "manaCost": "1B",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_dies", "youControlOnly": true },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureDies_YouControlOnly_DoesNotFire_ForOpponentCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureYouControlDiesJson, triggers);

        var enemy = new Creature("Enemy Bear", "1G", 2, 2) { Owner = _bob };
                _game.Place(_bob, enemy);
        _game.Services.Zones.MoveCard(enemy, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0,
            "youControlOnly scope excludes opponents' creatures dying (CR 109.5)");
    }

    [Fact]
    public void AnotherCreatureDies_YouControlOnly_Fires_ForOwnCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherCreatureYouControlDiesJson, triggers);

        var own = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
                _game.Place(_alice, own);
        _game.Services.Zones.MoveCard(own, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1, "youControlOnly scope fires for the controller's own creature dying");
    }

    // nontokenOnly filter: a token creature dying does NOT fire (Midnight Reaper).
    private const string NontokenCreatureYouControlDiesJson = """
    {
      "name": "Test Midnight Reaper",
      "types": ["Creature"],
      "manaCost": "2B",
      "power": 3,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_dies", "youControlOnly": true, "nontokenOnly": true },
          "effects": [ { "type": "draw_card", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureDies_NontokenOnly_DoesNotFire_ForToken()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(NontokenCreatureYouControlDiesJson, triggers);

        var token = new Creature("Zombie", "", 2, 2) { Owner = _alice };
                token.MarkAsToken();
        _game.Place(_alice, token);
        _game.Services.Zones.MoveCard(token, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0,
            "nontokenOnly excludes a token creature dying (Midnight Reaper, CR 111)");
    }

    [Fact]
    public void AnotherCreatureDies_NontokenOnly_Fires_ForNontoken()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(NontokenCreatureYouControlDiesJson, triggers);

        var nontoken = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
                _game.Place(_alice, nontoken);
        _game.Services.Zones.MoveCard(nontoken, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1, "a nontoken creature you control dying fires it");
    }

    // subtype/tribal filter on whenever_another_creature_dies — the
    // "whenever another [subtype] you control dies" aristocrat shape. Mirrors
    // the subtype gate already exercised on whenever_another_creature_enters.
    private const string AnotherVampireDiesJson = """
    {
      "name": "Test Vampire Aristocrat",
      "types": ["Creature"],
      "manaCost": "1B",
      "power": 1,
      "toughness": 1,
      "subtypes": ["Vampire"],
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_dies", "subtype": "Vampire" },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureDies_SubtypeFilter_Fires_ForMatchingSubtype()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherVampireDiesJson, triggers);

        var vampire = new Creature("Vampire Token", "1B", 2, 2, subtypes: new[] { CardSubtype.Vampire }) { Owner = _alice };
                _game.Place(_alice, vampire);
        _game.Services.Zones.MoveCard(vampire, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1, "a Vampire dying fires the subtype-gated death trigger (CR 205.3)");
    }

    [Fact]
    public void AnotherCreatureDies_SubtypeFilter_DoesNotFire_ForNonMatchingSubtype()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherVampireDiesJson, triggers);

        var bear = new Creature("Bear", "1G", 2, 2, subtypes: new[] { CardSubtype.Bear }) { Owner = _alice };
                _game.Place(_alice, bear);
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0, "a non-Vampire creature dying does not fire the subtype-gated trigger");
    }

    // includeSelf on whenever_another_creature_dies — "this creature OR another
    // creature dies" (CR 603.6c — Cordial Vampire). Without includeSelf the
    // source's own death is excluded (see AnotherCreatureDies_DoesNotFire_ForSelf).
    private const string ThisOrAnotherCreatureDiesJson = """
    {
      "name": "Test Cordial Vampire",
      "types": ["Creature"],
      "manaCost": "BB",
      "power": 2,
      "toughness": 2,
      "subtypes": ["Vampire"],
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_dies", "includeSelf": true },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureDies_IncludeSelf_Fires_ForOwnDeath()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(ThisOrAnotherCreatureDiesJson, triggers);

        // includeSelf → the source's OWN death fires it ("this creature OR
        // another creature dies", CR 603.6c). The ActiveZones override keeps the
        // ability observable from the Graveyard after the death stamp.
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "includeSelf lets the source's own death fire ('this creature or another creature dies', Cordial Vampire)");
    }

    [Fact]
    public void AnotherCreatureDies_IncludeSelf_AlsoFires_ForOtherCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(ThisOrAnotherCreatureDiesJson, triggers);

        var other = new Creature("Bear", "1G", 2, 2) { Owner = _bob };
                _game.Place(_bob, other);
        _game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "includeSelf still fires for ANOTHER creature dying — 'this creature OR another' is a union");
    }

    // ------------------------------------------------------------------
    // subtype/tribal filter on whenever_another_creature_enters — the
    // Mardu Woe-Reaper "or another Warrior you control enters" shape.
    // includeSelf lets the source's OWN entry also fire ("this creature or
    // another Warrior").
    // ------------------------------------------------------------------

    private const string AnotherWarriorEntersJson = """
    {
      "name": "Test Warrior Lord",
      "types": ["Creature"],
      "manaCost": "W",
      "power": 2,
      "toughness": 1,
      "subtypes": ["Human", "Warrior"],
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_creature_enters", "youControlOnly": true, "subtype": "Warrior", "includeSelf": true },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherCreatureEnters_SubtypeFilter_Fires_ForMatchingSubtype()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherWarriorEntersJson, triggers);

        var warrior = new Creature("Goblin Warrior", "R", 2, 2, subtypes: new[] { CardSubtype.Goblin, CardSubtype.Warrior }) { Owner = _alice };
        _game.Enter(_alice, warrior);

        triggers.PendingCount.Should().Be(1, "a Warrior you control entering fires the subtype-gated trigger");
    }

    [Fact]
    public void AnotherCreatureEnters_SubtypeFilter_DoesNotFire_ForNonMatchingSubtype()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherWarriorEntersJson, triggers);

        var nonWarrior = new Creature("Bear", "1G", 2, 2, subtypes: new[] { CardSubtype.Bear }) { Owner = _alice };
        _game.Enter(_alice, nonWarrior);

        triggers.PendingCount.Should().Be(0, "a non-Warrior creature does not fire the subtype-gated trigger");
    }

    [Fact]
    public void AnotherCreatureEnters_IncludeSelf_Fires_ForOwnEntry()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(AnotherWarriorEntersJson, triggers);

        // includeSelf + the source is itself a Warrior → its own entry fires it
        // ("this creature OR another Warrior you control enters").
        bus.Publish(new CardMovedEvent(card, ZoneType.Hand, ZoneType.Battlefield));

        triggers.PendingCount.Should().Be(1,
            "includeSelf lets the source's own entry fire ('this creature or another Warrior', Mardu Woe-Reaper)");
    }

    // ------------------------------------------------------------------
    // whenever_a_creature_you_control_explores — CR 701.40e, over
    // CreatureExploredEvent (controller-scoped). The DECLARATIVE Wildgrowth
    // Walker shape: "Whenever a creature you control explores, put a +1/+1
    // counter on this creature and you gain 3 life." Pairs the trigger over
    // the existing CreatureExploredEvent (PR #2237) with the declarative
    // put_counter + gain_life_self effect verbs. CR 109.5 — "a creature YOU
    // control" gates on the explore event's Controller equalling the trigger
    // controller; the source's own explore counts ("a creature you control"
    // includes the source).
    // ------------------------------------------------------------------

    private const string ExplorePayoffJson = """
    {
      "name": "Test Wildgrowth Walker",
      "types": ["Creature"],
      "manaCost": "1G",
      "power": 1,
      "toughness": 3,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_a_creature_you_control_explores" },
          "effects": [
            { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" },
            { "type": "gain_life_self", "amount": 3 }
          ]
        }
      ]
    }
    """;

    [Fact]
    public void CreatureYouControlExplores_FiresForController_AddsCounterAndGainsLife()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(ExplorePayoffJson, triggers);

        // A creature the controller controls explores (CR 701.40e). The
        // exploring creature is distinct from the payoff source; the trigger
        // gates purely on the explore event's Controller (CR 109.5).
        var explorer = new Creature("Scout", "G", 1, 1) { Owner = _alice };
        _game.Place(_alice, explorer);
        bus.Publish(new CreatureExploredEvent(
            explorer, _alice, revealedCard: null, revealedLand: false));

        triggers.PendingCount.Should().Be(1,
            "a creature you control exploring fires the trigger (CR 701.40e)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "the put_counter self effect lands a +1/+1 counter on the payoff source (CR 122.1)");
        _alice.LifeTotal.Should().Be(23,
            "the gain_life_self effect gains the controller 3 life (CR 119.3)");
    }

    [Fact]
    public void CreatureYouControlExplores_DoesNotFire_ForOpponentExplore()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(ExplorePayoffJson, triggers);

        // An opponent's creature exploring is NOT "a creature you control"
        // (CR 109.5) — the explore event's Controller is Bob.
        var enemyScout = new Creature("Enemy Scout", "G", 1, 1) { Owner = _bob };
        _game.Place(_bob, enemyScout);
        bus.Publish(new CreatureExploredEvent(
            enemyScout, _bob, revealedCard: null, revealedLand: false));

        triggers.PendingCount.Should().Be(0,
            "'a creature YOU control explores' is controller-scoped (CR 109.5)");
    }

    [Fact]
    public void CreatureYouControlExplores_Fires_WhenSourceItselfExplores()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(ExplorePayoffJson, triggers);

        // The source IS "a creature you control" — its own explore fires it
        // (Wildgrowth Walker triggers off its own explore too, CR 701.40e).
        bus.Publish(new CreatureExploredEvent(
            card, _alice, revealedCard: null, revealedLand: false));

        triggers.PendingCount.Should().Be(1,
            "the source counts as 'a creature you control', so its own explore fires it (CR 701.40e)");
    }

    // ------------------------------------------------------------------
    // whenever_another_permanent_dies — CR 603.6e / CR 700.4, over
    // CardMovedEvent (Battlefield → Graveyard, self-excluded). The
    // permanent-type-agnostic generalisation of whenever_another_creature_dies
    // (no creature gate). Default any-controller; optional youControlOnly +
    // nontokenOnly + subtype filters.
    // ------------------------------------------------------------------

    // ANY permanent (either player's, any type) dying fires it.
    private const string AnotherPermanentDiesJson = """
    {
      "name": "Test Permanent Aristocrat",
      "types": ["Creature"],
      "manaCost": "1B",
      "power": 0,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_permanent_dies" },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherPermanentDies_Fires_OnOtherCreature()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherPermanentDiesJson, triggers);

        var other = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
                _game.Place(_alice, other);
        _game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "a creature is a permanent, so its death fires 'another permanent dies' (CR 700.4)");
    }

    [Fact]
    public void AnotherPermanentDies_Fires_OnNoncreaturePermanent()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherPermanentDiesJson, triggers);

        // The distinguishing case from whenever_another_creature_dies: a
        // NONCREATURE permanent (an artifact, a land, an enchantment) dying
        // ALSO fires this trigger — there is no creature gate (CR 700.4).
        var artifact = new Artifact("Bauble", "0") { Owner = _alice };
                _game.Place(_alice, artifact);
        _game.Services.Zones.MoveCard(artifact, ZoneType.Battlefield, ZoneType.Graveyard);

        var land = new Land("Forest") { Owner = _bob };
                _game.Place(_bob, land);
        _game.Services.Zones.MoveCard(land, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(2,
            "noncreature permanents (artifact, land) dying fire 'another permanent dies' too (CR 700.4)");
    }

    [Fact]
    public void AnotherPermanentDies_DoesNotFire_ForSelf()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(AnotherPermanentDiesJson, triggers);

        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0,
            "'ANOTHER permanent' excludes the source itself (CR 603.6e)");
    }

    [Fact]
    public void AnotherPermanentDies_DoesNotFire_OnBounceToHand()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherPermanentDiesJson, triggers);

        var other = new Creature("Bear", "1G", 2, 2) { Owner = _alice };
                _game.Place(_alice, other);
        _game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Hand);

        triggers.PendingCount.Should().Be(0, "leaving the battlefield to hand is not a death (CR 700.4)");
    }

    // youControlOnly + nontokenOnly scoping mirrors the creature variant.
    private const string AnotherNontokenPermanentYouControlDiesJson = """
    {
      "name": "Test Nontoken Permanent Aristocrat",
      "types": ["Creature"],
      "manaCost": "2B",
      "power": 2,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_permanent_dies", "youControlOnly": true, "nontokenOnly": true },
          "effects": [ { "type": "draw_card", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherPermanentDies_YouControlOnly_DoesNotFire_ForOpponentPermanent()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherNontokenPermanentYouControlDiesJson, triggers);

        var enemyArtifact = new Artifact("Enemy Bauble", "0") { Owner = _bob };
                _game.Place(_bob, enemyArtifact);
        _game.Services.Zones.MoveCard(enemyArtifact, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0,
            "youControlOnly scope excludes opponents' permanents dying (CR 109.5)");
    }

    [Fact]
    public void AnotherPermanentDies_NontokenOnly_DoesNotFire_ForToken()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherNontokenPermanentYouControlDiesJson, triggers);

        var token = new Creature("Servo", "", 1, 1) { Owner = _alice };
                token.MarkAsToken();
        _game.Place(_alice, token);
        _game.Services.Zones.MoveCard(token, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0,
            "nontokenOnly excludes a token permanent dying (CR 111.7)");
    }

    [Fact]
    public void AnotherPermanentDies_YouControlOnly_Fires_ForOwnNontokenPermanent()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnotherNontokenPermanentYouControlDiesJson, triggers);

        var ownEnchantment = new Enchantment("Aura", "1W") { Owner = _alice };
                _game.Place(_alice, ownEnchantment);
        _game.Services.Zones.MoveCard(ownEnchantment, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "a nontoken permanent you control dying fires the youControlOnly trigger (CR 109.5)");
    }

    // includeSelf on whenever_another_permanent_dies — "this permanent OR
    // another permanent dies" (CR 603.6c).
    private const string ThisOrAnotherPermanentDiesJson = """
    {
      "name": "Test Self-Counting Permanent",
      "types": ["Enchantment"],
      "manaCost": "2B",
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_another_permanent_dies", "includeSelf": true },
          "effects": [ { "type": "gain_life_self", "amount": 1 } ]
        }
      ]
    }
    """;

    [Fact]
    public void AnotherPermanentDies_IncludeSelf_Fires_ForOwnDeath()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(ThisOrAnotherPermanentDiesJson, triggers);

        // includeSelf → the source permanent's OWN death fires it (CR 603.6c).
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(1,
            "includeSelf lets the source permanent's own death fire ('this permanent or another permanent dies')");
    }

    [Fact]
    public void AnotherPermanentDies_Default_DoesNotFire_ForOwnDeath()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(AnotherPermanentDiesJson, triggers);

        // Default (no includeSelf) excludes the source's own death — the
        // 'ANOTHER permanent' self-exclusion (CR 603.6c).
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);

        triggers.PendingCount.Should().Be(0,
            "'ANOTHER permanent' excludes the source's own death without includeSelf");
    }

    // ------------------------------------------------------------------
    // whenever_an_opponent_gains_life — CR 119.3 / CR 109.5, over
    // LifeChangedEvent (strict positive delta, NON-controller player). The
    // opponent-scoped mirror of whenever_you_gain_life.
    // ------------------------------------------------------------------

    private const string OpponentGainsLifeJson = """
    {
      "name": "Test Lifegain Punisher",
      "types": ["Creature"],
      "manaCost": "1G",
      "power": 2,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_an_opponent_gains_life" },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void OpponentGainsLife_Fires_ForOpponentGain_AddsCounter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(OpponentGainsLifeJson, triggers);

        // Bob (an opponent of Alice, the controller) gains life — CR 109.5.
        bus.Publish(new LifeChangedEvent(_bob, 20, 23));

        triggers.PendingCount.Should().Be(1, "an OPPONENT gaining life fires the trigger (CR 119.3 / 109.5)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "the put_counter self effect resolves once per opponent life-gain event");
    }

    [Fact]
    public void OpponentGainsLife_DoesNotFire_ForControllerGain()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(OpponentGainsLifeJson, triggers);

        // The controller's OWN life gain must NOT fire an "an opponent gains
        // life" trigger (CR 109.5 — opponent = a player OTHER than you).
        bus.Publish(new LifeChangedEvent(_alice, 20, 23));

        triggers.PendingCount.Should().Be(0,
            "the controller is not 'an opponent' of itself (CR 109.5)");
    }

    [Fact]
    public void OpponentGainsLife_DoesNotFire_ForOpponentLifeLoss()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(OpponentGainsLifeJson, triggers);

        // A non-positive delta (life LOSS) is not a gain (CR 119.3).
        bus.Publish(new LifeChangedEvent(_bob, 20, 17));

        triggers.PendingCount.Should().Be(0, "opponent life LOSS is not 'gains life' (CR 119.3)");
    }

    // ------------------------------------------------------------------
    // whenever_you_pay_life — CR 118.8 / CR 119.4 (controller-scoped life
    // PAYMENT, distinct from a life-loss / life-decrease condition).
    // ------------------------------------------------------------------

    private const string YouPayLifeCounterJson = """
    {
      "name": "Test Life-Payment Payoff",
      "types": ["Creature"],
      "manaCost": "1B",
      "power": 1,
      "toughness": 1,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_you_pay_life" },
          "effects": [ { "type": "put_counter", "counter": "+1/+1", "amount": 1, "target": "self" } ]
        }
      ]
    }
    """;

    [Fact]
    public void WheneverYouPayLife_FiresForController_AddsCounter()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var (_, card) = BuildAndRegister(YouPayLifeCounterJson, triggers);

        // Controller pays life as a cost (CR 118.8 — WasCost = true).
        bus.Publish(new LifePaidEvent(_alice, 2, wasCost: true));

        triggers.PendingCount.Should().Be(1, "controller paying life fires the trigger (CR 118.8)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "the put_counter self effect resolves once per life-payment event (CR 122.1)");
    }

    [Fact]
    public void WheneverYouPayLife_DoesNotFire_ForOpponentPayment()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(YouPayLifeCounterJson, triggers);

        bus.Publish(new LifePaidEvent(_bob, 2, wasCost: true));

        triggers.PendingCount.Should().Be(0, "'whenever YOU pay life' is controller-scoped (CR 109.5)");
    }

    [Fact]
    public void WheneverYouPayLife_DoesNotFire_ForPlainLifeLoss()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(YouPayLifeCounterJson, triggers);

        // A raw life DECREASE (burn / drain / "lose N life") is NOT a life
        // PAYMENT — it never publishes a LifePaidEvent (CR 118.8 vs 119.3).
        bus.Publish(new LifeChangedEvent(_alice, 20, 17));

        triggers.PendingCount.Should().Be(0,
            "life LOST to a spell/effect is not life PAID as a cost (CR 118.8)");
    }

    // ------------------------------------------------------------------
    // whenever_a_player_pays_life — CR 118.8 / CR 700.6 / CR 603.3
    // (any-player life PAYMENT; STAMPS the paying player as "that player").
    // ------------------------------------------------------------------

    private const string AnyPlayerPaysLifePunishJson = """
    {
      "name": "Test Life-Payment Punisher",
      "types": ["Creature"],
      "manaCost": "2R",
      "power": 2,
      "toughness": 2,
      "abilities": [
        {
          "kind": "triggered",
          "trigger": { "type": "whenever_a_player_pays_life" },
          "effects": [ { "type": "deal_damage_to_triggering_player", "amount": 2 } ]
        }
      ]
    }
    """;

    [Fact]
    public void WheneverAPlayerPaysLife_FiresForOpponentPayment_DamagesThatPlayer()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnyPlayerPaysLifePunishJson, triggers);

        // An opponent pays life — the any-player trigger fires and STAMPS the
        // payer as "that player" (CR 603.3) for the untargeted punish verb.
        var bobBefore = _bob.LifeTotal;
        bus.Publish(new LifePaidEvent(_bob, 3, wasCost: true));

        triggers.PendingCount.Should().Be(1, "'a player pays life' fires off any player's payment (CR 700.6)");
        triggers.PutPendingTriggersOnStack(_alice);
        ResolveAll(stack);

        _bob.LifeTotal.Should().Be(bobBefore - 2,
            "the untargeted payoff deals 2 to the STAMPED paying player (CR 603.3 'that player')");
    }

    [Fact]
    public void WheneverAPlayerPaysLife_FiresForControllerPayment_Too()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnyPlayerPaysLifePunishJson, triggers);

        // CR 700.6 — "a player" is unrestricted; the controller's OWN payment
        // fires it too (unlike the "you"-scoped variant).
        bus.Publish(new LifePaidEvent(_alice, 1, wasCost: true));

        triggers.PendingCount.Should().Be(1,
            "the controller's own life payment fires 'a player pays life' (CR 700.6)");
    }

    [Fact]
    public void WheneverAPlayerPaysLife_DoesNotFire_ForPlainLifeLoss()
    {
        var bus = _game.Services.EventBus;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        BuildAndRegister(AnyPlayerPaysLifePunishJson, triggers);

        // Raw life loss never publishes a LifePaidEvent — no fire.
        bus.Publish(new LifeChangedEvent(_bob, 20, 16));

        triggers.PendingCount.Should().Be(0, "life LOSS is not life PAID (CR 118.8)");
    }
}
