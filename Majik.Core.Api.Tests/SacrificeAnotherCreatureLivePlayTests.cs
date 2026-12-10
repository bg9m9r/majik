using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

using Majik.Core.Api.Tests.DeckCardBehaviour;
namespace Majik.Core.Api.Tests;

/// <summary>
/// LIVE-PLAY integration coverage for "Sacrifice another creature" appearing
/// both as an activated-ability COST (Yawgmoth, Thran Physician) and inside an
/// ability EFFECT (Grist, the Hunger Tide −2). Drives the real
/// <see cref="GameFacade"/> single-round priority loop (the same dispatch path
/// the server runs) with a manually-seeded battlefield, and a scripted
/// <see cref="RemoteAgent"/>.
///
/// <para>Reported live-play bugs (one shared root cause): choosing WHICH
/// creature to "sacrifice another creature" is never surfaced to the player.
/// For Yawgmoth it is a cost (so activation is rejected / silently auto-picks);
/// for Grist it is part of the effect (so the sacrifice silently no-ops and the
/// "if you do" destroy never happens).</para>
/// </summary>
public sealed class SacrificeAnotherCreatureLivePlayTests
{
    private readonly ITestOutputHelper _out;

    public SacrificeAnotherCreatureLivePlayTests(ITestOutputHelper output) => _out = output;

    // ── shared scaffolding ──────────────────────────────────────────────────

    /// <summary>A plain vanilla creature on a player's battlefield, not
    /// summoning sick.</summary>
    private static Creature SeedCreature(GameFacade facade, Player owner, string name)
    {
        var c = new Creature(name, "{G}", 1, 1);
        c.SetOwner(owner);
        c.SetController(owner);
        c.ClearSummoningSickness();
        StartingPosition.Put(facade, owner, c, ZoneType.Battlefield);
        return c;
    }

    private static (List<PromptDto> prompts, System.Threading.Channels.Channel<PromptDto> channel)
        SubscribePrompts(GameFacade facade)
    {
        var prompts = new List<PromptDto>();
        var channel = System.Threading.Channels.Channel.CreateUnbounded<PromptDto>();
        facade.SubscribePrompts(p =>
        {
            prompts.Add(p);
            channel.Writer.TryWrite(p);
        });
        return (prompts, channel);
    }

    // ── Yawgmoth: "Sacrifice another creature" as a COST ────────────────────

