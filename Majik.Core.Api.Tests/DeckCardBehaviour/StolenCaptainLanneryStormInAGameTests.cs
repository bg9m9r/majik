using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5274 — the Oracle binder builds the attack trigger of a card that has no
/// factory ("Whenever ~ attacks, create a Treasure token", Captain Lannery
/// Storm) for the player the card was built for. "You" is the controller of the
/// ability as it resolves (CR 109.5, 603.3a): Bob takes Alice's Captain with
/// Sower of Temptation, attacks with it (it has haste), and the Treasure is
/// Bob's. The class is every ability
/// (<c>GrantedAbilityPlayerCaptureGuardTests</c>); the binders' other lines are
/// <c>BindersActForTheResolvingControllerTests</c>.
/// </summary>
public sealed class StolenCaptainLanneryStormInAGameTests
{
    private static readonly string[] FourIslands = ["Island", "Island", "Island", "Island"];

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    [Fact]
    public async Task ThePirateTreasure_OfAStolenCaptain_IsTheThiefs()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Captain Lannery Storm"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var captain = t.In(t.Alice, ZoneType.Battlefield, "Captain Lannery Storm");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        t.BobAttacks.Add((captain.InstanceId, () => t.Alice.Id));
        var cast = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(captain.InstanceId);
            return LiveTable.Cast(sower);
        }

        await t.RunAsync(_ => null, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        captain.Controller.Should().BeSameAs(t.Bob);
        t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Treasure").Should().ContainSingle("the thief's attack trigger makes the thief's token");
        t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Treasure").Should().BeEmpty();
    }
}
