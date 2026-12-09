using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5204 — an ability a permanent was granted is that permanent's: "you" in it
/// is the player who controls the permanent now (CR 109.5, 113.8), and a
/// triggered one is controlled by the player who controlled it as it triggered
/// (CR 603.3a), or as it left the battlefield (CR 603.10a). Never the player
/// who controlled it when it got the ability. The control change here is Sower
/// of Temptation's, which lasts while Sower is on the battlefield. The class is
/// every grant (<c>GrantedAbilityPlayerCaptureGuardTests</c>).
/// </summary>
public sealed class GrantedAbilitiesFollowControlInAGameTests
{
    private static readonly string[] FourIslands = ["Island", "Island", "Island", "Island"];

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>Kataki: "All artifacts have 'At the beginning of your upkeep,
    /// sacrifice this artifact unless you pay {1}.'" Bob takes Alice's
    /// Ornithopter on turn 2; from then on the tax is Bob's.</summary>
    [Fact]
    public async Task KatakisTax_OnAStolenArtifact_IsTheThiefsUpkeepAndTheThiefsCost()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kataki, War's Wage", "Ornithopter", "Wastes"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var firings = new List<(string Upkeep, string Controller)>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (e.TriggeringEvent is StepStartedEvent step && ReferenceEquals(e.Ability.Source, thopter))
                firings.Add((step.Player!.Name, e.Ability.Controller.Name));
        });
        var cast = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(thopter.InstanceId);
            return LiveTable.Cast(sower);
        }

        // Alice, Bob (Sower), Alice, Bob.
        await t.RunAsync(_ => null, Bob, maxTurns: 4);

        t.Problems.Should().BeEmpty();
        thopter.Controller.Should().BeSameAs(t.Bob);
        firings.Should().Equal(("Alice", "Alice"), ("Bob", "Bob"));
        thopter.Zone.Should().Be(ZoneType.Battlefield, "each controller paid {1} on their own upkeep");
    }

    /// <summary>A leaves-the-battlefield ability looks back (CR 603.10a): it is
    /// the controller's as the permanent left, not the player it was made for.
    /// Bob takes Alice's creature and it dies. The printed ability stands for a
    /// granted one: the same object reads the move (a granted one, with Bob in
    /// control, is <c>GrantedLeavesTheBattlefieldTriggersInAGameTests</c>).</summary>
    [Fact]
    public async Task ADiesTrigger_OfAStolenCreature_IsTheThiefs()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Doomed Traveler", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var dies = new List<string>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, traveler)) dies.Add(e.Ability.Controller.Name);
        });
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(traveler.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(traveler.Controller, t.Bob)) return null;
            bolted = true;
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        traveler.Zone.Should().Be(ZoneType.Graveyard);
        dies.Should().Equal("Bob");
    }
}
