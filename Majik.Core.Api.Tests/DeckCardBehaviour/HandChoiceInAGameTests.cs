using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3795 — CR 701.20, 608.2d: "target opponent reveals their hand. You
/// [may] choose a ... card from it." The caster's seat is shown the whole
/// hand with the cards they may choose (a reveal prompt), and their pick is
/// the card acted on. Real games with deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class HandChoiceInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    [Fact]
    public async Task ThoughtKnotSeer_TheHandIsRevealed_AnIllegalPickIsRefused_AndTheChosenCardIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thought-Knot Seer"], Battlefield: Wastes(4)),
            new Seat(Hand: ["Mountain", "Lightning Bolt", "Shock"]));
        var seer = t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer");
        var mountain = t.In(t.Bob, ZoneType.Hand, "Mountain");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Bob, ZoneType.Hand, "Shock");
        t.PreferTargets.Add(t.Bob.Id);
        var revealedEvents = new List<Guid>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => { lock (revealedEvents) revealedEvents.Add(e.Card.InstanceId); });
        var refused = false;
        var revealedInState = false;
        t.RevealAnswer = p =>
        {
            if (p.PlayerId != t.Alice.Id || p.RevealView is null) return null;
            revealedInState = new[] { mountain, bolt, shock }.All(c => Majik.Core.Cards.HandReveals.IsVisibleTo(c, t.Alice));
            // A land is not a legal choice: the engine refuses it and the prompt stays open.
            var bad = t.Facade.SubmitAsync(new ChooseFromRevealedCommand(mountain.InstanceId) { PlayerId = t.Alice.Id });
            refused = bad.IsFaulted;
            return new ChooseFromRevealedCommand(shock.InstanceId);
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(seer)));

        refused.Should().BeTrue("a land is not among the cards Alice may choose");
        t.Problems.Should().BeEmpty();
        var reveal = t.Prompts.First(p => p.PlayerId == t.Alice.Id && p.RevealView is not null).RevealView!;
        reveal.Revealed.Select(c => c.InstanceId).Should().BeEquivalentTo(new[] { mountain.InstanceId, bolt.InstanceId, shock.InstanceId },
            "the whole hand is shown");
        reveal.EligibleInstanceIds.Should().BeEquivalentTo(new[] { bolt.InstanceId, shock.InstanceId });
        revealedEvents.Should().Contain([mountain.InstanceId, bolt.InstanceId, shock.InstanceId], "CR 701.20: the reveal is announced");
        revealedInState.Should().BeTrue("the hand is revealed in the state while Alice chooses");
        shock.Zone.Should().Be(ZoneType.Exile, "Alice chose Shock, not the first nonland card");
        bolt.Zone.Should().Be(ZoneType.Hand);
        mountain.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task KitesailFreebooter_ThePersonChoosesANoncreatureNonlandCard_AndItIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Kitesail Freebooter"], Battlefield: ["Swamp", "Swamp"]),
            new Seat(Hand: ["Island", "Grizzly Bears", "Lightning Bolt", "Mind Stone"]));
        var freebooter = t.In(t.Alice, ZoneType.Hand, "Kitesail Freebooter");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var stone = t.In(t.Bob, ZoneType.Hand, "Mind Stone");
        var bears = t.In(t.Bob, ZoneType.Hand, "Grizzly Bears");
        t.PreferTargets.Add(t.Bob.Id);
        t.RevealAnswer = p => p.PlayerId == t.Alice.Id && p.RevealView is not null ? new ChooseFromRevealedCommand(stone.InstanceId) : null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(freebooter)));

        t.Problems.Should().BeEmpty();
        var reveal = t.Prompts.First(p => p.PlayerId == t.Alice.Id && p.RevealView is not null).RevealView!;
        reveal.EligibleInstanceIds.Should().BeEquivalentTo(new[] { bolt.InstanceId, stone.InstanceId }, "not the creature, not the land");
        stone.Zone.Should().Be(ZoneType.Exile, "Alice chose Mind Stone");
        bolt.Zone.Should().Be(ZoneType.Hand);
        bears.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task SeverancePriest_YouMayChoose_ThePersonDeclines_AndNothingIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Severance Priest"], Battlefield: ["Plains", "Swamp", "Forest"]),
            new Seat(Hand: ["Island", "Lightning Bolt"]));
        var priest = t.In(t.Alice, ZoneType.Hand, "Severance Priest");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        t.RevealAnswer = p => p.PlayerId == t.Alice.Id && p.RevealView is not null ? new ChooseFromRevealedCommand(null) : null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(priest)));

        t.Problems.Should().BeEmpty();
        priest.Zone.Should().Be(ZoneType.Battlefield);
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.RevealView != null && p.RevealView.Optional,
            "\"you may choose\": the prompt may be declined");
        bolt.Zone.Should().Be(ZoneType.Hand, "Alice chose no card");
        t.Bob.Zones.Exile.Count.Should().Be(0);
    }
}
