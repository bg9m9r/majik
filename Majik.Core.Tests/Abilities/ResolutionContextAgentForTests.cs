using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Moq;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4134 / #4195: a decision is asked of the choosing player's seat
/// (CR 101.4). <see cref="ResolutionContext.Agent"/> is the resolving
/// controller's agent, so it answers only the controller's own choices.
/// </summary>
public sealed class ResolutionContextAgentForTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void TheControllersOwnChoice_IsAskedOfTheResolvingAgent()
    {
        var resolving = new Mock<IPlayerAgent>().Object;
        AgentRegistry.Set(_alice, new Mock<IPlayerAgent>().Object);
        try
        {
            ResolutionContext.For(_alice, resolving, game: null, chosenTargets: null)
                .AgentFor(_alice).Should().BeSameAs(resolving);
        }
        finally { AgentRegistry.Remove(_alice); }
    }

    [Fact]
    public void AnotherPlayersChoice_IsAskedOfThatPlayersSeat()
    {
        var resolving = new Mock<IPlayerAgent>().Object;
        var bobs = new Mock<IPlayerAgent>().Object;
        AgentRegistry.Set(_bob, bobs);
        try
        {
            // #4610 — Bob's own seat, asked through the channel.
            ResolutionContext.For(_alice, resolving, game: null, chosenTargets: null)
                .AgentFor(_bob).Should().BeOfType<Majik.Core.Decisions.ChannelAgent>()
                .Which.Agent.Should().BeSameAs(bobs);
        }
        finally { AgentRegistry.Remove(_bob); }
    }

    [Fact]
    public async Task ASearchByAnotherPlayer_DuringAlicesResolution_IsBobsPick()
    {
        // "Its controller may search their library" (Path to Exile, Ghost
        // Quarter) resolves in the caster's context; the search is Bob's.
        var land = new Card("Plains", "");
        land.SetOwner(_bob);
        var alices = new Mock<IPlayerAgent>(MockBehavior.Strict);
        var bobs = new Mock<IPlayerAgent>();
        bobs.Setup(a => a.ChooseLibraryPickAsync(It.IsAny<GameContext?>(), It.IsAny<IReadOnlyList<ICard>>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(land);
        AgentRegistry.Set(_bob, bobs.Object);
        try
        {
            var ctx = ResolutionContext.For(_alice, alices.Object, game: null, chosenTargets: null);

            var pick = await LibrarySearch.PromptOnlyAsync(ctx, _bob, new ICard[] { land }, "basic land");

            pick.Should().BeSameAs(land);
            bobs.Verify(a => a.ChooseLibraryPickAsync(It.IsAny<GameContext?>(), It.IsAny<IReadOnlyList<ICard>>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        finally { AgentRegistry.Remove(_bob); }
    }
}
