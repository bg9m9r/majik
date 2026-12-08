using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

/// <summary>
/// CR 117.3c — a player who casts/activates may opt to hold priority.
/// Phase 15 wires the flag through <see cref="PriorityAction"/> sub-records
/// and <see cref="PriorityLoop"/> honors it without reissuing priority to
/// the opponent in between.
/// </summary>
public class HoldPriorityTests
{

    [Fact]
    public async Task ActorHolds_PlayLand_TwiceInOneSlot_AllowedViaChainedActions()
    {
        // Land drop tracker max=2 to allow consecutive plays.
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        game.Services.LandDrops.SetMaxLandDropsThisTurn(alice, 2);

        var l1 = game.Place(alice, "Mountain", ZoneType.Hand);
        var l2 = game.Place(alice, "Mountain", ZoneType.Hand);

        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueuePriority(new PriorityAction.PlayLand(l1, HoldPriority: true));
        aliceAgent.QueuePriority(new PriorityAction.PlayLand(l2)); // no hold this time
        aliceAgent.QueuePriority(PriorityAction.Pass);
        var bobAgent = new ScriptedAgent();
        bobAgent.QueuePriority(PriorityAction.Pass);
        bobAgent.QueuePriority(PriorityAction.Pass);

        game.SetAgent(alice, aliceAgent);
        game.SetAgent(bob, bobAgent);

        await game.ResolveAsync();

        l1.Zone.Should().Be(ZoneType.Battlefield);
        l2.Zone.Should().Be(ZoneType.Battlefield);
    }
}
