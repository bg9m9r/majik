using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Payments;

/// <summary>
/// Who pays, and the game services a payment reads and writes through: the
/// layers (CR 305.6: a land's mana abilities as they are now) and the event
/// bus each activated mana ability is announced on (CR 605).
/// </summary>
/// <param name="Payer">The player paying.</param>
/// <param name="Layers">The game's continuous effects; null: printed abilities
/// (a harness without layers).</param>
/// <param name="Bus">Where the payment's events go; null: none.</param>
public sealed record PaymentContext(Player Payer, ContinuousEffectsService? Layers = null, IEventBus? Bus = null)
{
    internal Decisions.IDecisions? Decisions { get; init; }

    /// <summary>The permanent the cost itself taps (an
    /// activated ability's own source, CR 602.2b): it makes no mana for this
    /// cost.</summary>
    public ICard? Exclude { get; init; }

    /// <summary>The context of <paramref name="payer"/>'s own game.</summary>
    public static PaymentContext For(Player payer)
    {
        ArgumentNullException.ThrowIfNull(payer);
        return new PaymentContext(payer, ContinuousEffectsServiceProvider.Get(payer), payer.Bus);
    }

    /// <summary>The search that chooses sources and abilities, and the
    /// probes an offer asks of it. This is the one place it is
    /// constructed.</summary>
    public ManaPaymentResolver Search => new(Layers, Bus);
}

/// <summary>
/// What <see cref="Payment.Validate"/> found: nothing, or why the plan does
/// not pay the cost.
/// </summary>
/// <param name="Problem">Why the mana of the plan does not pay; null: it does.</param>
/// <param name="Unpayable">Why a component that is not mana (an additional
/// cost, the alternative cost) cannot be paid; null: each can.</param>
public readonly record struct PaymentCheck(ManaPaymentProblem? Problem, string? Unpayable = null)
{
    /// <summary>The plan pays the cost.</summary>
    public static PaymentCheck Valid => default;

    public bool IsValid => Problem is null && Unpayable is null;

    /// <summary>The reason, for a message; null when valid.</summary>
    public string? Text => Problem?.Text ?? Unpayable;
}

/// <summary>
/// What <see cref="Payment.ExecuteAsync"/> did.
/// </summary>
/// <param name="Paid">The whole cost was paid.</param>
/// <param name="Failure">Why not, for a message; null when paid.</param>
/// <param name="Check">The validation the payment ran first.</param>
/// <param name="Spent">The units of mana spent.</param>
/// <param name="Produced">Each mana ability activated and the mana it made.</param>
public sealed record PaymentReceipt(
    bool Paid,
    string? Failure,
    PaymentCheck Check,
    IReadOnlyList<Mana.ManaUnit> Spent,
    IReadOnlyList<(Abilities.IManaAbility Ability, ValueObjects.ManaCost Produced)> Produced)
{
    /// <summary>CR 732.1 — the payment failed after mana abilities were
    /// activated for it, and they were reversed.</summary>
    public bool Reversed { get; init; }

    /// <summary>Object selections recorded after the full payment succeeded (CR 118.3).</summary>
    public ImmutableArray<PaidObjectCost> PaidObjects { get; init; } = [];

    /// <summary>The mana abilities activated for the payment, to reverse
    /// when the action it paid for is reversed (CR 732.1).</summary>
    internal ProducedMana? Mana { get; init; }

    /// <summary>
    /// CR 702.44b — how many mana of each colour were spent (colourless mana
    /// is no colour's). Only positive counts appear.
    /// </summary>
    public IReadOnlyDictionary<ValueObjects.ManaColor, int> ColorCounts
    {
        get
        {
            var counts = new Dictionary<ValueObjects.ManaColor, int>(5);
            foreach (var unit in Spent)
            {
                if (unit.Color == ValueObjects.ManaColor.Colorless) continue;
                counts[unit.Color] = counts.GetValueOrDefault(unit.Color) + 1;
            }
            return counts;
        }
    }
}
