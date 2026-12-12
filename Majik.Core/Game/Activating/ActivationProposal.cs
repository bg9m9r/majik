using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game.Proposals;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Game.Activating;

/// <summary>
/// CR 602.2 — an ability a player proposes to activate, with what each lettered
/// step has filled in (CR 602.2b follows 601.2b-i).
/// </summary>
internal sealed record ActivationProposal : IPayingProposal
{
    // ── What is proposed ────────────────────────────────────────────────

    public required Player Activator { get; init; }

    public required Activatable What { get; init; }

    /// <summary>Who pays, in which game.</summary>
    public required PaymentContext Payer { get; init; }

    // ── CR 602.2a ───────────────────────────────────────────────────────

    /// <summary>The object whose ability it is, as it was before any cost
    /// moved it (CR 113.7a).</summary>
    public ObjectRef? SourceObject { get; init; }

    // ── CR 601.2b-d ─────────────────────────────────────────────────────

    /// <summary>The activation cost, with the announced X.</summary>
    public int? X { get; init; }

    public IReadOnlyList<ICost> Costs { get; init; } = Array.Empty<ICost>();

    public IReadOnlyList<IReadOnlyList<object>> Targets { get; init; } = Array.Empty<IReadOnlyList<object>>();

    public IReadOnlyList<DamageAllocation>? Division { get; init; }

    // ── CR 601.2f-h ─────────────────────────────────────────────────────

    /// <summary>The total cost, locked in.</summary>
    public TotalCost? ToPay { get; init; }

    public PaymentContext? Context { get; init; }

    public PaymentPlan Plan { get; init; } = PaymentPlan.Empty;

    public ProducedMana? Mana { get; init; }

    public ImmutableArray<PaidObjectCost> PaidObjects { get; init; } = [];

    /// <summary>The chosen objects as stack-object targets.</summary>
    public static IReadOnlyList<ITarget> Wrapped(IReadOnlyList<IReadOnlyList<object>> chosen) =>
        chosen.SelectMany(slot => slot).Select(Target.Wrap).OfType<Target>().ToList<ITarget>();
}
