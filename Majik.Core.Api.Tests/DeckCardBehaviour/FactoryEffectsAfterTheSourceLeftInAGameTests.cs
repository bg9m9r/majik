using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5274 — a triggered ability a card factory builds reads "you" off the
/// ability as it resolves (CR 109.5, 603.3a). The controller of a permanent that
/// has left the battlefield is none (CR 400.7), and the factories this covers
/// fell back to the card's owner then, the wrong player when another player
/// controlled it (CR 603.10a). The mechanical rewrite of the factory sweep
/// (scripts/codemod, rewrite you-from-resolution) reads it off the resolution.
/// </summary>
public sealed class FactoryEffectsAfterTheSourceLeftInAGameTests
{
    private static readonly string[] SixMountains = ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain"];

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>Sanguine Syphoner: "Whenever this creature attacks, each opponent
    /// loses 1 life and you gain 1 life." Alice takes Bob's Syphoner with Zealous
    /// Conscripts, attacks with it and kills it in response to its trigger. The
    /// trigger resolves with the Syphoner in Bob's graveyard, and "you" is still
    /// Alice: Bob loses the life and Alice gains it, not the other way round.</summary>
    [Fact]
    public async Task AnAttackTrigger_OfAStolenCreatureThatLeftInResponse_StillGainsForTheThief()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts", "Lightning Bolt"], Battlefield: SixMountains),
            new Seat(Battlefield: ["Sanguine Syphoner"]));
        var conscripts = t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var syphoner = t.In(t.Bob, ZoneType.Battlefield, "Sanguine Syphoner");
        bool cast = false, bolted = false;
        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !HasPriority(p)) return null;
            if (!cast && t.IsMain && t.StackCount == 0)
            {
                cast = true;
                t.TargetOrder.Enqueue(syphoner.InstanceId);
                return LiveTable.Cast(conscripts);
            }
            // In combat, with the attack trigger alone on the stack and the Syphoner Alice's.
            if (cast && !bolted && !t.IsMain && t.StackCount == 1 && ReferenceEquals(syphoner.Controller, t.Alice))
            {
                bolted = true;
                t.TargetOrder.Enqueue(syphoner.InstanceId);
                return LiveTable.Cast(bolt);
            }
            return null;
        }
        t.Attack.Add(syphoner.InstanceId);
        var aliceLife = t.Alice.LifeTotal;
        var bobLife = t.Bob.LifeTotal;

        await t.RunAsync(Alice, _ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        bolted.Should().BeTrue("the attack trigger went on the stack and was answered");
        syphoner.Zone.Should().Be(ZoneType.Graveyard);
        (t.Alice.LifeTotal - aliceLife).Should().Be(1, "the thief gains the life: \"you\" is who controlled the ability, not the card's owner");
        (t.Bob.LifeTotal - bobLife).Should().Be(-1, "the owner is the opponent who loses it");
    }
}
