using FluentAssertions;
using Majik.Bot;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #3683 — auto-pay never sacrifices a source, so the bot names a source made
/// to be spent for mana (a Treasure, an Eldrazi Spawn) itself when nothing
/// else completes the cost, and never a creature card that sacrifices itself.
/// </summary>
public class BotManaTokenPaymentTests
{
    [Fact]
    public async Task OnlyATreasureCompletesTheCost_TheBotNamesIt()
    {
        var s = new BotTestScenario();
        var forest = Forest(s);
        var treasure = OnBattlefield(s, TokenFactory.CreateTreasure(s.Self));

        var payment = await new BotPlayerAgent(s.Self, new BotConfig("Burn")).ChoosePaymentAsync(s.Context, Majik.TestSupport.TestPayments.Request(s.Self, "1G"));

        Majik.TestSupport.TestPayments.SourcesOf(payment, s.Self).Should().BeEquivalentTo(new ICard[] { forest, treasure });
    }

    [Fact]
    public async Task OnlyAnEldraziSpawnCompletesTheCost_TheBotNamesIt()
    {
        var s = new BotTestScenario();
        var forest = Forest(s);
        var spawn = OnBattlefield(s, TokenFactory.CreateEldraziSpawn(s.Self));

        var payment = await new BotPlayerAgent(s.Self, new BotConfig("Burn")).ChoosePaymentAsync(s.Context, Majik.TestSupport.TestPayments.Request(s.Self, "1G"));

        Majik.TestSupport.TestPayments.SourcesOf(payment, s.Self).Should().BeEquivalentTo(new ICard[] { forest, spawn });
    }

    [Fact]
    public async Task TheLandsPay_TheBotLeavesTheTreasure()
    {
        var s = new BotTestScenario();
        Forest(s);
        Forest(s);
        OnBattlefield(s, TokenFactory.CreateTreasure(s.Self));

        var payment = await new BotPlayerAgent(s.Self, new BotConfig("Burn")).ChoosePaymentAsync(s.Context, Majik.TestSupport.TestPayments.Request(s.Self, "1G"));

        Majik.TestSupport.TestPayments.SourcesOf(payment, s.Self).Should().BeEmpty("auto-pay, which taps the two Forests, pays");
    }

    [Fact]
    public async Task ACreatureCardThatSacrificesItself_IsNotNamed()
    {
        var s = new BotTestScenario();
        Forest(s);
        var cantor = s.AddCreatureToBattlefield(s.Self, "Wild Cantor", 1, 1);
        cantor.AddAbility(new ManaAbility(cantor, s.Self, ManaCost.Parse("G"),
            canActivateCheck: () => cantor.Zone == ZoneType.Battlefield,
            additionalCostPayer: _ => { }, tapsAsCost: false)
        { CostSacrificesOrDiscards = true, CostSacrificesOnlyItsSource = true });

        var payment = await new BotPlayerAgent(s.Self, new BotConfig("Burn")).ChoosePaymentAsync(s.Context, Majik.TestSupport.TestPayments.Request(s.Self, "1G"));

        Majik.TestSupport.TestPayments.SourcesOf(payment, s.Self).Should().BeEmpty();
    }

    private static Land Forest(BotTestScenario s)
    {
        var land = s.AddLandToBattlefield(s.Self, "Forest");
        land.AddAbility(new ManaAbility(land, s.Self, ManaCost.Parse("G")));
        return land;
    }

    private static ICard OnBattlefield(BotTestScenario s, ICard token)
    {
        token.Zone.Should().Be(ZoneType.Battlefield);
        if (token is Creature c) c.ClearSummoningSickness();
        return token;
    }
}
