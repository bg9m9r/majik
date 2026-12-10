using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Majik.Core.CardText;
using Majik.Core.Game;
using Majik.TestSupport.Blocking;
using Xunit;
using Xunit.Sdk;

namespace Majik.TestSupport;

/// <summary>Runs the games a modal claim cites so table generation can check the claim against resolution.</summary>
public sealed class ModalProofReplay
{
    private static readonly AsyncLocal<Action<ModalResolution>?> Observer = new();
    private readonly Dictionary<(MethodInfo Method, DataAttribute? Case), IReadOnlyList<ModalResolution>> _games = new();

    /// <summary>Attaches the active replay's observer to a game built by a test harness.</summary>
    public static void Observe(Majik.Core.Game.Game game) => game.ObserveModalResolution = Observer.Value;

    public void Verify(string card, IReadOnlyList<PrintedLine> lines, PrintedLine line, LineProofClaim claim,
        int? seats = null)
    {
        var method = claim.Method ?? throw new InvalidOperationException(
            $"{card} line {line.Number}: {claim.Test} has no game to replay for its modal claim.");
        var key = (method, claim.Case);
        if (!_games.TryGetValue(key, out var games))
            _games.Add(key, games = Run(method, claim.Case, claim.Test));
        if (claim.IsRestrictionCheck) return;

        var modeCount = line.Parts.Count - 1;
        if (lines.Count(other => other.IsModal && other.Face == line.Face && other.Parts.Count == line.Parts.Count) != 1)
            throw new InvalidOperationException($"{card} line {line.Number}: the game cannot identify this modal line uniquely.");

        var played = games
            .Where(game => game.Face == (line.Face ?? card) && game.ModeCount == modeCount
                && (seats is null || game.Seats == seats))
            .SelectMany(game => game.Modes)
            .Select(mode => mode + 1)
            .ToHashSet();
        var missing = claim.Modes.Except(played).Order().ToArray();
        if (missing.Length != 0 || played.Count == 0)
        {
            var detail = missing.Length == 0 ? "the modal line" : $"mode(s) {string.Join(", ", missing)}";
            var table = seats is null ? "" : $" at {seats} seats";
            throw new InvalidOperationException(
                $"{card} line {line.Number}: {claim.Test} did not resolve {detail}{table}.");
        }
    }

    private static IReadOnlyList<ModalResolution> Run(MethodInfo method, DataAttribute? which, string test)
    {
        if (method.GetCustomAttribute<FactAttribute>() is not { Skip: null } fact)
            throw new InvalidOperationException($"{test}: a modal proof must be a test that runs.");
        if (method.ReturnType == typeof(void) && method.IsDefined(typeof(AsyncStateMachineAttribute)))
            throw new InvalidOperationException($"{test}: an async modal proof must return a task.");
        var cases = fact is TheoryAttribute
            ? (which is null ? method.GetCustomAttributes<DataAttribute>() : [which])
                .Where(data => data.Skip is null).SelectMany(data => data.GetData(method)).ToArray()
            : new[] { Array.Empty<object>() };
        if (cases.Length == 0)
            throw new InvalidOperationException($"{test}: a modal proof needs a runnable theory case.");

        var results = new ConcurrentQueue<ModalResolution>();
        var type = method.DeclaringType!;
        var hooks = type.Assembly.GetCustomAttributes<BeforeAfterTestAttribute>()
            .Concat(type.GetCustomAttributes<BeforeAfterTestAttribute>())
            .Concat(method.GetCustomAttributes<BeforeAfterTestAttribute>())
            .ToArray();
        Task.Run(async () =>
        {
            Observer.Value = results.Enqueue;
            foreach (var arguments in cases)
                await RunCaseAsync(method, arguments, hooks, test).ConfigureAwait(false);
        }).Sync();
        return results.ToArray();
    }

    private static async Task RunCaseAsync(MethodInfo method, object[] arguments,
        IReadOnlyList<BeforeAfterTestAttribute> hooks, string test)
    {
        var instance = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType!);
        var started = new Stack<BeforeAfterTestAttribute>();
        try
        {
            if (instance is IAsyncLifetime lifetime)
                await lifetime.InitializeAsync().ConfigureAwait(false);
            foreach (var hook in hooks)
            {
                hook.Before(method);
                started.Push(hook);
            }
            switch (method.Invoke(instance, arguments))
            {
                case Task task:
                    await task.ConfigureAwait(false);
                    break;
                case ValueTask task:
                    await task.ConfigureAwait(false);
                    break;
                case null when method.ReturnType == typeof(void):
                    break;
                default:
                    throw new InvalidOperationException($"{test}: unsupported modal proof return type.");
            }
        }
        finally
        {
            try
            {
                foreach (var hook in started) hook.After(method);
            }
            finally
            {
                if (instance is IAsyncLifetime lifetime) await lifetime.DisposeAsync().ConfigureAwait(false);
                if (instance is IDisposable disposable) disposable.Dispose();
            }
        }
    }
}
