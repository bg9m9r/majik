using System.Text.Json.Serialization;
using Majik.Core.Api.Commands;
using Majik.Core.Game;

namespace Majik.Core.Api;

/// <summary>
/// Append-only host input log of a <see cref="GameFacade"/>.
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
            return _actions.Take(count).Select(a => new LoggedCommand(a.At, a.Command, a.Operands, a.OfferedChoice, a.References)
                { TriggerEntries = a.TriggerEntries }).ToArray();
    }

    public void Append(GameCommand command) => Append(command, null);

    internal void Append(GameCommand command, IReadOnlyList<ReplayOperand>? operands,
        ReplayOffer? offeredChoice = null, IReadOnlyList<ReplayReference>? references = null,
        IReadOnlyList<ReplayTriggerEntry>? triggerEntries = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_actions)
            _actions.Add(new LoggedAction(DateTime.UtcNow, command, operands, offeredChoice, references)
                { TriggerEntries = triggerEntries });
    }

    internal void AppendDeparture(DepartureInput input) => Append(new LoggedDeparture(input));

    public sealed record LoggedAction(DateTime At,
        [property: JsonConverter(typeof(LoggedCommandConverter))] GameCommand Command, IReadOnlyList<ReplayOperand>? Operands = null,
        ReplayOffer? OfferedChoice = null, IReadOnlyList<ReplayReference>? References = null)
    {
        internal IReadOnlyList<ReplayTriggerEntry>? TriggerEntries { get; init; }
    }
}
