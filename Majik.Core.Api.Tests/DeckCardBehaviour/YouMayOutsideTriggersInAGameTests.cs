using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4195: a "you may" outside a triggered ability is asked of the choosing
/// player's seat in a real game, named after its card, and both answers are
/// honoured. Before, Browbeat and Risk Factor were cast by a template that
/// dropped the choice ("Any player may have ~ deal 5 damage to them"), so no
/// one was asked and the draw always happened.
/// </summary>
public class YouMayOutsideTriggersInAGameTests
{
    private static List<PromptDto> AskedOf(LiveTable t, Player who, string source)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.PlayerId == who.Id && p.YesNoView?.SourceCardName == source).ToList();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Browbeat_EachPlayerChoosesWhetherToTakeFive_IfNoOneDoes_TheTargetDrawsThree(bool yes)
    {
        // "Any player may have Browbeat deal 5 damage to them. If no one
        // does, target player draws three cards." Bob is the target.
        var t = LiveTable.Create(new Seat(Hand: ["Browbeat"], Battlefield: ["Mountain", "Mountain", "Mountain"]), new Seat());
        var browbeat = t.In(t.Alice, ZoneType.Hand, "Browbeat");
        t.YesNoAnswer = yes;
        var bobHand = t.Bob.Zones.Hand.Count;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(browbeat)));

        t.Problems.Should().BeEmpty();
        browbeat.Zone.Should().Be(ZoneType.Graveyard, "Browbeat was cast and resolved");
        AskedOf(t, t.Alice, "Browbeat").Should().ContainSingle("the caster is a player too");
        AskedOf(t, t.Bob, "Browbeat").Should().ContainSingle("each player is asked at their own seat");
        t.Alice.LifeTotal.Should().Be(yes ? 15 : 20);
        t.Bob.LifeTotal.Should().Be(yes ? 15 : 20);
        t.Bob.Zones.Hand.Count.Should().Be(bobHand + (yes ? 0 : 3));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RiskFactor_TheTargetOpponentChoosesWhetherToTakeFour_IfNot_TheCasterDrawsThree(bool yes) =>
        // Refused while jump-start is never offered (#4859); runs as written once it is.
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Risk Factor", () => RiskFactor_TheTargetOpponentChooses_WhenCast(yes));

    private async Task RiskFactor_TheTargetOpponentChooses_WhenCast(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Risk Factor"], Battlefield: ["Mountain", "Mountain", "Mountain"]), new Seat());
        var risk = t.In(t.Alice, ZoneType.Hand, "Risk Factor");
        t.YesNoAnswer = yes;
        var aliceHand = t.Alice.Zones.Hand.Count;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(risk)));

        t.Problems.Should().BeEmpty();
        risk.Zone.Should().Be(ZoneType.Graveyard, "Risk Factor was cast and resolved");
        AskedOf(t, t.Bob, "Risk Factor").Should().ContainSingle("the target opponent chooses");
        AskedOf(t, t.Alice, "Risk Factor").Should().BeEmpty("the caster has no choice");
        t.Bob.LifeTotal.Should().Be(yes ? 16 : 20);
        // Risk Factor left Alice's hand; she draws three only when Bob declines.
        t.Alice.Zones.Hand.Count.Should().Be(aliceHand - 1 + (yes ? 0 : 3));
    }
}
