using System.Text.Json.Serialization;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;

namespace Majik.Core.Api;

/// <summary>
/// Full save record — current state DTO plus the append-only action log AND
/// the deterministic-reconstruction inputs (RNG seed + seat ids + an
/// instance-id → card-name map). Sufficient to reconstitute the game via
/// <see cref="GameFacade.FromSnapshot"/>: a fresh facade with the SAME
/// <see cref="Seed"/> + a fresh logical clock, fast-forwarded by re-applying
/// every <see cref="LoggedCommand"/> through the submit path with event
/// fan-out suppressed.
///
/// <para>Replay is STRUCTURAL, not id-identical: the rebuilt facade mints new
/// nondeterministic Guids (card instance ids, player ids, ability/stack ids),
/// so the logged commands' verbatim ids are rebound at replay time —
/// <see cref="SeatIds"/> maps each command's
/// <see cref="GameCommand.PlayerId"/> back to a seat, and
/// <see cref="InstanceNames"/> maps each logged card instance id to its card
/// name so the rebuilt facade can resolve the equivalent live card. Full
/// id-identical replay (for client-facing rehydration) still needs the
/// deferred id-reseeding step; structural equivalence is sufficient here.</para>
/// </summary>
public sealed record GameSnapshot(
    GameStateDto State,
    IReadOnlyList<LoggedCommand> Log,
    // PLAN 08 / Phase 29.x — the pinned per-game RNG seed (Match.gameSeed,
    // GameRandom.Seed). Re-applied to a fresh GameRandom in FromSnapshot so
    // shuffles / coin flips / dice replay identically. Defaults to 0 so a
    // snapshot serialized before the seed plumbing still deserializes.
    int Seed = 0,
    // The player ids at capture time, in seat order. FromSnapshot rebinds each
    // logged command's PlayerId to the same seat of the rebuilt facade. Null
    // for a snapshot saved before seats were a list (see AliceId / BobId).
    IReadOnlyList<Guid>? SeatIds = null,
    // Map of every card instance id that appeared in the action log (in a
    // command's ids) → that card's name at capture time. FromSnapshot uses it
    // to translate id-bearing commands (PlayLand / Cast / DeclareAttackers /
    // target / mana picks …) onto the rebuilt facade's live cards by name +
    // position. Null/empty for legacy snapshots and id-free command logs.
    IReadOnlyDictionary<Guid, string>? InstanceNames = null,
    IReadOnlyDictionary<Guid, Majik.Core.Game.ReplayInstanceKey>? InstanceKeys = null)
{
    /// <summary>Read from a two-seat snapshot saved before <see cref="SeatIds"/>;
    /// never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid AliceId { get; init; }

    /// <summary>See <see cref="AliceId"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid BobId { get; init; }

    /// <summary>The ids in seat order, from whichever the snapshot carries;
    /// empty when it carries none.</summary>
    internal IReadOnlyList<Guid> OriginalSeatIds =>
        SeatIds ?? (AliceId == default && BobId == default ? [] : [AliceId, BobId]);
}

public sealed record LoggedCommand(DateTime At, GameCommand Command, IReadOnlyList<ReplayOperand>? Operands = null,
    ReplayOffer? OfferedChoice = null, IReadOnlyList<ReplayReference>? References = null);

/// <summary>An accepted non-card operand and its ordinal among equivalent offers on that source.</summary>
public sealed record ReplayReference(string Field, int Position, string Kind, Majik.Core.Game.ReplayInstanceKey? Source,
    int? Incarnation, int Ordinal);

/// <summary>The meaning of an accepted option. The rebuilt prompt supplies the current wire ID.</summary>
public sealed record ReplayOffer(string Kind, int? Ordinal, string? Cost = null, string? Zone = null);

/// <summary>Trusted binding captured for a card operand of an accepted command.</summary>
public sealed record ReplayOperand(string Field, int Position, Majik.Core.Game.ReplayInstanceKey Key, int ZoneChangeCount);
