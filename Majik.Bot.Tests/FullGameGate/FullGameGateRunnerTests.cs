using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.Core.Events;
using Xunit;
using Majik.TestSupport;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// The gate's own plumbing, run in the ordinary test loop (not the
/// FullGameGate category): a throwing event handler in a gate game is a
/// failure signature, and the gate restores the process-wide handler-error
/// hook when it is done.
/// </summary>
[Collection(HandlerHookCollection.Name)]
public class FullGameGateRunnerTests
{
    private static GateGame AnyGame()
    {
        var a = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(x => x, StringComparer.Ordinal).First();
        return new GateGame(a, a, 0);
    }

    [Fact]
    public async Task AThrowingEventHandler_IsAHandlerFaultSignature_AndTurnsTheGateRed()
    {
        GateGameResult result;
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            result = await FullGameGateRunner.RunAsync(AnyGame(), maxTurns: 2, TimeSpan.FromSeconds(20),
                configure: f => f.EventBus.Subscribe<TurnStartedEvent>(
                    _ => throw new InvalidOperationException("injected handler fault")));
        }

        var sig = result.Signatures.Keys.Should().ContainSingle(k => k.StartsWith("HandlerFault|")).Subject;
        sig.Should().StartWith("HandlerFault|InvalidOperationException|Majik.Core.",
            "kind | exception type | top Majik frame (the throwing test lambda is skipped)");
        result.Signatures[sig].Should().Contain("TurnStartedEvent").And.Contain("injected handler fault");