    [Fact]
    public async Task Yawgmoth_Activate_PromptsForSacrifice_PaysCost_AndDraws()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Array.Empty<ICard>(), Array.Empty<ICard>());

        var alice = facade.Alice;

        // Build Yawgmoth via the production named factory + a second creature to
        // sacrifice. Yawgmoth must not be summoning sick (its ability has no tap
        // cost, but PriorityKinds narrows on summoning sickness for creatures).
        var yawgmoth = YawgmothFactory.Create(alice);
        yawgmoth.ClearSummoningSickness();
        StartingPosition.Put(facade, alice, yawgmoth, ZoneType.Battlefield);

        var fodder = SeedCreature(facade, alice, "Dryad Arbor");
        // A second sacrificeable creature so a genuine CHOICE exists (with only
        // one eligible creature the engine auto-picks — no prompt needed).
        SeedCreature(facade, alice, "Memnite");

        // A card in library so the draw is observable.
        var libraryCard = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        libraryCard.SetOwner(alice);
        facade.Place(alice, libraryCard, ZoneType.Library);

        var ability = yawgmoth.Abilities.OfType<ActivatedAbility>().First();
        var startingLife = alice.LifeTotal;
        var startingHand = alice.Zones.Hand.GetCards().Count();

        await facade.StartAsync();
        facade.GetState().Phase.Should().Be(StepStateType.PreCombatMain.ToString());

        var (prompts, _) = SubscribePrompts(facade);

        // THE BUG (cost path): submitting the activate command is rejected
        // (400 invalid-command → InvalidOperationException through SubmitAsync)
        // OR auto-picks the sacrifice with no prompt. We assert the player IS
        // prompted to choose the creature to sacrifice, and the cost is paid.
        Exception? submitError = null;
        try
        {
            await facade.SubmitAsync(new ActivateAbilityCommand(yawgmoth.InstanceId, ability.Id)
            {
                PlayerId = alice.Id,
            });
        }
        catch (Exception ex)
        {
            submitError = ex;
            _out.WriteLine($"ACTIVATE REJECTED: {ex.Message}");
        }

        _out.WriteLine("prompt kinds: " + string.Join(" | ",
            prompts.Select(p => string.Join(",", p.ExpectedKinds))));

        submitError.Should().BeNull("activating Yawgmoth at instant speed must be accepted");

        // CR 602.2b — targets are chosen BEFORE costs are paid, so the optional
        // "-1/-1 counter on up to one target creature" (a ChooseTargetsCommand)
        // is prompted first. This test focuses on the SACRIFICE COST, so decline
        // the optional counter target (its own coverage lives in
        // YawgmothMinusCounterLivePlayTests).
        var targetPrompt = prompts.FirstOrDefault(p =>
            p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        if (targetPrompt != null)
        {
            await facade.SubmitAsync(
                new ChooseTargetsCommand(Array.Empty<Guid>()) { PlayerId = alice.Id });
        }

        // The player must then be prompted to CHOOSE which creature to
        // sacrifice (a ChooseAsync PickOne offering the OTHER creature).
        var sacPrompt = prompts.FirstOrDefault(p =>
            p.ExpectedKinds.Contains(nameof(ChoiceCommand)));
        sacPrompt.Should().NotBeNull(
            "Yawgmoth's 'Sacrifice another creature' cost must prompt the controller " +
            "to choose which creature to sacrifice (CR 700.6 — the controller chooses)");

        // The sacrifice-choice prompt must ship renderable candidates + a
        // choice descriptor or the portal has nothing to draw and the game
        // wedges (the live-play bug this fix addresses). Candidates is the
        // sacrificeable pool, and ChoiceView carries the kind/min/max the
        // portal echoes back in its ChoiceCommand.
        sacPrompt!.Candidates.Should().NotBeNull(
            "the sacrifice prompt must ship the candidate card list so the portal " +
            "can render the choice instead of wedging");
        sacPrompt.Candidates!.Should().NotBeEmpty();
        sacPrompt.Candidates!.Select(c => c.InstanceId).Should().Contain(fodder.InstanceId);
        sacPrompt.ChoiceView.Should().NotBeNull(
            "the sacrifice prompt must carry the choice kind/min/max");
        sacPrompt.ChoiceView!.Kind.Should().Be(ChoiceKind.PickOne.ToString());

        // Respond: choose the fodder creature.
        await RespondSacrificeChoice(facade, sacPrompt!, fodder.InstanceId, alice.Id);

        // Cost paid: 1 life, fodder sacrificed, ability on the stack.
        alice.LifeTotal.Should().Be(startingLife - 1, "Yawgmoth's ability costs 1 life");
        alice.Zones.Battlefield.GetCards().Should().NotContain(fodder,
            "the chosen creature must be sacrificed as a cost");
        alice.Zones.Graveyard.GetCards().Should().Contain((ICard)fodder);

        // Both players pass → the ability resolves: draw a card.
        await PassBoth(facade);

        alice.Zones.Hand.GetCards().Count().Should().Be(startingHand + 1,
            "Yawgmoth's ability draws a card on resolution");
    }

    // ── Grist −2: "Sacrifice another creature" inside the EFFECT ────────────

    [Fact]
    // Not a proof of Grist line 3 (#3907): the real game forces the sacrifice
    // and chooses the target first (CR 603.12).
    public async Task GristMinus2_PromptsForSacrifice_ThenDestroysTarget()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Array.Empty<ICard>(), Array.Empty<ICard>());

        var alice = facade.Alice;
        var bob = facade.Bob;

        // Grist on Alice's battlefield (a planeswalker), a creature she can
        // sacrifice, and a Bob creature to destroy.
        var grist = GristFactory.Create(alice);
        StartingPosition.Put(facade, alice, grist, ZoneType.Battlefield);

        var fodder = SeedCreature(facade, alice, "Llanowar Elves");
        // A second of Alice's creatures so a genuine sacrifice CHOICE exists.
        SeedCreature(facade, alice, "Memnite");
        var bobCreature = SeedCreature(facade, bob, "Grizzly Bears");

        var minus2 = grist.Abilities.OfType<LoyaltyAbility>()
            .First(a => a.LoyaltyChange == -2);

        await facade.StartAsync();
        facade.GetState().Phase.Should().Be(StepStateType.PreCombatMain.ToString());

        var (prompts, channel) = SubscribePrompts(facade);

        await facade.SubmitAsync(new ActivateLoyaltyAbilityCommand(grist.InstanceId, minus2.Id)
        {
            PlayerId = alice.Id,
        });

        // Resolve the loyalty ability: answer any prompts (destroy target +
        // sacrifice choice) as they arrive, passing priority otherwise, until
        // the stack is empty (the −2 has resolved).
        await DrainPrompts(facade, channel, fodder.InstanceId, bobCreature.InstanceId,
            resolved: () => bob.Zones.Graveyard.GetCards().Contains((ICard)bobCreature));

        _out.WriteLine("prompt kinds: " + string.Join(" | ",
            prompts.Select(p => $"{(p.PlayerId == alice.Id ? "A" : "B")}:{string.Join(",", p.ExpectedKinds)}")));

        // THE BUG: the player is never prompted to choose which creature to
        // sacrifice, so the sacrifice no-ops and the "if you do" destroy is
        // skipped. Assert both halves happen: the sacrifice, then the reflexive
        // trigger's destroy (CR 603.12).
        alice.Zones.Battlefield.GetCards().Should().NotContain(fodder,
            "Grist's −2 must sacrifice the chosen creature");
        bob.Zones.Battlefield.GetCards().Should().NotContain(bobCreature,
            "after the sacrifice, Grist's −2 destroys the chosen target creature");
        bob.Zones.Graveyard.GetCards().Should().Contain((ICard)bobCreature);
    }

    // ── prompt helpers ──────────────────────────────────────────────────────

    private static async Task RespondSacrificeChoice(
        GameFacade facade, PromptDto prompt, Guid pickInstanceId, Guid playerId)
    {
        GameCommand cmd = prompt.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))
            ? new ChooseTargetsCommand(new[] { pickInstanceId })
            : new ChoiceCommand(ChoiceKind.PickOne.ToString(), new[] { pickInstanceId });
        cmd = cmd with { PlayerId = playerId };
        await facade.SubmitAsync(cmd);
    }

    private static async Task PassBoth(GameFacade facade)
    {
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = facade.Alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = facade.Bob.Id });
    }

    /// <summary>Answer every prompt that arrives while resolving Grist's −2:
    /// pick the fodder creature for any sacrifice choice, pick Bob's creature
    /// for any destroy-target choice, and pass priority otherwise — until the
    /// stack empties (the −2 has resolved).
    /// <paramref name="resolved"/> says when it has: the loop ends there, not
    /// after a pause with no prompt. A submit returns once the engine has
    /// reached its next prompt, so the board is settled when it is asked. The
    /// loop also ends when the round does (no prompt follows then), so a
    /// destroy that never happens fails on the assertions, not on the bound.</summary>
    private static async Task DrainPrompts(
        GameFacade facade,
        System.Threading.Channels.Channel<PromptDto> channel,
        Guid sacrificeId, Guid destroyId, Func<bool> resolved)
    {
        for (var step = 0; step < 60 && !resolved() && !facade.IsRoundComplete; step++)
        {
            // Only a hang reaches the bound.
            var read = channel.Reader.WaitToReadAsync().AsTask();
            await read.WaitAsync(HangGuard.Bound);
            if (!await read) break;
            if (!channel.Reader.TryRead(out var prompt)) continue;

            var cmd = BuildResponse(prompt, sacrificeId, destroyId);
            cmd = cmd with { PlayerId = prompt.PlayerId };
            await facade.SubmitAsync(cmd);
        }
    }

    private static GameCommand BuildResponse(PromptDto prompt, Guid sacrificeId, Guid destroyId)
    {
        var kinds = prompt.ExpectedKinds;
        if (kinds.Contains(nameof(ChooseTargetsCommand)))
        {
            // Destroy target — a TargetRequest.
            return new ChooseTargetsCommand(new[] { destroyId });
        }
        if (kinds.Contains(nameof(ChoiceCommand)) && prompt.ChoiceView?.Kind == ChoiceKind.YesNo.ToString())
        {
            // "You may sacrifice a creature" — yes (CR 603.12: the destroy
            // triggers only when you do).
            return new ChoiceCommand(ChoiceKind.YesNo.ToString(), Array.Empty<Guid>(), YesNo: true);
        }
        if (kinds.Contains(nameof(ChoiceCommand)))
        {
            // Sacrifice choice — a ChooseAsync PickOne over the controller's
            // own creatures.
            return new ChoiceCommand(ChoiceKind.PickOne.ToString(), new[] { sacrificeId });
        }
        return new PassPriorityCommand();
    }
}
