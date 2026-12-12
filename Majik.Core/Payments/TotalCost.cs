using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// CR 601.2f — the total cost of a spell, locked in: the mana cost or the
/// alternative cost, plus additional costs and cost increases, less cost
/// reductions (CR 118.7 to 118.9). "If the total cost includes a mana payment
/// ... the total cost becomes locked in. If effects would change the total
/// cost after this time, they have no effect."
/// <para>It is a value: making one pays nothing. The costs that make it up
/// (an alternative cost, each additional cost, what delve, improvise and
/// convoke pay) are its components, and <see cref="Payment.Execute"/> is what
/// pays them, against a <see cref="PaymentPlan"/> that
/// <see cref="Payment.Validate"/> accepted.</para>
/// <para>The mana of the total comes from the one calculation,
/// <see cref="CostReduction.TotalCost"/>; a cost that is added to a spell's
/// total (a kicker, the commander tax of CR 903.8) is one of the additional
/// costs that calculation reads.</para>
/// </summary>
public sealed record TotalCost
{
    private TotalCost()
    {
    }

    /// <summary>The mana of the total cost, with X, increases, reductions and
    /// minimums applied (CR 601.2f).</summary>
    public ManaCost Mana { get; private init; } = ManaCost.Zero;

    /// <summary>CR 702.66a, 702.51a, 702.126a — what pays part of the total
    /// with something other than mana, each object for one mana of it: delve's
    /// exiled cards, the permanents improvise and convoke tap. Not a change of
    /// the total (CR 702.66b).</summary>
    public ImmutableArray<IPaysPartOfTotal> PaidAnotherWay { get; private init; } = [];

    /// <summary>The mana left to pay with mana, once
    /// <see cref="PaidAnotherWay"/> has paid its part. A Phyrexian symbol is
    /// still in it: the plan says whether mana or life pays it (CR 107.4f).</summary>
    public ManaCost ManaToPay { get; private init; } = ManaCost.Zero;

    /// <summary>The parts of a cost that is no spell's which are not mana
    /// (CR 602.2b, 118.3): an activated ability's tap, sacrifice, discard,
    /// life or counters, a ward's or a resolution-time cost's. Each with what
    /// it takes already chosen; <see cref="Payment.Execute"/> pays them, in
    /// this order. A spell's are <see cref="Additional"/> and
    /// <see cref="Alternative"/>.</summary>
    public ImmutableArray<ICost> Parts { get; private init; } = [];

    /// <summary>The additional costs of the cast (CR 118.8), each with what it
    /// takes already chosen. Mana they add is in <see cref="Mana"/>.</summary>
    public ImmutableArray<IAdditionalCost> Additional { get; private init; } = [];

    /// <summary>The alternative cost paid rather than the mana cost
    /// (CR 118.9); null: the mana cost. Its mana is in <see cref="Mana"/>.</summary>
    public IAlternativeCost? Alternative { get; private init; }

    /// <summary>CR 106.6 — what the mana is spent on: the spell, with what the
    /// same cast's other costs use withheld from its mana abilities
    /// (<see cref="CastSpend"/>). <see cref="ManaSpendContext.None"/> for a
    /// cost that is neither a spell's nor an ability's.</summary>
    public ManaSpendContext Spend { get; private init; } = ManaSpendContext.None;

    /// <summary>CR 609.4b — the payer may spend mana as though it were mana of
    /// any colour on this cost.</summary>
    public bool SpendAsAnyColor { get; private init; }

    /// <summary>The spell's card; null when the cost is not a spell's.</summary>
    public ICard? Spell { get; private init; }

    /// <summary>What the cost is for, as a message names it.</summary>
    public string What { get; private init; } = "this";

    /// <summary>The mana a unit is matched against: <see cref="ManaToPay"/>,
    /// with its coloured symbols made generic under
    /// <see cref="SpendAsAnyColor"/> (CR 609.4b widens the colour, never the
    /// type: a {C} symbol stays).</summary>
    public ManaCost Match => SpendAsAnyColor ? ManaToPay.WithColoredFoldedToGeneric() : ManaToPay;

    /// <summary><see cref="Match"/> once the Phyrexian symbols in
    /// <paramref name="lifePips"/> are paid with life and the others with
    /// mana of their colour (CR 107.4f).</summary>
    public ManaCost MatchWith(IReadOnlyList<ManaColor> lifePips)
    {
        if (ManaToPay.PhyrexianPips.Count == 0) return Match;
        var plain = ManaToPay.PayPhyrexian(lifePips);
        return SpendAsAnyColor ? plain.WithColoredFoldedToGeneric() : plain;
    }

