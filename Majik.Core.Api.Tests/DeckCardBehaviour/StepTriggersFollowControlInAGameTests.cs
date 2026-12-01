using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4225 — "At the beginning of your upkeep" is the upkeep of the permanent's
/// current controller (CR 108.4, 110.2), and the trigger is controlled by the
/// player who controlled its source when it triggered (CR 603.3a), so "you"
/// in what it does is that player.
///
/// Bob takes Alice's Rotting Regisaur ("At the beginning of your upkeep,
/// discard a card.") with Sower of Temptation (a control change that lasts
/// while Sower is on the battlefield). From then on the Regisaur's trigger
/// fires on Bob's upkeep and Bob discards. On Alice's upkeep it does not
/// fire at all.
/// </summary>
public sealed class StepTriggersFollowControlInAGameTests
{
    private sealed record Firing(string ActivePlayer, string Controller);

    private static async Task<(LiveTable T, List<Firing> Firings, bool Stolen)> StealAndPlay(string card)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { card }),
            new Seat(Hand: new[] { "Sower of Temptation" }, Battlefield: new[] { "Island", "Island", "Island", "Island" }));
        var stolenCard = t.In(t.Alice, ZoneType.Battlefield, card);
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var firings = new List<Firing>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (e.TriggeringEvent is StepStartedEvent step && ReferenceEquals(e.Ability.Source, stolenCard))
                lock (firings) firings.Add(new Firing(step.Player!.Name, e.Ability.Controller.Name));
        });

        var cast = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0
                || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
            cast = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(stolenCard.InstanceId);
            return LiveTable.Cast(sower);
        }

        // Alice's turn 1, Bob's turn 2 (Sower takes the card), Alice's turn 3,
        // Bob's turn 4.
        await t.RunAsync(_ => null, Bob, maxTurns: 4);
        t.Problems.Should().BeEmpty();
        return (t, firings, ReferenceEquals(stolenCard.Controller, t.Bob));
    }

    // Yawgmoth (#3825) and Burn (#3827) both face control changes; the class
    // is every "your <step>" trigger (StepTriggerYouGuardTests).
    [Fact]
    public async Task StolenRegisaur_TriggersOnTheThiefsUpkeep_AndTheThiefDiscards()
    {
        var (t, firings, stolen) = await StealAndPlay("Rotting Regisaur");

        stolen.Should().BeTrue("Sower of Temptation took the Regisaur");
        firings.Should().Contain(new Firing("Bob", "Bob"),
            "on Bob's upkeep the Regisaur is his, and so is its trigger (CR 108.4, 603.3a)");
        firings.Where(f => f.ActivePlayer == "Alice").Should().HaveCountLessThanOrEqualTo(1,
            "only Alice's first upkeep, before Bob took it: after the steal her upkeep is not the controller's");
        firings.Should().OnlyContain(f => f.ActivePlayer == f.Controller);

        t.Bob.Zones.Graveyard.GetCards().Should().NotBeEmpty("Bob discards to his Regisaur's trigger");
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().NotContain("Wastes",
            "Alice never discards to the trigger of a Regisaur she does not control");
    }
}
