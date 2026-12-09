using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Api.Dtos;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests;

/// <summary>Verifies that the engine's transition into an awaiting-input
/// state surfaces through GameFacade.SubscribePrompts. The transport
/// layer relies on this to know when to push a prompt envelope.</summary>
public class PromptSubscribeTests
{
    [Fact]
    public async Task SubscribePrompts_FiresOnceWhenEngineAwaitsCommand()
    {
        var facade = GameFacade.Create("Alice", "Bob", Array.Empty<ICard>(), Array.Empty<ICard>());
        var prompts = new List<PromptDto>();
        using var subscription = facade.SubscribePrompts(prompts.Add);

        await facade.StartAsync();

        prompts.Should().NotBeEmpty("the engine prompts the active player on start");
        prompts[0].GameId.Should().Be(facade.GameId);
        prompts[0].ExpectedKinds.Should().NotBeEmpty();
        // Alice has priority first.
        prompts[0].PlayerId.Should().Be(facade.GetState().Players[0].Id);
    }

    [Fact]
    public async Task SubscribePrompts_DisposeStopsDelivery()
    {
        var facade = GameFacade.Create("Alice", "Bob", Array.Empty<ICard>(), Array.Empty<ICard>());
        var prompts = new List<PromptDto>();
        var subscription = facade.SubscribePrompts(prompts.Add);

        subscription.Dispose();
        await facade.StartAsync();

        prompts.Should().BeEmpty();
    }

    [Fact]
    public async Task SubscribePrompts_PriorityPromptAdvertisesCastSpellCommand()
    {
        // Defence in depth: hand-click cast on the portal sends a
        // CastSpellCommand. When the active player has a castable spell in
        // hand at the first priority window, the prompt the facade ships
        // must include CastSpellCommand in ExpectedKinds — otherwise the
        // client has no way to know that path is valid AND the bridge
        // ends up dropping the only chance to cast. RemoteAgent narrows
        // ExpectedKinds by legality (PR adding ChoosePriorityActionAsync
        // narrowing), so the test gives Alice a Lightning Bolt to hold.
        var facade = GameFacade.Create(
            "Alice", "Bob",
            aliceDeck: Array.Empty<ICard>(),
            bobDeck: Array.Empty<ICard>());
        // StartAsync doesn't draw an opening hand on the legacy path, so
        // seed Alice's hand directly with an instant. (Instant chosen so
        // the test is independent of the sorcery-window check too.)
        var bolt = new Instant("Lightning Bolt", "R") { Owner = facade.Alice };
        facade.Alice.Zones.Hand.AddCard(bolt);
        var prompts = new List<PromptDto>();
        using var subscription = facade.SubscribePrompts(prompts.Add);

        await facade.StartAsync();

        prompts.Should().NotBeEmpty();
        prompts[0].ExpectedKinds.Should().Contain(nameof(CastSpellCommand));
    }

    [Fact]
    public async Task SubscribePrompts_NextPromptFiresAfterCommandSubmitted()
    {
        var facade = GameFacade.Create("Alice", "Bob", Array.Empty<ICard>(), Array.Empty<ICard>());
        var prompts = new List<PromptDto>();
        var secondPrompt = new TaskCompletionSource();
        using var subscription = facade.SubscribePrompts(p =>
        {
            prompts.Add(p);
            if (prompts.Count == 2) secondPrompt.TrySetResult();
        });

        await facade.StartAsync();
        var alice = facade.GetState().Players[0].Id;
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice });

        await secondPrompt.Task.WaitAsync(HangGuard.Bound);

        prompts.Should().HaveCountGreaterThanOrEqualTo(2,
            "passing priority hands the prompt to Bob, which should fire a new envelope");
    }
}
