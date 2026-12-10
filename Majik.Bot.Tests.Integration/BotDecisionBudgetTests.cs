using FluentAssertions;
using Majik.Bot;
using Majik.Bot.Tests.Helpers; // BotTestScenario from Majik.Bot.Tests
using Xunit;

namespace Majik.Bot.Tests.Integration;

/// <summary>
/// Hard budget check on the bot's priority-decision latency. The bot must
/// stay well clear of any practical UI/SignalR turn timer.
/// </summary>
public class BotDecisionBudgetTests
{
    [Fact]
    [Trait("Category", "Benchmark")]
    public async Task PriorityDecisions_MeanUnder1500ms()
    {
        var s = new BotTestScenario();
        s.AddLandToBattlefield(s.Self, "Mountain");
        s.AddLandToBattlefield(s.Self, "Mountain");
        s.AddCreatureToBattlefield(s.Opponent, "Goblin", 1, 1);
        s.AddCreatureToBattlefield(s.Opponent, "Bear", 2, 2);

        var agent = new BotPlayerAgent(s.Self, new BotConfig("Burn"));
        // The limits hold only with MAJIK_BENCHMARKS=1 (#5435): mean 1.5 s, worst 3 s.
        await Majik.TestSupport.Benchmark.OnceAsync(TimeSpan.FromSeconds(150), async () =>
        {
            for (int i = 0; i < 100; i++)
            {
                await Majik.TestSupport.Benchmark.OnceAsync(
                    TimeSpan.FromSeconds(3), () => agent.ChoosePriorityActionAsync(s.Context));
            }
        });
    }
}
