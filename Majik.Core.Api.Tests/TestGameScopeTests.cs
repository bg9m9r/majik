using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4511 — a <see cref="TestGame"/>'s scope holds in the test body on its own:
/// this project has no per-test registry framework under it.
/// </summary>
public class TestGameScopeTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void SyncTest_RunsInTheGamesScope() => ShouldBeTheCurrentGame();

    [Fact]
    public async Task AsyncTest_StaysInTheGamesScope_AcrossAwaits()
    {
        ShouldBeTheCurrentGame();
        await Task.Yield();
        ShouldBeTheCurrentGame();
        await Task.Run(ShouldBeTheCurrentGame);
        ShouldBeTheCurrentGame();
    }

    private void ShouldBeTheCurrentGame()
    {
        ZoneServiceRegistry.Get(_game.Alice).Should().BeSameAs(_game.Services.Zones);
        EventBusRegistry.Get(_game.Alice).Should().BeSameAs(_game.Services.EventBus);
        AgentRegistry.Registered(_game.Alice).Should().BeSameAs(_game.Script(_game.Alice));
    }
}
