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

    /// <summary>The rule is the same for every seat (CR 119.4); the bot's
    /// refusal is its own policy over the engine's offers.</summary>
    [Theory]
    [InlineData(20, false)]
    [InlineData(8, false)]
    [InlineData(7, true)]  // paying 7 at 7 life loses the game
    public void Griselbrand_PayingSevenLife_IsLegal_TheBotRefusesItOnlyWhenLethal(int life, bool refuses)
    {
        var self = new Player("Bot", startingLife: life);
        var griselbrand = Majik.Core.CardData.Factories.GriselbrandFactory.Create(self);
        var ability = griselbrand.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();
        var action = new Majik.Core.Players.Agents.PriorityAction.ActivateAbility(ability, Array.Empty<object>());

        Majik.Core.Rules.LifePayment.CanPay(self, 7).Should().BeTrue("CR 119.4: the rule does not depend on who is seated");
        Majik.Core.Players.Agents.BotLifePolicy.LifePaidBy(action).Should().Be(7);
        Majik.Core.Players.Agents.BotLifePolicy.Refuses(action, self).Should().Be(refuses);
    }
}
