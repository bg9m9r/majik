using System.Collections.Concurrent;
using System.Diagnostics;
using Majik.Bot.Tests.Invariants;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.TestSupport;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>One full game of the gate: the client's bot (<see cref="Majik.Bot.BotSeat"/>)
/// on both seats, unless <see cref="Chaos"/> names a seat ("A", "B" or "AB")
/// that a <see cref="Invariants.ChaosAgent"/> plays instead (#4465).</summary>
public sealed record GateGame(string DeckA, string DeckB, int Seed, string Chaos = "")
{
    public override string ToString() =>
        $"{DeckA} vs {DeckB} seed {Seed}" + (Chaos.Length > 0 ? $" chaos {Chaos}" : "");
}

/// <summary>The outcome of one gate game: the distinct failure signatures it
/// produced (each at most once per game) and its wall time.</summary>
public sealed record GateGameResult(GateGame Game, IReadOnlyDictionary<string, string> Signatures, TimeSpan Elapsed, int Turns)
{
    /// <summary><see cref="NoChangeDetector"/> signature → how many times it happened in this game.</summary>
    public IReadOnlyDictionary<string, int> NoChange { get; init; } = new Dictionary<string, int>();

    /// <summary>"A|signature" / "B|signature" → how many of those actions the seat controlled.</summary>
    public IReadOnlyDictionary<string, int> NoChangeBySeat { get; init; } = new Dictionary<string, int>();

    /// <summary>"A" (the first deck's seat), "B", "draw" (no winner, e.g. the
    /// turn cap), or "none" when the game did not finish.</summary>
    public string Winner { get; init; } = "none";

    /// <summary>Events the game published: with the winner and turns, the
    /// game's fingerprint for replay checks.</summary>
    public long Events { get; init; }

    /// <summary>The broken invariants (#4465), report-only.</summary>
    public IReadOnlyList<InvariantViolation> Violations { get; init; } = Array.Empty<InvariantViolation>();

    /// <summary>The game's shadow of the layer engine (#4587); null when it was
    /// played without one.</summary>
    public LayerShadow? Shadow { get; init; }
}