    /// <summary>
    /// CR 601.2f — the total cost of casting <paramref name="card"/> one way.
    /// </summary>
    /// <param name="additional">The additional costs of the cast, those that
    /// pay part of the total (<see cref="IPaysPartOfTotal"/>) among them.</param>
    /// <param name="face">The face cast, when the caller has it; else read
    /// from <paramref name="alternative"/> (<see cref="CastFaces.For"/>).</param>
    /// <param name="x">The announced X, when the mana cost has {X}.</param>
    public static TotalCost ForCast(
        ICard card,
        Player caster,
        IEnumerable<Player>? allPlayers,
        IAlternativeCost? alternative = null,
        IReadOnlyList<IAdditionalCost>? additional = null,
        SpellFace? face = null,
        int? x = null,
        bool spendAsAnyColor = false)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(caster);
        var mana = CostReduction.TotalCost(card, caster, allPlayers, alternative, additional, face, x);
        var parts = (additional ?? []).OfType<IPaysPartOfTotal>().ToImmutableArray();
        return new TotalCost
        {
            Mana = mana,
            PaidAnotherWay = parts,
            ManaToPay = TotalCostPayments.Remaining(mana, parts),
            Additional = (additional ?? []).ToImmutableArray(),
            Alternative = alternative,
            Spend = CastSpend.For(card, caster, alternative, additional, chosenX: x),
            SpendAsAnyColor = spendAsAnyColor,
            Spell = card,
            What = card.Name,
        };
    }

    /// <summary>This cost with <paramref name="parts"/> also paying part of
    /// it (CR 601.2h): chosen once the total is locked in, so the total does
    /// not change.</summary>
    public TotalCost PaidWith(IReadOnlyList<IPaysPartOfTotal> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0) return this;
        var all = PaidAnotherWay.AddRange(parts);
        return this with
        {
            PaidAnotherWay = all,
            ManaToPay = TotalCostPayments.Remaining(Mana, all),
            Additional = Additional.AddRange(parts),
            Spend = Spend.Withholding(TotalCostPayments.TappedFor(parts))
                .Taking(parts.OfType<DelveCost>().SelectMany(part => part.PaidWith).ToArray()),
        };
    }

    internal TotalCost ReduceGeneric(int amount)
    {
        if (amount <= 0) return this;
        var mana = Mana.WithGeneric(Mana.Generic - Math.Min(amount, Mana.PlainGeneric));
        return this with { Mana = mana, ManaToPay = mana };
    }

    /// <summary>
    /// A cost that is only mana: a part of a spell's cost paid in its own
    /// step (escalate's extra modes, a cost increase on a spell cast without
    /// paying its mana cost), or a cost that is no spell's.
    /// </summary>
    /// <param name="spell">The spell it is part of the cost of; null: none.</param>
    /// <param name="spendAsAnyColor">CR 609.4b — the payer may spend mana
    /// as though it were mana of any colour on it.</param>
    public static TotalCost OfMana(ManaCost mana, ManaSpendContext spend, ICard? spell = null, string? what = null,
        bool spendAsAnyColor = false) =>
        new()
        {
            Mana = mana ?? throw new ArgumentNullException(nameof(mana)),
            ManaToPay = mana,
            Spend = spend,
            SpendAsAnyColor = spendAsAnyColor,
            Spell = spell,
            What = what ?? spell?.Name ?? "this",
        };

    /// <summary>
    /// The total of the costs of something that is not a spell (CR 602.2b,
    /// 508.1h, 118.3): an activated ability, a mana ability's own cost, a ward
    /// or a "pay or else". Every <see cref="ManaCostCost"/> is part of
    /// <see cref="Mana"/>, as <paramref name="payer"/> pays it under
    /// <paramref name="spend"/>; every other cost is one of
    /// <see cref="Parts"/>.
    /// </summary>
    /// <param name="targets">The targets chosen for the ability, for a mana
    /// cost that reads them (<see cref="ManaCostCost.ReadsTargets"/>); null:
    /// none.</param>
    public static TotalCost Of(IEnumerable<ICost> costs, Player payer, ManaSpendContext spend, string? what = null,
        IReadOnlyList<IReadOnlyList<object>>? targets = null, ICard? source = null)
    {
        ArgumentNullException.ThrowIfNull(costs);
        ArgumentNullException.ThrowIfNull(payer);
        ManaCost? mana = null;
        var parts = ImmutableArray.CreateBuilder<ICost>();
        foreach (var cost in costs)
        {
            if (cost is ManaCostCost part)
            {
                var asked = part.CostTargeting(payer, targets ?? [], spend);
                mana = mana is null ? asked : mana.Combine(asked);
            }
            else
            {
                parts.Add(cost);
            }
        }

        mana ??= ManaCost.Zero;
        return new TotalCost
        {
            Mana = mana,
            ManaToPay = mana,
            Parts = parts.ToImmutable(),
            Spend = spend.Reserving(parts, payer, source: source),
            What = what ?? "this",
        };
    }

    /// <summary>
    /// CR 602.2b — <paramref name="source"/> when the costs tap or sacrifice
    /// it: that permanent cannot also be tapped for mana to pay the same cost
    /// (<see cref="PaymentContext.Exclude"/>).
    /// </summary>
    public static ICard? SourceSpentBy(IEnumerable<ICost> costs, ICard? source)
        => source is not null && costs.OfType<AdditionalCost>().Any(c =>
                c.CostType == AdditionalCostType.Tap
                && ReferenceEquals(c.Permanent, source))
            ? source
            : null;

    /// <summary>This cost with <paramref name="components"/> as its
    /// additional costs: every additional cost of the cast, those announced
    /// after the mana was locked in among them (a mode's cost, CR 601.2b). The
    /// mana does not change.</summary>
    public TotalCost WithComponents(IReadOnlyList<IAdditionalCost> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        return this with { Additional = components.ToImmutableArray() };
    }

    /// <summary>This cost with no mana to pay: its other components only.
    /// For a harness that casts without charging mana; no game does.</summary>
    internal TotalCost WithoutMana() => this with { Mana = ManaCost.Zero, ManaToPay = ManaCost.Zero };

    internal TotalCost WithSpend(ManaSpendContext spend) => this with { Spend = spend };

    public override string ToString() =>
        Mana == ManaToPay ? Mana.ToBraceString() : $"{Mana.ToBraceString()} (mana: {ManaToPay.ToBraceString()})";
}
