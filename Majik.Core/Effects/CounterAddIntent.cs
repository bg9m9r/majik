using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614.1c — "would-place-counters" intent. Effects like Hardened Scales
/// ("If one or more +1/+1 counters would be put on a creature you control,
/// that many plus one +1/+1 counters are put on it instead") are
/// <see cref="CounterAmountReplacement{TIntent}"/>s over this: their effect puts
/// the modified <see cref="Amount"/> instead (CR 614.16). Callers route counter placement
/// through <see cref="ReplacementBus"/> first, then commit by adding to
/// the permanent's <see cref="Permanent.Counters"/>.
///
/// <para>
/// CR 122.6 — the counters a permanent enters the battlefield with are also
/// "put" on it, so they are offered to the same replacements
/// (<see cref="Majik.Core.Services.EntryCounters"/>). Such an intent carries
/// <see cref="EnteringController"/>: the permanent is not on the battlefield
/// yet, and CR 614.12 says to look at it as it would exist there. Replacements
/// read <see cref="TargetController"/> and <see cref="TargetOnBattlefield"/>
/// instead of the target's live controller and zone so they see it that way.
/// </para>
/// </summary>
public sealed record CounterAddIntent(
    Permanent Target,
    CounterType Type,
    int Amount) : ICounterPlacementIntent<CounterAddIntent>
{
    /// <inheritdoc />
    public CounterAddIntent WithAmount(int amount, bool byEffect) => this with { Amount = amount, ByEffect = byEffect };

    Player? IReplaceableEvent.AffectedPlayer => TargetController ?? Target.Owner;

    string IReplaceableEvent.Outcome => Describe(Amount);

    string IReplaceableEvent.CancelledOutcome => Describe(0);

    int IReplaceableEvent.Preference => CounterWording.Preference(Type, Amount);

    private string Describe(int amount) => IsEntering
        ? $"{Target.Name} enters with {CounterWording.Counted(amount, Type)}"
        : $"{CounterWording.Counted(amount, Type)} {(amount == 1 ? "is" : "are")} put on {Target.Name}";

    /// <summary>CR 614.16 — an effect puts these counters: a resolving spell
    /// or ability, or another replacement effect (what a permanent enters
    /// with). False for a cost and for the result of damage (CR 120.3d), which
    /// "if an effect would put" replacements (Doubling Season) leave alone.</summary>
    public bool ByEffect { get; init; } = true;

    /// <summary>CR 122.1, 122.6 — the player who puts these counters, for the
    /// replacements that read "if you would put" (Innkeeper's Talent) and "if an
    /// opponent would put": the controller of the spell or ability that
    /// resolves and puts them, the player a permanent enters under for the
    /// counters it enters with, the player who pays a cost that puts them, the
    /// controller of an infect or wither source that deals the damage. Null
    /// when nothing names one (a bare unit test with no game).</summary>
    public Player? PutBy { get; init; }

    /// <summary>CR 122.6 / 614.12 — set when these are the counters
    /// <see cref="Target"/> enters the battlefield with: the player it enters
    /// under the control of. Null for counters put on a permanent already on
    /// the battlefield.</summary>
    public Player? EnteringController { get; init; }

    /// <summary>True when these are counters the permanent enters with
    /// (CR 122.6).</summary>
    public bool IsEntering => EnteringController != null;

    /// <summary>The controller of the permanent receiving the counters — as it
    /// will exist on the battlefield when it is entering (CR 614.12).</summary>
    public Player? TargetController => EnteringController ?? Target.Controller;

    /// <summary>True when the permanent receiving the counters is on the
    /// battlefield, or is entering it (CR 614.12).</summary>
    public bool TargetOnBattlefield => IsEntering || Target.Zone == ZoneType.Battlefield;
}

/// <summary>
/// The card a replacement effect comes from, for naming it when a player
/// orders replacements (CR 616.1). Optional: a replacement whose
/// <see cref="IReplacementEffect{TIntent}.Tag"/> is its card needs nothing.
/// </summary>
public interface IReplacementSource
{
    /// <summary>The card the replacement comes from, when it has one.</summary>
    ICard? Source => null;

    /// <summary>What a player choosing among replacements reads for it
    /// (CR 616.1).</summary>
    string? SourceName => Source?.Name;
}