/// <summary>
/// Runs gate games. Each game asserts (a) its game task does not fault,
/// (b) zone integrity (CR 400.1) at every step boundary, and (c) no contained
/// engine fault was reported on its flow, (d) no event handler threw (only
/// while <see cref="CaptureHandlerFaults"/> is open) and (e) no answer was
/// refused and no decision took its fallback (#4610). A failure becomes a stable
/// signature: exception type + top engine frame for faults, invariant name +
/// card name + zone pair for zone integrity, the tripped limit for a game the
/// loop safety net ended as a draw, and the last event type for a hang (a hang has
/// no frame to key on: the stuck flow's stack is not observable from here).
/// </summary>
public static class FullGameGateRunner
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    // The handler-exception hook is process-wide; each game marks its own
    // async flow so an exception is attributed to the game it came from.
    private static readonly AsyncLocal<ConcurrentDictionary<string, string>?> CurrentGame = new();

    private static readonly object HookLock = new();
    private static int _hookDepth;
    private static Action<Exception, GameEvent>? _previousHook;

    /// <summary>
    /// (d) While the returned scope is open, an exception thrown by an event
    /// handler in a gate game becomes a <c>HandlerFault|ExceptionType|top Majik
    /// frame</c> signature on that game. The bus isolates handlers and routes
    /// the exception to the process-wide GameFacade.OnEventHandlerError, which
    /// otherwise swallows it in Release and crashes the process in Debug.
    /// Attributed like contained faults, through the game's AsyncLocal (the
    /// hook runs synchronously on the publishing flow, or on a faulted async
    /// handler's continuation, which carries the same ExecutionContext).
    /// Faults on other flows go to the hook that was installed before. Scopes
    /// nest (a counter); the last one to close restores that hook.
    /// </summary>
    public static IDisposable CaptureHandlerFaults()
    {
        lock (HookLock)
        {
            if (_hookDepth++ == 0)
            {
                var previous = _previousHook = GameFacade.OnEventHandlerError;
                GameFacade.OnEventHandlerError = (ex, e) =>
                {
                    if (CurrentGame.Value is { } sigs)
                    {
                        sigs.TryAdd(Signature("HandlerFault", ex), $"{e.GetType().Name}: {ex.Message}");
                        return;
                    }
                    if (previous is not null) { previous(ex, e); return; }
#if DEBUG
                    // No previous hook: keep GameFacade's Debug default (fail loud).
                    var captured = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                    ThreadPool.QueueUserWorkItem(_ => captured.Throw());
#endif
                };
            }
        }
        return new Restore(() =>
        {
            lock (HookLock)
            {
                if (--_hookDepth == 0)
                {
                    GameFacade.OnEventHandlerError = _previousHook;
                    _previousHook = null;
                }
            }
        });
    }

    private sealed class Restore(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    /// <summary>The gate's verdict over a set of results: signatures not on
    /// <paramref name="allowList"/> (new bugs), and listed signatures that no
    /// longer occur (fixed). Same-seed games replay identically (issue 3546),
    /// so a listed signature either occurs on every run or is gone: there is
    /// no intermittent exemption.</summary>
    public static (IReadOnlyList<string> Unlisted, IReadOnlyList<string> Vanished) Evaluate(
        IEnumerable<GateGameResult> results, IReadOnlyCollection<string> allowList)
    {
        var bySignature = results
            .SelectMany(r => r.Signatures.Keys.Select(s => (Signature: s, r.Game)))
            .GroupBy(x => x.Signature)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        var unlisted = bySignature.Where(g => !allowList.Contains(g.Key))
            .Select(g => $"{g.Key} ({g.Count()} games, e.g. {g.First().Game})").ToList();
        var vanished = allowList
            .Except(bySignature.Select(g => g.Key)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return (unlisted, vanished);
    }

    /// <summary>The shadow mode's verdict over a set of results (#4587): one
    /// line per difference between the layer engine and the legacy layer system
    /// that <see cref="LayerShadowBaseline"/> does not list. The gate and the
    /// soak fail on any, chaos games included.</summary>
    public static IReadOnlyList<string> LayerShadowProblems(IEnumerable<GateGameResult> results)
    {
        // One line per (effect class, characteristic), naming the first game that showed it.
        return results.OrderBy(r => r.Game.ToString(), StringComparer.Ordinal)
            .Where(r => r.Shadow is not null)
            .SelectMany(r => LayerShadowBaseline.Unlisted(r.Shadow!.Found).Select(line => (Line: line, r.Game)))
            .DistinctBy(x => x.Line[..x.Line.IndexOf(':')])
            .Select(x => $"{x.Line} e.g. {x.Game}")
            .ToList();
    }

    /// <param name="shadow">The game's shadow of the layer engine; omitted, it
    /// has none, because the shadow about doubles a game's time: only a caller
    /// that judges what it found asks for one (the gate for the games
    /// <see cref="FullGameGateTests.IsShadowed"/> names, the invariant soak for all).</param>
    public static async Task<GateGameResult> RunAsync(GateGame game, int maxTurns, TimeSpan timeout,
        Action<GameFacade>? configure = null, Func<LayerShadow?>? shadow = null)
    {
        var sigs = new ConcurrentDictionary<string, string>();
        CurrentGame.Value = sigs;
        // (c) the contained faults of this game's flow, no other game's.
        using var contained = Majik.Core.Game.EngineDiagnostics.Collect();
        var sw = Stopwatch.StartNew();
        int turns = 0;
        var winner = "none";
        long eventCount = 0;
        NoChangeDetector? noChange = null;
        InvariantMonitor? invariants = null;
        var layerShadow = shadow?.Invoke();
        try
        {
            using var ids = DeterministicIdScope.Push(new DeterministicIdSource(game.Seed));
            invariants = new InvariantMonitor();
            var facade = GameFacade.Create(new GameSetup(
                [
                    new SeatSetup($"{game.DeckA}-A", Deck(game.DeckA)),
                    new SeatSetup($"{game.DeckB}-B", Deck(game.DeckB)),
                ],
                Repo,
                new GameOptions { Observers = layerShadow is null ? [invariants] : [invariants, layerShadow] }));
            // As the desktop client starts a game: each seat's sideboard
            // (wishboard) is filled from its deck list.
            facade.PopulateSideboard(facade.Alice, Cards(Majik.Bot.Decks.BotDeckCatalog.GetSideboard(game.DeckA)));
            facade.PopulateSideboard(facade.Bob, Cards(Majik.Bot.Decks.BotDeckCatalog.GetSideboard(game.DeckB)));
            IPlayerAgent Seat(Majik.Core.Players.Player player, string deck, char seat) => invariants.Watch(
                game.Chaos.Contains(seat)
                    ? new ChaosAgent(facade, player, unchecked(game.Seed * 31 + seat))
                    : CreateAgent(player, deck, game.Seed),
                player);
            facade.ReplaceAliceAgent(Seat(facade.Alice, game.DeckA, 'A'));
            facade.ReplaceBobAgent(Seat(facade.Bob, game.DeckB, 'B'));
            var players = new[] { facade.Alice, facade.Bob };
            noChange = new NoChangeDetector(facade);
            configure?.Invoke(facade);

            // A runaway game the engine's LoopSafetyNet ended as a draw
            // (CR 104.4b): keyed on the limit that tripped (a stack-depth trip
            // carries 0 actions). The message names the turn, so it is detail.
            facade.EventBus.Subscribe<LoopSafetyNetTrippedEvent>(e =>
                sigs.TryAdd($"Draw|LoopSafetyNet|{(e.ActionsThisStep > 0 ? "ActionsPerStep" : "StackDepth")}", e.Message));

            // (b) CR 400.1 at every step boundary. A read-only walk of the zones.
            string lastEvent = "";
            int lastTurn = 0;
            string lastDetail = "";
            facade.EventBus.SubscribeAll(e =>
            {
                eventCount++;
                lastEvent = e.GetType().Name; // a hang's signature (no stack of the stuck flow is available)
                if (e is Majik.Core.Domain.DomainEvents.StateBasedActionExecutedEvent sba) lastDetail = sba.ActionDescription;
                if (e is TurnStartedEvent ts) lastTurn = ts.TurnNumber;
                if (e is not StepStartedEvent) return;
                foreach (var d in ZoneIntegrity.FindDuplicates(players))
                    sigs.TryAdd(d.Signature, $"{d.FirstZone} and {d.SecondZone}");
            });

            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await facade.StartFullGameAsync(firstPlayerSlot: Majik.Bot.BotSeat.FirstPlayerSlot(game.Seed), maxTurns: maxTurns,
                    ct: cts.Token, rng: new GameRandom(game.Seed)).ConfigureAwait(false);
                var result = await facade.FullGameTask!.ConfigureAwait(false);
                turns = result.TurnsPlayed;
                winner = result.Winner is null ? "draw" : ReferenceEquals(result.Winner, facade.Alice) ? "A" : "B";
                // The engine can absorb the cancellation and end the game with
                // a normal result; a game that needed the timeout is still a hang.
                if (cts.IsCancellationRequested) sigs.TryAdd($"Timeout|{lastEvent}", $"{game} exceeded {timeout.TotalSeconds:F0}s on turn {lastTurn} after {eventCount} events; last: {lastDetail}");
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                sigs.TryAdd($"Timeout|{lastEvent}", $"{game} exceeded {timeout.TotalSeconds:F0}s on turn {lastTurn} after {eventCount} events; last: {lastDetail}");
            }
            catch (Exception ex)
            {
                // (a) the game task faulted.
                sigs.TryAdd(Signature("GameFault", ex), ex.Message);
            }
            foreach (var d in ZoneIntegrity.FindDuplicates(players))
                sigs.TryAdd(d.Signature, $"{d.FirstZone} and {d.SecondZone}");
            // A game that timed out may still be running: leave its state alone.
            if (facade.FullGameTask is { IsCompleted: true })
            {
                invariants.GameEnded();
                layerShadow?.Check();
            }
            // (e) #4610 — every answer is one its decision allows, and no
            // decision is left to its fallback: a bot, and the chaos seat,
            // answer every question put to them.
            foreach (var (signature, detail) in invariants.UnansweredOrRefused) sigs.TryAdd(signature, detail);
        }
        catch (Exception ex)
        {
            // Setup itself threw (deck build / Create).
            sigs.TryAdd(Signature("SetupFault", ex), ex.Message);
        }
        finally
        {
            CurrentGame.Value = null;
        }
        foreach (var fault in contained.Faults)
        {
            // Recorded as a Draw signature from the event above; the exception
            // is built, not thrown, so it has no frame to key on.
            if (fault.Exception is LoopSafetyNetException) continue;
            sigs.TryAdd(Signature("ContainedFault", fault.Exception), $"{fault.Context}: {fault.Exception.Message}");
        }
        sw.Stop();
        return new GateGameResult(game, new Dictionary<string, string>(sigs), sw.Elapsed, turns)
        {
            NoChange = noChange?.Counts ?? new Dictionary<string, int>(),
            NoChangeBySeat = noChange?.SeatCounts ?? new Dictionary<string, int>(),
            Winner = winner,
            Events = eventCount,
            Violations = invariants?.Violations ?? Array.Empty<InvariantViolation>(),
            Shadow = layerShadow,
        };
    }

    /// <summary>The gate's bot for one seat: the bot a player meets in the
    /// desktop client (<see cref="Majik.Bot.BotSeat"/>, #3849).</summary>
    public static Majik.Bot.BotPlayerAgent CreateAgent(Majik.Core.Players.Player player, string deck, int seed) =>
        Majik.Bot.BotSeat.Create(player, deck, seed);

    private static List<ICard> Deck(string archetype) => Cards(Majik.Bot.Decks.BotDeckCatalog.Get(archetype));

    private static List<ICard> Cards(IReadOnlyList<string> names) =>
        names.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)
                ?? throw new InvalidOperationException($"not in seed: {n}")))
            .ToList();

    /// <summary>"kind|ExceptionType|top engine frame". The message is left out:
    /// it carries per-game ids and would make the signature unstable.</summary>
    public static string Signature(string kind, Exception ex)
    {
        while (ex is AggregateException { InnerException: { } inner }) ex = inner;
        while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner2 }) ex = inner2;
        return $"{kind}|{ex.GetType().Name}|{TopEngineFrame(ex)}";
    }

    /// <summary>The first stack frame inside Majik (not this harness),
    /// with async state machines and closures folded back to their method.</summary>
    public static string TopEngineFrame(Exception ex)
    {
        foreach (var frame in Majik.Core.Game.EngineDiagnostics.Origin(ex).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (method is null || type is null) continue;
            var name = method.Name;
            // <Method>d__12.MoveNext / <>c__DisplayClass.<Method>b__0 → Type.Method
            while (type.Name.StartsWith('<') && type.DeclaringType is { } outer)
            {
                if (!type.Name.StartsWith("<>")) name = Between(type.Name);
                type = outer;
            }
            if (name.StartsWith('<')) name = Between(name);
            var full = type.FullName ?? type.Name;
            if (!full.StartsWith("Majik.", StringComparison.Ordinal)) continue;
            if (full.StartsWith("Majik.Bot.Tests", StringComparison.Ordinal)) continue;
            return $"{full}.{name}";
        }
        return "<no engine frame>";
    }

    private static string Between(string s)
    {
        int a = s.IndexOf('<'), b = s.IndexOf('>');
        return a >= 0 && b > a + 1 ? s.Substring(a + 1, b - a - 1) : s;
    }
}
