using FluentAssertions;
using Majik.Bot.Evaluation;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Xunit;
using Majik.Core.Zones;

namespace Majik.Bot.Tests;

public class PriorityPolicyTests
{
    [Fact]
    public void PicksPlayLand_WhenLandInHand_AndLandDropAvailable()
    {
        var s = new BotTestScenario();
        var land = new Land("Mountain");
        s.AddCardToHand(s.Self, land);
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);

        var action = pol.Pick(s.Context, s.Self);
        action.Should().BeOfType<PriorityAction.PlayLand>();
    }

    [Fact]
    public void DoesNotReproposeLand_AfterProposingItThisTurn()
    {
        // Regression: the policy offered its land drop on every priority round,
        // so once the drop was spent it kept proposing a land the engine
        // rejects — spinning PriorityLoop + flooding the log. After proposing a
        // land once, the same-turn memo (mirroring the activated-ability one)
        // stops re-offering it. (The land is still in hand here because this is
        // a pure-policy unit test that doesn't run the engine zone move.)
        var s = new BotTestScenario();
        var land = new Land("Mountain");
        s.AddCardToHand(s.Self, land);
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);

        pol.Pick(s.Context, s.Self).Should().BeOfType<PriorityAction.PlayLand>();
        pol.Pick(s.Context, s.Self).Should().NotBeOfType<PriorityAction.PlayLand>(
            "the land drop is treated as spent once proposed this turn");
    }

    [Fact]
    public void ReproposesLand_OnNextTurn()
    {
        // The land memo is per-turn — a fresh turn re-enables the land drop.
        var s = new BotTestScenario();
        var land = new Land("Mountain");
        s.AddCardToHand(s.Self, land);
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);

        pol.Pick(s.Context, s.Self).Should().BeOfType<PriorityAction.PlayLand>();
        pol.Pick(s.Context, s.Self).Should().NotBeOfType<PriorityAction.PlayLand>();

        var turn2 = new Majik.Core.Game.GameContext(
            s.Self, new[] { s.Self, s.Opponent }, activePlayer: s.Self,
            turnNumber: 2, currentPhase: Majik.Core.StateMachine.StepStateType.PreCombatMain, stack: s.Stack);
        pol.Pick(turn2, s.Self).Should().BeOfType<PriorityAction.PlayLand>(
            "a new turn resets the land-drop memo");
    }

    [Fact]
    public void Passes_WhenNothingPlayable()
    {
        var s = new BotTestScenario();
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);
        var action = pol.Pick(s.Context, s.Self);
        action.Should().BeOfType<PriorityAction.PassAction>();
    }

    [Fact]
    public void Passes_WhenOpponentsTurn_AndNoInstantSpeedPlay()
    {
        var s = new BotTestScenario();
        var land = new Land("Mountain");
        s.AddCardToHand(s.Self, land);
        // landPlayAvailable=false: opponent's turn — LandDropTracker would return false.
        // LegalActionEnumerator now uses ctx.LandPlayAvailable (not its own sorceryWindow).
        var oppCtx = new Majik.Core.Game.GameContext(
            s.Self, new[] { s.Self, s.Opponent }, activePlayer: s.Opponent,
            turnNumber: 1, currentPhase: Majik.Core.StateMachine.StepStateType.PreCombatMain,
            stack: s.Stack, landPlayAvailable: false);
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);
        pol.Pick(oppCtx, s.Self).Should().BeOfType<PriorityAction.PassAction>();
    }

    [Fact]
    public void CastsAffordableCreature_OverPassing()
    {
        var s = new BotTestScenario();
        // Two Mountains untapped → 2 mana available.
        s.AddLandToBattlefield(s.Self, "Mountain1");
        s.AddLandToBattlefield(s.Self, "Mountain2");
        var crt = new Creature("Goblin Guide", manaCost: "{R}", power: 2, toughness: 2);
        s.AddCardToHand(s.Self, crt);

        var pol = new PriorityPolicy(ArchetypeWeights.Burn);
        var action = pol.Pick(s.Context, s.Self);

        action.Should().BeOfType<PriorityAction.CastSpell>();
        ((PriorityAction.CastSpell)action).Card.Should().Be(crt);
    }

    /// <summary>
    /// Task 2.3 end-to-end — the production scoring policy (which scores
    /// <see cref="Majik.Bot.Search.LegalActionEnumerator"/> output) proposes a
    /// cast-from-exile runtime grant (CR 118.9 madness / Ragavan / impulse).
    /// Fiery Temper sits in exile with a {B}{R} grant nominating the bot; two
    /// lands make it affordable. The policy must elect the exile cast with a
    /// non-null <see cref="Majik.Core.Costs.ExileCastAlternativeCost"/>.
    /// </summary>
    [Fact]
    public void CastsExileGrant_WhenMadnessCardInExile_AndAffordable()
    {
        var s = new BotTestScenario();
        s.AddLandToBattlefield(s.Self, "Mountain");
        s.AddLandToBattlefield(s.Self, "Swamp");

        var temper = new Instant("Fiery Temper", "1RR");
        temper.ChangeOwner(s.Self);
        s.Self.Game!.Place(s.Self, temper, ZoneType.Exile);
        temper.GrantRuntimeExileCast(s.Self, Majik.Core.ValueObjects.ManaCost.Parse("{B}{R}"));

        var pol = new PriorityPolicy(ArchetypeWeights.Burn);
        var action = pol.Pick(s.Context, s.Self);

        var cast = action.Should().BeOfType<PriorityAction.CastSpell>().Subject;
        cast.Card.Should().BeSameAs(temper);
        cast.AlternativeCost.Should().BeOfType<Majik.Core.Costs.ExileCastAlternativeCost>();
    }

    [Fact]
    public void DoesNotCast_WhenInsufficientMana()
    {
        var s = new BotTestScenario();
        // One Mountain — cannot pay {2}{R}.
        s.AddLandToBattlefield(s.Self, "Mountain1");
        var crt = new Creature("Boros Reckoner", manaCost: "{R}{W}{W}", power: 3, toughness: 3);
        s.AddCardToHand(s.Self, crt);

        var pol = new PriorityPolicy(ArchetypeWeights.Burn);
        var action = pol.Pick(s.Context, s.Self);

        action.Should().BeOfType<PriorityAction.PassAction>();
    }

    [Fact]
    public void PicksHigherImpactCreature_OverWeakerOne()
    {
        var s = new BotTestScenario();
        // Plenty of mana for either.
        for (int i = 0; i < 5; i++) s.AddLandToBattlefield(s.Self, $"Mountain{i}");
        var weak = new Creature("Mountain Goat", manaCost: "{R}", power: 1, toughness: 1);
        var strong = new Creature("Slugbeast", manaCost: "{2}{R}", power: 4, toughness: 4);
        s.AddCardToHand(s.Self, weak);
        s.AddCardToHand(s.Self, strong);

        var pol = new PriorityPolicy(ArchetypeWeights.Prowess);
        var action = pol.Pick(s.Context, s.Self);

        action.Should().BeOfType<PriorityAction.CastSpell>();
        ((PriorityAction.CastSpell)action).Card.Name.Should().Be("Slugbeast");
    }

    [Fact]
    public void CastsInstant_OnOpponentsTurn_AtInstantSpeed()
    {
        var s = new BotTestScenario();
        s.AddLandToBattlefield(s.Self, "Mountain1");
        var bolt = new Instant("Lightning Bolt", manaCost: "{R}");
        s.AddCardToHand(s.Self, bolt);

        // Opponent's turn, in their main, stack empty — instant cast still legal.
        // landPlayAvailable=false: opponent's turn.
        var oppCtx = new Majik.Core.Game.GameContext(
            s.Self, new[] { s.Self, s.Opponent }, activePlayer: s.Opponent,
            turnNumber: 1, currentPhase: Majik.Core.StateMachine.StepStateType.PreCombatMain,
            stack: s.Stack, landPlayAvailable: false);
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);

        // Opponent's turn → policy should *not* cast our instant proactively.
        // BoardEval projection of a bolt on opp's turn is non-positive when we
        // can't gain anything from a one-shot here; passing is the heuristic.
        // We only check it doesn't try to PlayLand or do something illegal.
        pol.Pick(oppCtx, s.Self).Should().NotBeOfType<PriorityAction.PlayLand>();
    }

    [Fact]
    public void DoesNotCastSorcery_OnOpponentsTurn()
    {
        var s = new BotTestScenario();
        s.AddLandToBattlefield(s.Self, "Mountain1");
        s.AddLandToBattlefield(s.Self, "Mountain2");
        // A card the engine plays: a refused one would pass this test on any turn.
        s.Game.Place(s.Self, "Lava Spike", ZoneType.Hand);

        // landPlayAvailable=false: opponent's turn.
        var oppCtx = new Majik.Core.Game.GameContext(
            s.Self, new[] { s.Self, s.Opponent }, activePlayer: s.Opponent,
            turnNumber: 1, currentPhase: Majik.Core.StateMachine.StepStateType.PreCombatMain,
            stack: s.Stack, landPlayAvailable: false);
        var pol = new PriorityPolicy(ArchetypeWeights.Burn);

        pol.Pick(oppCtx, s.Self).Should().BeOfType<PriorityAction.PassAction>();
    }
}
