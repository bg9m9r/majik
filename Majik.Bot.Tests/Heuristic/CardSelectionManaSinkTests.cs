using FluentAssertions;
using Majik.Bot.Evaluation;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.StateMachine;
using Xunit;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #3981 review — an instant-speed activation with a mana cost that only finds
/// cards (Monumental Henge's "look at the top five") spends the mana the bot's
/// spells need. It is scored above passing only in an end step (CR 513), never
/// in the bot's upkeep or main phase, where it tapped Azorius Control out of
/// its spells every turn.
/// </summary>
public class CardSelectionManaSinkTests
{
    private static GameContext At(BotTestScenario s, StepStateType step, bool ourTurn) =>
        new(self: s.Self, allPlayers: new[] { s.Self, s.Opponent },
            activePlayer: ourTurn ? s.Self : s.Opponent, turnNumber: 5, currentPhase: step, stack: s.Stack);

    private static ActivatedAbility Henge(BotTestScenario s)
    {
        var land = Majik.Core.CardData.Factories.MonumentalHengeFactory.Create(s.Self);
        s.Self.Zones.Battlefield.AddCard(land);
        return land.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.OfType<ManaCostCost>().Any());
    }

    [Fact]
    public void MonumentalHenge_IsACardSelectionManaSink() =>
        ActivatedAbilityPolicy.IsCardSelectionManaSink(Henge(new BotTestScenario())).Should().BeTrue();

    [Theory]
    [InlineData(StepStateType.Upkeep, true)]
    [InlineData(StepStateType.Draw, true)]
    [InlineData(StepStateType.PreCombatMain, true)]
    [InlineData(StepStateType.PostCombatMain, true)]
    [InlineData(StepStateType.PreCombatMain, false)]
    [InlineData(StepStateType.DeclareAttackers, false)]
    public void ItIsNotTaken_OutsideAnEndStep(StepStateType step, bool ourTurn)
    {
        var s = new BotTestScenario();
        ActivatedAbilityPolicy.ProjectActivateDelta(Henge(s), At(s, step, ourTurn), s.Self, ArchetypeWeights.AzoriusControl)
            .Should().BeLessThanOrEqualTo(0, "passing keeps the mana for spells");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ItIsTaken_InAnEndStep(bool ourTurn)
    {
        var s = new BotTestScenario();
        ActivatedAbilityPolicy.ProjectActivateDelta(Henge(s), At(s, StepStateType.End, ourTurn), s.Self, ArchetypeWeights.AzoriusControl)
            .Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("Destroy target creature")]
    [InlineData("This land becomes a 3/3 creature until end of turn")]
    [InlineData("Create a 1/1 white Soldier creature token")]
    [InlineData("Target creature gets +2/+2 until end of turn")]
    public void AnActivationThatActsOnTheBoard_IsNotASink(string effect)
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
