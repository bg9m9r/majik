using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>The bots' choice of the graveyard cards a cost exiles
/// (<see cref="GraveyardExileCostPolicy"/>, <see cref="BotIntent.GraveyardExileCost"/>):
/// Abhorrent Oculus, Psychic Frog, Grim Lavamancer.</summary>
public sealed class GraveyardExileCostPolicyTests
{
    private static ChoiceRequest Request(int count, params ICard[] cards) =>
        new(ChoiceKind.PickN, "exile", count, count, cards.Cast<object>().ToList(), Intent: BotIntent.GraveyardExileCost);

    /// <summary>A creature card is a reanimation target: the bot exiles
    /// non-creature cards first, the cheapest (lands) before spells.</summary>
    [Fact]
    public void ExilesNonCreatureCardsFirst_CheapestFirst()
    {
        var griselbrand = new Creature("Griselbrand", "{4}{B}{B}{B}{B}", 7, 7);
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        var bolt = new Instant("Lightning Bolt", "{R}");
        var wrath = new Sorcery("Wrath of God", "{2}{W}{W}");
        var swamp = new Land("Swamp");

        GraveyardExileCostPolicy.TryChoose(Request(3, griselbrand, bears, wrath, bolt, swamp), out var answer)
            .Should().BeTrue();

        answer.Should().Equal(swamp, bolt, wrath);
        answer.Should().NotContain(griselbrand).And.NotContain(bears);
    }

    /// <summary>When creature cards must go, the cheapest goes first.</summary>
    [Fact]
    public void WhenCreaturesMustGo_TheCheapestGoesFirst()
    {
        var griselbrand = new Creature("Griselbrand", "{4}{B}{B}{B}{B}", 7, 7);
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        var bolt = new Instant("Lightning Bolt", "{R}");

        GraveyardExileCostPolicy.TryChoose(Request(2, griselbrand, bears, bolt), out var answer).Should().BeTrue();

        answer.Should().Equal(bolt, bears);
    }

    [Fact]
    public void OtherPrompts_AreNotAnswered()
    {
        var bolt = new Instant("Lightning Bolt", "{R}");
        var other = new ChoiceRequest(ChoiceKind.PickN, "x", 1, 1, new object[] { bolt }, Intent: BotIntent.Discard);
        GraveyardExileCostPolicy.TryChoose(other, out _).Should().BeFalse();
    }
}
