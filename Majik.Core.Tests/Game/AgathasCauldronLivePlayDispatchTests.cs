using FluentAssertions;
using Majik.Core.Abilities;

using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;

using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 602.2b — regression for the live-match Agatha's Soul Cauldron no-op.
///
/// Driving the Cauldron's "{T}: Exile target card from a graveyard. When a
/// creature card is exiled this way, put a +1/+1 counter on target creature
/// you control" through the REAL TurnDriver dispatch path (RunTurnAsync →
/// DispatchActivate → ActivationPipeline → resolution) must place the +1/+1
/// counter on the chosen recipient and imprint the exiled creature.
///
/// The bug: TurnDriver.DispatchActivate flattened all per-request target
/// choices into a single flat <c>targets</c> list and never built the
/// per-request <c>ChosenTargets</c> grouping nor called
/// <see cref="ActivatedAbility.SetChosenTargets"/>. Agatha's effect closure
/// reads <c>tapAbility.ChosenTargets</c> and bails when it is empty, so the
/// whole ability resolved as a no-op (no counter → no granted abilities).
/// </summary>
public class AgathasCauldronLivePlayDispatchTests
{

    [Fact]
    public async Task ActivatingCauldronTap_PlacesCounterAndImprints_ThroughLiveDispatch()
    {
        // Minimal libraries so the draw step works.
        var library = Enumerable.Repeat("Mountain", 5).ToArray();
        var game = new TestGame(alice: new(Deck: library), bob: new(Deck: library));
        var alice = game.Alice;
        var bob = game.Bob;

        // A creature card sits in Alice's graveyard — the exile + imprint target.
        var deadCreature = new Creature("Dead Bear", "1G", 2, 2);
        game.Place(alice, deadCreature, ZoneType.Graveyard);

        // The recipient creature Alice controls (gets the +1/+1 counter).
        var recipient = new Creature("Counter Bear", "1G", 2, 2);
        game.Place(alice, recipient);
        recipient.ClearSummoningSickness();

        // The Cauldron itself, in play and untapped.
        var cauldron = (Artifact)game.Place(alice, "Agatha's Soul Cauldron");
        var tapAbility = cauldron.Abilities.OfType<ActivatedAbility>().Single();

        var aliceAgent = new ScriptedAgent();
        // Propose activating the Cauldron's {T} ability.
        aliceAgent.QueuePriority(new PriorityAction.ActivateAbility(tapAbility, System.Array.Empty<object>()));
        // The {T} ability's target: the graveyard card to exile. Then the
        // reflexive trigger's (CR 603.12): the counter recipient.
        aliceAgent.QueueTargets(new object[] { deadCreature });
        aliceAgent.QueueTargets(new object[] { recipient });

        // Alice declares no attackers (the recipient stays back to keep the
        // turn moving without combat side-effects).
        aliceAgent.QueueAttackers(new CombatPlan(
            System.Array.Empty<Majik.Core.Players.Agents.AttackerDeclaration>()));

        var bobAgent = new ScriptedAgent();
        for (var i = 0; i < 200; i++)
        {
            aliceAgent.QueuePriority(PriorityAction.Pass);
            bobAgent.QueuePriority(PriorityAction.Pass);
        }

        game.SetAgent(alice, aliceAgent);
        game.SetAgent(bob, bobAgent);

        await game.RunTurnAsync(alice);

        deadCreature.Zone.Should().Be(ZoneType.Exile,
            "the chosen graveyard creature is exiled by the resolving ability");
        cauldron.ImprintedCards.Should().Contain(deadCreature,
            "an exiled creature card is imprinted on the Cauldron (CR 702.49)");
        recipient.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "the reflexive trigger's chosen target gains the +1/+1 counter");
    }
}
