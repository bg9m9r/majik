using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2 — a spell a player proposes to cast, with what each lettered step
/// has filled in. A stage takes the proposal and returns it with its own step's
/// choices.
/// </summary>
internal sealed record CastProposal : Proposals.IPayingProposal
{
    // ── What is proposed ────────────────────────────────────────────────

    public required Player Caster { get; init; }

    public required ICard Card { get; init; }

    public required SpellDefinition Definition { get; init; }

    /// <summary>The alternative cost paid rather than the mana cost (CR 118.9); null: the mana cost.</summary>
    public IAlternativeCost? Alternative { get; init; }

    /// <summary>The additional costs the cast was proposed with (a kicker,
    /// buyback). The ones the spell itself prints join them at CR 601.2b.</summary>
    public IReadOnlyList<IAdditionalCost> Offered { get; init; } = Array.Empty<IAdditionalCost>();

    /// <summary>How it is paid; null: a harness's cast, which is asked and charged no mana.</summary>
    public CastPayment? Payment { get; init; }

    /// <summary>CR 117.1a — a player with priority casts it, so it keeps the
    /// card's timing. False for a spell an effect lets be cast while it
    /// resolves (cascade, suspend; CR 608.2g), which its dispatcher says
    /// explicitly (<c>SpellCastFlow.CastAsync(byEffect:)</c>); never
    /// inferred from the payment (#5142).</summary>
    public bool WithPriority { get; init; }

    /// <summary>CR 608.2g — an effect makes this cast while it resolves: the
    /// card's timing does not apply.</summary>
    public bool WhileResolving { get; init; }

    /// <summary>CR 118.9a — that effect casts it without paying its mana cost,
    /// so no other alternative cost can be paid.</summary>
    public bool WithoutPayingManaCost { get; init; }

    /// <summary>An X the effect that casts the spell fixes (CR 107.3b: 0 for a free cast).</summary>
    public int? FixedX { get; init; }

    // ── CR 601.2a ───────────────────────────────────────────────────────

    /// <summary>The zone the card is cast from.</summary>
    public ZoneType From { get; init; }

    // ── CR 601.2b ───────────────────────────────────────────────────────

    /// <summary>Every additional cost of the cast. The one list each later
    /// total and the payment read.</summary>
    public ImmutableList<IAdditionalCost> Additional { get; init; } = ImmutableList<IAdditionalCost>.Empty;

    /// <summary>The opponent promised the gift (CR 702.174); null: none.</summary>
    public Player? GiftRecipient { get; init; }

    public IReadOnlyList<int> Modes { get; init; } = Array.Empty<int>();

    public int? X { get; init; }

    // ── CR 601.2c-d ─────────────────────────────────────────────────────

    public IReadOnlyList<IReadOnlyList<object>> Targets { get; init; } = Array.Empty<IReadOnlyList<object>>();

    public IReadOnlyList<DamageAllocation>? Division { get; init; }

    // ── CR 601.2f ───────────────────────────────────────────────────────

    /// <summary>The total cost, locked in.</summary>
    public TotalCost? Total { get; init; }

    // ── CR 601.2g ───────────────────────────────────────────────────────

    public PaymentContext? Context { get; init; }

    /// <summary>The cost as it is paid: <see cref="Total"/>, or its components
    /// alone for a harness's cast.</summary>
    public TotalCost? ToPay { get; init; }

    public PaymentPlan Plan { get; init; } = PaymentPlan.Empty;

    /// <summary>The mana abilities activated for it.</summary>
    public ProducedMana? Mana { get; init; }

    public ImmutableArray<PaidObjectCost> PaidObjects { get; init; } = [];

    // ── CR 601.2i ───────────────────────────────────────────────────────

    public Spells.Spell? Spell { get; init; }
}
