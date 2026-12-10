using Majik.Core.Api.Commands;

namespace Majik.Core.Api;

/// <summary>
/// Append-only log of every command submitted to a <see cref="GameFacade"/>.
/// Paired with the seeded <see cref="Majik.Core.Random.GameRandom"/> and the
/// initial game options, this log is sufficient to deterministically replay
/// a game (Phase 29 first cut).
/// </summary>
public sealed class ActionLog
{
    private readonly List<LoggedAction> _actions = new();

    public IReadOnlyList<LoggedAction> Actions { get { lock (_actions) return _actions.ToArray(); } }
    public int Count { get { lock (_actions) return _actions.Count; } }

    internal IReadOnlyList<LoggedCommand> Through(int count)
    {
        lock (_actions)
            return _actions.Take(count).Select(a => new LoggedCommand(a.At, a.Command, a.Operands)
                { TriggerEntries = a.TriggerEntries }).ToArray();
    }

    public void Append(GameCommand command) => Append(command, null);

    internal void Append(GameCommand command, IReadOnlyList<ReplayOperand>? operands,
        IReadOnlyList<ReplayTriggerEntry>? triggerEntries = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_actions) _actions.Add(new LoggedAction(DateTime.UtcNow, command, operands) { TriggerEntries = triggerEntries });
    }

    public sealed record LoggedAction(DateTime At, GameCommand Command, IReadOnlyList<ReplayOperand>? Operands = null)
    {
        internal IReadOnlyList<ReplayTriggerEntry>? TriggerEntries { get; init; }
    }
}
