using FluentAssertions;
using Majik.Bot;
using Majik.Core.Players;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #3925 — CR 119.4 lets a player pay their last life, and they then lose
/// (CR 704.5a). The bot accepts a "pay N life" offer only when it survives it.
/// </summary>
public sealed class BotLifePaymentTests
{
    [Theory]
    [InlineData(20, true)]
    [InlineData(3, true)]
    [InlineData(2, false)] // paying 2 at 2 life loses the game
    [InlineData(1, false)]
    public async Task ShockLandOffer_IsDeclined_WhenPayingWouldLose(int life, bool pays)
    {
        var self = new Player("Bot", startingLife: life);
        var agent = new BotPlayerAgent(self, new BotConfig("Burn"));

        var answer = await agent.ChooseYesNoAsync(null, "Pay 2 life for Sacred Foundry to enter untapped?", "Sacred Foundry");

        answer.Should().Be(pays);
    }

    [Fact]
    public async Task AYesNoThatIsNotAPayment_IsStillAccepted()
    {
        var agent = new BotPlayerAgent(new Player("Bot", startingLife: 1), new BotConfig("Burn"));
        (await agent.ChooseYesNoAsync(null, "Search your library for a basic land card?", null)).Should().BeTrue();
    }

    [Fact]
    public void ABotSeat_IsNeverOfferedALethalLifePayment_AHumanSeatIs()
    {
        var bot = new Player("Bot", startingLife: 1);
        Majik.Core.Players.Agents.AgentRegistry.Set(bot, new BotPlayerAgent(bot, new BotConfig("Burn")));
        var heuristic = new Player("Heuristic", startingLife: 1);
        Majik.Core.Players.Agents.AgentRegistry.Set(heuristic, new Majik.Core.Players.Agents.HeuristicBotAgent());
        var human = new Player("Human", startingLife: 1);

        Majik.Core.Rules.LifePayment.CanPay(human, 1).Should().BeTrue("CR 119.4: a player may pay their last life");
        Majik.Core.Rules.LifePayment.CanPay(bot, 1).Should().BeFalse("the bot never pays its last life");
        Majik.Core.Rules.LifePayment.CanPay(heuristic, 1).Should().BeFalse("nor does the heuristic bot");
        Majik.Core.Rules.LifePayment.CanPay(new Player("Bot2", startingLife: 2) { RefusesLethalLifePayment = true }, 1).Should().BeTrue();
    }
}
