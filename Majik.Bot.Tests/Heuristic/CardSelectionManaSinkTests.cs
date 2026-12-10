using FluentAssertions;
using Majik.Bot.Evaluation;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Xunit;
using Majik.Core.Zones;
using Majik.Core.Targeting;
using Kind = Majik.Bot.Heuristic.PrintedAbilityEffects.EffectKind;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #3981 review — an instant-speed activation with a mana cost and no target
/// whose printed effect is card selection in every instruction (Monumental
/// Henge) spends the mana the bot's spells and held-up answers need. It is
/// taken only at the opponent's end step (CR 513): taken in its own turn, it
/// tapped Azorius Control out of Counterspell. The kind of each instruction is
/// read from the Oracle text, so an ability with any other instruction (Relic
/// of Progenitus's "Exile all graveyards") is scored on its effect and can
/// answer something on the stack.
/// </summary>
public class CardSelectionManaSinkTests
{
    private static GameContext At(BotTestScenario s, StepStateType step, bool ourTurn) =>
        new(self: s.Self, allPlayers: new[] { s.Self, s.Opponent },
            activePlayer: ourTurn ? s.Self : s.Opponent, turnNumber: 5, currentPhase: step, stack: s.Stack,
            landPlayAvailable: false);

    private static ActivatedAbility Henge(BotTestScenario s)
    {
        var land = Majik.Core.CardData.Factories.MonumentalHengeFactory.Create(s.Self);
        s.Self.Game!.Place(s.Self, land, ZoneType.Battlefield);
        return land.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.OfType<ManaCostCost>().Any());
    }

    private static ActivatedAbility RelicSweep(BotTestScenario s)
    {
        var relic = Majik.Core.CardData.Factories.RelicOfProgenitusFactory.Create(s.Self);
        s.Self.Game!.Place(s.Self, relic, ZoneType.Battlefield);
        return relic.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.OfType<ManaCostCost>().Any());
    }

    [Theory]
    [InlineData("Look at the top five cards of your library. You may reveal a historic card from among them and put it into your hand. Put the rest on the bottom of your library in a random order.",
        new[] { Kind.CardSelection, Kind.CardSelection, Kind.CardSelection })]
    [InlineData("Exile all graveyards. Draw a card.", new[] { Kind.Other, Kind.CardSelection })]
    [InlineData("Scry 1.", new[] { Kind.CardSelection })]
    [InlineData("Draw a card, then discard a card.", new[] { Kind.Other })]
    [InlineData("Destroy target creature.", new[] { Kind.Other })]
    [InlineData("This land becomes a 3/3 creature until end of turn.", new[] { Kind.Other })]
    public void EachInstruction_HasAKind(string effect, Kind[] kinds) =>
        PrintedAbilityEffects.Kinds(effect).Should().Equal(kinds);

    [Fact]
    public void MonumentalHenge_IsACardSelectionManaSink() =>
        ActivatedAbilityPolicy.IsCardSelectionManaSink(Henge(new BotTestScenario())).Should().BeTrue();

    [Fact]
    public void RelicOfProgenitus_ExilesAllGraveyards_SoItIsNotASink() =>
        ActivatedAbilityPolicy.IsCardSelectionManaSink(RelicSweep(new BotTestScenario())).Should().BeFalse();

    [Theory]
    [InlineData(StepStateType.Upkeep, true)]
    [InlineData(StepStateType.Draw, true)]
    [InlineData(StepStateType.PreCombatMain, true)]
    [InlineData(StepStateType.PostCombatMain, true)]
    [InlineData(StepStateType.End, true)]
    [InlineData(StepStateType.PreCombatMain, false)]
    [InlineData(StepStateType.DeclareAttackers, false)]
    public void ItIsNotTaken_OutsideTheOpponentsEndStep(StepStateType step, bool ourTurn)
    {
        var s = new BotTestScenario();
        ActivatedAbilityPolicy.ProjectActivateDelta(Henge(s), At(s, step, ourTurn), s.Self, ArchetypeWeights.AzoriusControl)
            .Should().BeLessThanOrEqualTo(0, "passing keeps the mana for spells and answers");
    }

    [Fact]
    public void ItIsTaken_AtTheOpponentsEndStep()
    {
        var s = new BotTestScenario();
        ActivatedAbilityPolicy.ProjectActivateDelta(Henge(s), At(s, StepStateType.End, ourTurn: false), s.Self, ArchetypeWeights.AzoriusControl)
            .Should().BeGreaterThan(0);
    }

    /// <summary>Azorius Control with four lands, Henge and Counterspell in
    /// hand: it passes its own main phase and end step holding Counterspell
    /// mana, and activates Henge at the opponent's end step.</summary>
    [Theory]
    [InlineData(StepStateType.PreCombatMain, true, false)]
    [InlineData(StepStateType.End, true, false)]
    [InlineData(StepStateType.PreCombatMain, false, false)]
    [InlineData(StepStateType.End, false, true)]
    public void WithCounterspellInHand_HengeWaitsForTheOpponentsEndStep(StepStateType step, bool ourTurn, bool activates)
    {
        var s = new BotTestScenario();
        for (var i = 0; i < 2; i++) s.AddLandToBattlefield(s.Self, $"Plains{i}");
        for (var i = 0; i < 2; i++) s.AddLandToBattlefield(s.Self, $"Island{i}");
        var henge = Henge(s);
        s.AddCardToHand(s.Self, Majik.Core.CardData.Factories.CounterspellFactory.Create(s.Self));

        // Counterspell's "target spell" (CR 601.2c): the stack is empty.
        var counterspell = new Majik.Core.Game.SpellDefinition(
            Array.Empty<string>(), false,
            new[] { TargetRequest.For(TargetSpec.Matching("target spell",
                static view => view.AsViewer.Stack.GetAll().Cast<object>().ToList())) },
            _ => Array.Empty<IEffect>());
        var action = new PriorityPolicy(ArchetypeWeights.AzoriusControl).Pick(
            new GameContext(s.Self, new[] { s.Self, s.Opponent }, ourTurn ? s.Self : s.Opponent, 5, step, s.Stack, false)
            {
                SpellDefinitions = (_, _) => counterspell,
            }, s.Self);

        if (activates)
            action.Should().BeOfType<PriorityAction.ActivateAbility>().Which.Ability.Should().BeSameAs(henge);
        else
            action.Should().NotBeOfType<PriorityAction.ActivateAbility>("Counterspell mana stays up");
    }

    /// <summary>Relic of Progenitus's sweep is scored on its effect, so it is
    /// available with the opponent's spell on the stack, in the opponent's
    /// main phase, where a sink would wait.</summary>
    [Fact]
    public void RelicOfProgenitus_IsScoredOnItsEffect_InTheOpponentsTurn()
    {
        var s = new BotTestScenario();
        s.AddLandToBattlefield(s.Self, "Wastes");
        var sweep = RelicSweep(s);
        ActivatedAbilityPolicy.ProjectActivateDelta(sweep, At(s, StepStateType.PreCombatMain, ourTurn: false), s.Self, ArchetypeWeights.AzoriusControl)
            .Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("Destroy target creature")]
    [InlineData("This land becomes a 3/3 creature until end of turn")]
    public void AnActivationOnACardWithoutOracleText_IsNotASink(string effect)
    {
        var s = new BotTestScenario();
        var src = s.AddLandToBattlefield(s.Self, "Source");
        var ability = new ActivatedAbility(src, s.Self,
            costs: new ICost[] { new ManaCostCost("{2}") },
            effects: new IEffect[] { new Effect(effect, () => { }) });
        ActivatedAbilityPolicy.IsCardSelectionManaSink(ability).Should().BeFalse();
    }

    [Fact]
    public void AFreeDrawActivation_IsNotASink()
    {
        var s = new BotTestScenario();
        var src = s.AddLandToBattlefield(s.Self, "Source");
        var ability = new ActivatedAbility(src, s.Self,
            costs: new ICost[] { AdditionalCost.Tap(src) },
            effects: new IEffect[] { new Effect("Draw a card", () => { }) });
        ActivatedAbilityPolicy.IsCardSelectionManaSink(ability).Should().BeFalse();
    }
}