        var verdict = FullGameGateRunner.Evaluate(new[] { result }, Array.Empty<string>());
        verdict.Unlisted.Should().ContainSingle(u => u.StartsWith(sig), "an unlisted signature fails the gate");
    }

    [Fact]
    [ExpectsContainedFault] // the faults are the subject
    public async Task AContainedFault_OfTheGamesFlowOnly_IsASignature()
    {
        // #5023 — a game another flow runs at the same time reports its own
        // faults; they are not this game's.
        using var go = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var otherFlow = new Thread(() =>
        {
            if (!go.Wait(TimeSpan.FromSeconds(30))) return;
            Majik.Core.Game.EngineDiagnostics.Report(new ArgumentException("another game's"), "zz other");
            done.Set();
        });
        otherFlow.Start();
        var reported = false;

        var result = await FullGameGateRunner.RunAsync(AnyGame(), maxTurns: 2, TimeSpan.FromSeconds(20),
            configure: f => f.EventBus.Subscribe<TurnStartedEvent>(_ =>
            {
                if (reported) return;
                reported = true;
                go.Set();
                done.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue();
                Majik.Core.Game.EngineDiagnostics.Report(new InvalidOperationException("this game's"), "zz mine");
            }));
        otherFlow.Join();

        var signature = result.Signatures.Should().ContainSingle(s => s.Key.StartsWith("ContainedFault|")).Which;
        signature.Key.Should().StartWith("ContainedFault|InvalidOperationException|");
        signature.Value.Should().Be("zz mine: this game's");
    }

    [Fact]
    public void AListedSignatureThatNoLongerOccurs_IsVanished_AndTurnsTheGateRed()
    {
        var clean = new GateGameResult(AnyGame(), new Dictionary<string, string>(), TimeSpan.Zero, Turns: 1);

        var verdict = FullGameGateRunner.Evaluate(new[] { clean }, new[] { "ZoneIntegrity|Some Card|Exile+Graveyard" });

        verdict.Unlisted.Should().BeEmpty();
        verdict.Vanished.Should().Equal(new[] { "ZoneIntegrity|Some Card|Exile+Graveyard" },
            "a fixed bug's entry must be removed, so the list cannot go stale and hide a regression");
    }

    [Fact]
    public void CaptureHandlerFaults_RestoresThePreviousHook()
    {
        var previous = GameFacade.OnEventHandlerError;
        Action<Exception, Majik.Core.Events.GameEvent> mine = (_, _) => { };
        GameFacade.OnEventHandlerError = mine;
        try
        {
            using (FullGameGateRunner.CaptureHandlerFaults())
            {
                GameFacade.OnEventHandlerError.Should().NotBeSameAs(mine, "the gate installs its own hook");
                using (FullGameGateRunner.CaptureHandlerFaults()) { }
                GameFacade.OnEventHandlerError.Should().NotBeSameAs(mine, "a nested capture keeps the hook until the outer one ends");
            }
            GameFacade.OnEventHandlerError.Should().BeSameAs(mine);
        }
        finally
        {
            GameFacade.OnEventHandlerError = previous;
        }
    }

    [Fact]
    public void AZoneDesync_WithTheStackOnOneSide_IsKeyedAsStackPlusAny()
    {
        // CR 400.1: a card in two zones at once. A card left in the Stack zone
        // pairs with whatever zone it went to next, which depends on the game
        // path (Battlefield, Graveyard, Exile, Library, Hand), so the other
        // zone is not part of the signature: one bug, one key.
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var opal = new Artifact("Mox Opal", "{0}");
        game.Place(alice, opal);
        bob.Zones.Stack.AddCard(opal);

        var dup = ZoneIntegrity.FindDuplicates(new[] { alice, bob }).Should().ContainSingle().Subject;
        dup.Signature.Should().Be("ZoneIntegrity|Mox Opal|Stack+*");
        foreach (var other in new[] { ZoneType.Graveyard, ZoneType.Exile, ZoneType.Library, ZoneType.Hand })
        {
            new ZoneIntegrity.Duplicate(opal, ZoneType.Stack, other).Signature.Should().Be(dup.Signature);
            new ZoneIntegrity.Duplicate(opal, other, ZoneType.Stack).Signature.Should().Be(dup.Signature);
        }
    }

    [Fact]
    public void AZoneDesync_OffTheStack_NamesBothZones_InAFixedOrder()
    {
        // Two non-Stack zones keep the exact pair, ordered by name so the scan
        // order cannot change it.
        var opal = new Artifact("Mox Opal", "{0}");
        new ZoneIntegrity.Duplicate(opal, ZoneType.Library, ZoneType.Graveyard).Signature
            .Should().Be("ZoneIntegrity|Mox Opal|Graveyard+Library");
        new ZoneIntegrity.Duplicate(opal, ZoneType.Graveyard, ZoneType.Library).Signature
            .Should().Be("ZoneIntegrity|Mox Opal|Graveyard+Library");
    }

    [Theory]
    [InlineData(10_001, 3, "Draw|LoopSafetyNet|ActionsPerStep")]
    [InlineData(0, 1_001, "Draw|LoopSafetyNet|StackDepth")]
    [ExpectsContainedFault] // the trip is reported as a contained fault; the gate accounts for it
    public async Task ALoopSafetyNetTrip_IsADrawSignature_NamingTheLimit(int actions, int depth, string expected)
    {
        // The engine ends a runaway game as a draw (CR 104.4b) and publishes
        // LoopSafetyNetTrippedEvent (actions = 0 for a stack-depth trip).
        // GameFacade also reports it as a contained fault; the gate keeps only
        // the draw signature, since the exception is built, never thrown, and
        // would read "<no engine frame>".
        var published = false;
        var result = await FullGameGateRunner.RunAsync(AnyGame(), maxTurns: 2, TimeSpan.FromSeconds(20),
            configure: f => f.EventBus.Subscribe<TurnStartedEvent>(_ =>
            {
                if (published) return;
                published = true;
                f.EventBus.Publish(new Majik.Core.Game.LoopSafetyNetTrippedEvent("tripped (test)", actions, depth));
            }));

        result.Signatures.Keys.Should().Equal(expected);
        result.Signatures[expected].Should().Contain("tripped (test)");
    }
}
