using FluentAssertions;
using Majik.Bot;
using Majik.Bot.Tests.Helpers;
using Xunit;

namespace Majik.Bot.Tests;

public class BotPlayerAgentTests
{
    [Fact]
    public async Task ChoosePriorityAction_ReturnsActionWithinBudget()
    {
        var s = new BotTestScenario();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));
        Majik.Core.Players.Agents.PriorityAction? action = null;
        await Majik.TestSupport.Benchmark.OnceAsync(TimeSpan.FromSeconds(3), async () => action = await agent.ChoosePriorityActionAsync(s.Context));
        action.Should().NotBeNull();
    }

    [Fact]
    public async Task RespectsCancellationToken()
    {
        var s = new BotTestScenario();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = async () => await agent.ChoosePriorityActionAsync(s.Context, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ChoosePriorityAction_FiresOnThinkingCallback_TrueThenFalse()
    {
        var s = new BotTestScenario();
        var calls = new List<bool>();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"), thinking => calls.Add(thinking));
        await agent.ChoosePriorityActionAsync(s.Context);
        calls.Should().Equal(new[] { true, false });
    }

    // CR 614.12 / CR 201.4 — "choose a card name": the bot names the top-ranked
    // suggested threat (the engine hands the pool most-threatening-first), and
    // falls back to the supplied fallback when no threats are visible.
    [Fact]
    public async Task ChooseCardName_NamesTopSuggestedThreat()
    {
        var s = new BotTestScenario();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));

        var name = await agent.ChooseCardNameAsync(
            s.Context,
            suggested: new[] { "Griselbrand", "Tarmogoyf" },
            constraintLabel: "a card name");

        name.Should().Be("Griselbrand");
    }

    [Fact]
    public async Task ChooseCardName_NoSuggestions_ReturnsFallback()
    {
        var s = new BotTestScenario();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));

        var name = await agent.ChooseCardNameAsync(
            s.Context,
            suggested: System.Array.Empty<string>(),
            constraintLabel: "a card name",
            fallback: "");

        name.Should().BeEmpty();
    }

    /// <summary>#4133 — the client's bot answers a graveyard-exile cost
    /// through the policy shared with the engine's bot: non-creature cards
    /// first, so a reanimation target stays (GraveyardExileCostPolicy).</summary>
    [Fact]
    public async Task ChooseAsync_GraveyardExileCost_KeepsTheCreatureCard()
    {
        var s = new BotTestScenario();
        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));
        var griselbrand = new Majik.Core.Cards.Creature("Griselbrand", "{4}{B}{B}{B}{B}", 7, 7);
        var bolt = new Majik.Core.Cards.Instant("Lightning Bolt", "{R}");
        var swamp = new Majik.Core.Cards.Land("Swamp");
        var req = new Majik.Core.Players.Agents.ChoiceRequest(
            Majik.Core.Players.Agents.ChoiceKind.PickN, "Choose 2 cards (exile two cards from your graveyard)", 2, 2,
            new object[] { griselbrand, bolt, swamp }, Intent: Majik.Core.Cards.BotIntent.GraveyardExileCost);

        var picked = await agent.ChooseAsync(s.Context, req, CancellationToken.None);

        picked.Should().BeEquivalentTo(new object[] { swamp, bolt });
    }
}
