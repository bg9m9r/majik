using FluentAssertions;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests;

public class ScrySurveilPolicyTests
{
    [Fact]
    public void Scry_KeepsLands_WhenAlreadyManaScrewed()
    {
        var s = new BotTestScenario();
        var peeked = new ICard[]
        {
            new Land("Mountain"),
            new Creature("Goblin", "", 1, 1),
        };
        var decision = ScrySurveilPolicy.Scry(s.Context, s.Self, peeked);
        decision.TopOrder.Should().Contain(c => c.Name == "Mountain");
    }

    [Fact]
    public void Scry_BottomsLands_WhenManaFlooded()
    {
        var s = new BotTestScenario();
        for (var i = 0; i < 6; i++) s.AddLandToBattlefield(s.Self, $"Mountain{i}");
        var peeked = new ICard[]
        {
            new Land("Mountain"),
            new Creature("Goblin", "", 1, 1),
        };
        var decision = ScrySurveilPolicy.Scry(s.Context, s.Self, peeked);
        decision.ToBottom.Should().Contain(c => c.Name == "Mountain");
    }
    // #5212 — "put them back in any order" (CR 401.4) is no scry: every card
    // stays on top; the ones the scry heuristic keeps go first.
    [Fact]
    public void ReorderOwnTop_PutsWantedCardsFirst_AndKeepsEveryCard()
    {
        var s = new BotTestScenario();
        for (var i = 0; i < 6; i++) s.AddLandToBattlefield(s.Self, $"Mountain{i}");
        var land = new Land("Mountain");
        var goblin = new Creature("Goblin", "", 1, 1);
        var order = ScrySurveilPolicy.ReorderOwnTop(s.Self, new ICard[] { land, goblin });
        order.Should().Equal(goblin, land);
    }

    [Fact]
    public async Task BotAgent_OrdersItsOwnLibraryTop_ByTheReorderPolicy()
    {
        var s = new BotTestScenario();
        for (var i = 0; i < 6; i++) s.AddLandToBattlefield(s.Self, $"Mountain{i}");
        var land = new Land("Mountain");
        land.ChangeOwner(s.Self);
        var goblin = new Creature("Goblin", "", 1, 1);
        goblin.ChangeOwner(s.Self);
        s.Game.Place(s.Self, land, ZoneType.Library);
        s.Game.Place(s.Self, goblin, ZoneType.Library);
        var offered = s.Self.Zones.Library.GetCards().Take(2).Cast<object>().ToList();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));

        var answer = await agent.ChooseAsync(s.Context, new ChoiceRequest(
            ChoiceKind.Order, "Put the cards back on top of your library in any order", Min: 2, Max: 2,
            Candidates: offered, Intent: BotIntent.LibraryReorder));

        answer.Should().Equal(goblin, land);
    }
}
