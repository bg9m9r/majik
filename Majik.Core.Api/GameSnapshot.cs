using System.Text.Json;
using System.Text.Json.Serialization;
using Majik.Core.Game;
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
/// <para>Host-only. <see cref="SeatIds"/> identifies the original seats. Accepted card operands
/// carry the physical key and zone incarnation needed to select the same object from a fresh
/// prompt. Saves predating <see cref="InstanceKeys"/> use <see cref="InstanceNames"/>.</para>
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
    IReadOnlyDictionary<Guid, Majik.Core.Game.ReplayInstanceKey>? InstanceKeys = null,
    int? StartingSeat = null)
{
    /// <summary>Engine build recorded at capture. Missing on older saves.</summary>
    public string? EngineBuildId { get; init; }

    /// <summary>Compiler-assigned module IDs cover the rules, embedded pool and replay implementation.</summary>
    public static string CurrentEngineBuildId { get; } =
        $"{typeof(Majik.Core.Game.Game).Module.ModuleVersionId:N}/{typeof(GameFacade).Module.ModuleVersionId:N}";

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

public sealed record LoggedCommand(DateTime At,
    [property: JsonConverter(typeof(LoggedCommandConverter))] GameCommand Command, IReadOnlyList<ReplayOperand>? Operands = null,
    ReplayOffer? OfferedChoice = null, IReadOnlyList<ReplayReference>? References = null)
{
    /// <summary>Host-only trigger identities, in the order the player submitted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReplayTriggerEntry>? TriggerEntries { get; init; }
}

/// <summary>Host log only. Never a wire command or an answer to a prompt.</summary>
public sealed record LoggedDeparture(DepartureInput Input) : GameCommand;

// Only the two log properties opt in. Ordinary commands keep the wire
// polymorphism and caller options, including the original "$type" tag.
internal sealed class LoggedCommandConverter : JsonConverter<GameCommand>
{
    public override GameCommand Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var probe = reader;
        if (probe.TokenType != JsonTokenType.StartObject || !probe.Read()
            || probe.TokenType != JsonTokenType.PropertyName || !probe.ValueTextEquals("$departure"))
            return JsonSerializer.Deserialize<GameCommand>(ref reader, options)!;

        reader = probe;
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        var input = JsonSerializer.Deserialize<DepartureInput>(ref reader, options);
        if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject) throw new JsonException();
        return new LoggedDeparture(input);
    }

    public override void Write(Utf8JsonWriter writer, GameCommand value, JsonSerializerOptions options)
    {
        if (value is not LoggedDeparture marker)
        {
            JsonSerializer.Serialize(writer, value, options);
            return;
        }
        writer.WriteStartObject();
        writer.WritePropertyName("$departure");
        JsonSerializer.Serialize(writer, marker.Input, options);
        writer.WriteEndObject();
    }
}

/// <summary>An accepted non-card operand and its ordinal among equivalent offers on that source.</summary>
public sealed record ReplayReference(string Field, int Position, string Kind, Majik.Core.Game.ReplayInstanceKey? Source,
    int? Incarnation, int Ordinal);

/// <summary>The meaning of an accepted option. The rebuilt prompt supplies the current wire ID.</summary>
public sealed record ReplayOffer(string Kind, int? Ordinal, string? Cost = null, string? Zone = null);

/// <summary>One firing, identified within its physical source or by exact wire ID.</summary>
public sealed record ReplayTriggerEntry(Majik.Core.Game.ReplayInstanceKey? Source, int? Incarnation, int? CreationSlot,
    int Occurrence, Guid? ExactId = null);

/// <summary>Trusted binding captured for a card operand of an accepted command.</summary>
public sealed record ReplayOperand(string Field, int Position, Majik.Core.Game.ReplayInstanceKey Key, int ZoneChangeCount,
    int? AbilityIndex = null);
