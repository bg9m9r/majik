using System.Threading.Tasks;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="BrainGorgersFactory"/>.
///
/// Brain Gorgers (Future Sight, {3}{B}). Creature — Zombie 4/2. Oracle text
/// (verified against Scryfall):
///   "When you cast this spell, any player may sacrifice a creature of their
///    choice. If a player does, counter Brain Gorgers.
///    Madness {1}{B}"
///
/// Madness is intrinsic (MadnessCatalog + the Fx.DiscardCard funnel) and is NOT
/// covered here. These tests cover ONLY the unique non-madness body: the
/// cast-trigger self-counter (CR 603.2 / 603.3a "When you cast this spell").
///
/// Coverage:
/// - Identity (name, Creature, Zombie subtype, {3}{B}, black, 4/2).
/// - Structural cast trigger: a single TriggeredAbility over
///   <see cref="SpellCastEvent"/> gated to this card, functioning on the Stack.
/// - Resolve, a player chooses to sacrifice a creature → that creature dies AND
///   Brain Gorgers is countered (removed from the stack to its owner's
///   graveyard, CR 701.5a).
/// - Resolve, no player sacrifices → Brain Gorgers is NOT countered (stays on
///   the stack to resolve as a creature).
/// </summary>
[Trait("Color", "B")]
public class BrainGorgersFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Creature MakeCreature(Player owner, string name = "Grizzly Bears")
    {
        var c = new Creature(name, "{1}{G}", 2, 2);
        c.SetOwner(owner);
        c.SetController(owner);
        _game.Place(owner, c);
        return c;
    }

    private static GameContext Game(Player self, Majik.Core.Stack.Stack stack, params Player[] all)
        => new(self, all, activePlayer: all[0], turnNumber: 1, currentPhase: null, stack: stack);

    // ── Identity ──────────────────────────────────────────────────────────

    [Fact]
    public void BrainGorgers_Identity()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Brain Gorgers");

        c.Name.Should().Be("Brain Gorgers");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Zombie).Should().BeTrue();
        c.ManaCost.Should().Be("{3}{B}");
        c.ManaCostValue.TotalValue.Should().Be(4);
        c.BasePower.Should().Be(4);
        c.BaseToughness.Should().Be(2);
        CardColors.GetColors(c).Should().Contain(ManaColor.Black);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    // ── Cast trigger — structural ─────────────────────────────────────────

    [Fact]
    public void BrainGorgers_HasStructuralCastTrigger()
    {
        var card = (Creature)_game.Game.CreateCard(_alice, "Brain Gorgers");

        var triggers = card.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Should().HaveCount(1, "Brain Gorgers prints one triggered ability — the cast trigger.");

        var trig = triggers[0];
        trig.Source.Should().BeSameAs(card);
        trig.Controller.Should().BeSameAs(_alice);
        trig.ActiveZones.Should().Contain(ZoneType.Stack,
            "a 'When you cast this spell' trigger functions while the spell is on the stack (CR 603.3a / 603.6e).");
        trig.Condition.Should().BeOfType<EventTriggerCondition<SpellCastEvent>>();
    }

    [Fact]
    public void CastTrigger_Condition_MatchesOnlyThisCardsSpellCastEvent()
    {
        var card = (Creature)_game.Game.CreateCard(_alice, "Brain Gorgers");
        var trigger = card.Abilities.OfType<TriggeredAbility>().Single();

        var other = new Creature("Other Zombie", "{B}", 1, 1, subtypes: new[] { CardSubtype.Zombie });
        other.SetOwner(_alice);
        var otherSpell = new Majik.Core.Spells.Spell(other, _alice);
        var selfSpell = new Majik.Core.Spells.Spell(card, _alice);

        var cond = (EventTriggerCondition<SpellCastEvent>)trigger.Condition;
        cond.Matches(new SpellCastEvent(selfSpell), trigger).Should().BeTrue();
        cond.Matches(new SpellCastEvent(otherSpell), trigger).Should().BeFalse();
    }

    // ── Resolve — a player sacrifices → counter ───────────────────────────

    [Fact]
    public async Task Resolve_PlayerSacrifices_CountersBrainGorgers()
    {
        var stack = _game.Services.Stack;
        var aliceCreature = MakeCreature(_alice);
        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueueYesNo(false);                                  // Alice declines the "may"

        var bobCreature = MakeCreature(_bob);
        var bobAgent = new ScriptedAgent();
        bobAgent.QueueYesNo(true);                                     // Bob accepts the "may"
        bobAgent.QueueFromBattlefield(c => c.Count > 0 ? c[0] : null); // … and picks his creature

        _game.SetAgent(_alice, aliceAgent);
        _game.SetAgent(_bob, bobAgent);

        var card = (Creature)_game.Game.CreateCard(_alice, "Brain Gorgers");
        var spell = new Majik.Core.Spells.Spell(card, _alice);
        stack.Push(spell);
        _game.Place(_alice, card, ZoneType.Stack);

        var trigger = card.Abilities.OfType<TriggeredAbility>().Single();
        var cond = (EventTriggerCondition<SpellCastEvent>)trigger.Condition;
        cond.Matches(new SpellCastEvent(spell), trigger).Should().BeTrue();

        var rc = ResolutionContext.For(
            _alice, AgentRegistry.Get(_alice), Game(_alice, stack, _alice, _bob), chosenTargets: null);
        foreach (var e in trigger.Effects) await e.ExecuteAsync(rc);

        bobCreature.Zone.Should().Be(ZoneType.Graveyard, "Bob sacrificed his creature.");
        aliceCreature.Zone.Should().Be(ZoneType.Battlefield, "Alice declined the 'may' — her creature is untouched.");
        stack.GetAll().Should().NotContain(spell, "Brain Gorgers is countered when a player sacrifices.");
        card.Zone.Should().Be(ZoneType.Graveyard,
            "a countered spell goes to its owner's graveyard (CR 701.5a).");
    }

    // ── Resolve — no player sacrifices → not countered ────────────────────

    [Fact]
    public async Task Resolve_NoPlayerSacrifices_DoesNotCounter()
    {
        var stack = _game.Services.Stack;
        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueueYesNo(false);
        var bobAgent = new ScriptedAgent();
        bobAgent.QueueYesNo(false);

        var aliceCreature = MakeCreature(_alice);
        var bobCreature = MakeCreature(_bob);

        _game.SetAgent(_alice, aliceAgent);
        _game.SetAgent(_bob, bobAgent);

        var card = (Creature)_game.Game.CreateCard(_alice, "Brain Gorgers");
        var spell = new Majik.Core.Spells.Spell(card, _alice);
        stack.Push(spell);
        _game.Place(_alice, card, ZoneType.Stack);

        var trigger = card.Abilities.OfType<TriggeredAbility>().Single();

        var rc = ResolutionContext.For(
            _alice, AgentRegistry.Get(_alice), Game(_alice, stack, _alice, _bob), chosenTargets: null);
        foreach (var e in trigger.Effects) await e.ExecuteAsync(rc);

        aliceCreature.Zone.Should().Be(ZoneType.Battlefield, "no player chose to sacrifice.");
        bobCreature.Zone.Should().Be(ZoneType.Battlefield, "no player chose to sacrifice.");
        stack.GetAll().Should().Contain(spell, "Brain Gorgers is not countered when nobody sacrifices.");
    }
}
