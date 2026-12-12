using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// CR 601.2g, 605.3a — one mana ability activated for a payment: which ability
/// of which object. The payer chooses it, so a source with two mana abilities
/// (Cavern of Souls' {C} beside its restricted colours) pays with the one the
/// plan names.
/// </summary>
/// <param name="Source">The permanent whose ability is activated.</param>
/// <param name="Ability">The ability's position among the source's mana
/// abilities as they are now (<see cref="Effects.EffectiveManaAbilities.For(Permanent, Effects.ContinuousEffectsService?, Players.Player?)"/>,
/// CR 305.6: a land under Blood Moon has the abilities of its new type).</param>
public sealed record ManaAbilityUse(ObjectRef Source, int Ability)
{
    /// <summary>The chosen triggered-mana output, if the plan names one (CR 605.4a).</summary>
    public int? Output { get; init; }

    // A planner witness. Earlier recordings and client answers omit it:
    // their final assignments constrain which inputs may be spent.
    // The output number identifies this sequence in recorded games and on the wire.
    internal IReadOnlyList<ManaSelection>? Choices { get; init; }

    internal IReadOnlyList<ManaUnit>? ActivationPayment { get; init; }
    internal IReadOnlyList<ICard>? CostObjects { get; init; }
    internal IReadOnlyList<ICard>? CostObjectPrefix { get; init; }

    /// <summary>The use of mana ability number <paramref name="ability"/> of
    /// <paramref name="source"/>.</summary>
    public static ManaAbilityUse Of(ICard source, int ability) =>
        new(source is Card card ? card.Ref : default, ability);
}

/// <summary>What a part of a mana cost asks for (CR 107.4).</summary>
public enum CostSymbolKind
{
    /// <summary>Generic mana (CR 107.4b): any mana pays it.</summary>
    Generic,

    /// <summary>A coloured symbol: only mana of that colour pays it. A hybrid
    /// symbol (CR 107.4e) is paid as one of its halves, and a Phyrexian symbol
    /// (CR 107.4f) as its colour unless life pays it.</summary>
    Colored,

    /// <summary>{C} (CR 107.4c): only colorless mana pays it.</summary>
    Colorless,

    /// <summary>{S} (CR 107.4h): only mana from a snow source pays it, of any
    /// type.</summary>
    Snow,
}

/// <summary>
/// One mana of a cost: what a unit of mana is assigned to pay
/// (<see cref="UnitAssignment"/>). Symbols of the same kind and colour are
/// interchangeable, so an assignment names the kind, not a position.
/// </summary>
/// <param name="Kind">What it asks for.</param>
/// <param name="Color">The colour of a <see cref="CostSymbolKind.Colored"/>
/// symbol; <see cref="ManaColor.Generic"/> and <see cref="ManaColor.Colorless"/>
/// for <see cref="CostSymbolKind.Generic"/> and <see cref="CostSymbolKind.Colorless"/>,
/// <see cref="ManaColor.Generic"/> for <see cref="CostSymbolKind.Snow"/>.</param>
public readonly record struct CostSymbol(CostSymbolKind Kind, ManaColor Color)
{
    /// <summary>One generic mana.</summary>
    public static CostSymbol Generic => new(CostSymbolKind.Generic, ManaColor.Generic);

    /// <summary>One {C}.</summary>
    public static CostSymbol Colorless => new(CostSymbolKind.Colorless, ManaColor.Colorless);

    /// <summary>One {S}.</summary>
    public static CostSymbol Snow => new(CostSymbolKind.Snow, ManaColor.Generic);

    /// <summary>One mana of <paramref name="color"/>.</summary>
    public static CostSymbol Of(ManaColor color) => color switch
    {
        ManaColor.Generic => Generic,
        ManaColor.Colorless => Colorless,
        _ => new(CostSymbolKind.Colored, color),
    };

    /// <summary>The symbol <paramref name="text"/> writes (<c>{W}</c>,
    /// <c>{C}</c>, <c>{S}</c>, <c>{1}</c> for a generic mana); false when it is none.</summary>
    public static bool TryParse(string? text, out CostSymbol symbol)
    {
        (symbol, var known) = text switch
        {
            "{W}" => (Of(ManaColor.White), true),
            "{U}" => (Of(ManaColor.Blue), true),
            "{B}" => (Of(ManaColor.Black), true),
            "{R}" => (Of(ManaColor.Red), true),
            "{G}" => (Of(ManaColor.Green), true),
            "{C}" => (Colorless, true),
            "{S}" => (Snow, true),
            "{1}" => (Generic, true),
            _ => (Generic, false),
        };
        return known;
    }

    /// <summary>CR 107.4 — whether <paramref name="unit"/> pays this symbol.</summary>
    public bool IsPaidBy(ManaUnit unit) =>
        Kind == CostSymbolKind.Snow ? unit.Snow : IsPaidBy(unit.Color);

    /// <summary>CR 107.4 — whether mana of <paramref name="type"/> pays this
    /// symbol, whatever made it: no type pays {S} (CR 107.4h).</summary>
    public bool IsPaidBy(ManaColor type) => Kind switch
    {
        CostSymbolKind.Generic => true,
        CostSymbolKind.Snow => false,
        CostSymbolKind.Colorless => type == ManaColor.Colorless,
        _ => type == Color,
    };

    public override string ToString() => Kind switch
    {
        CostSymbolKind.Generic => "{1}",
        CostSymbolKind.Colorless => "{C}",
        CostSymbolKind.Snow => "{S}",
        _ => "{" + Color switch
        {
            ManaColor.White => "W", ManaColor.Blue => "U", ManaColor.Black => "B",
            ManaColor.Red => "R", _ => "G",
        } + "}",
    };
}

/// <summary>
/// CR 601.2h, 106.6 — one unit of mana and the part of the cost it pays. The
/// payer chooses which unit pays, so mana with a rider ("that spell can't be
/// countered") or a restriction is spent, or kept, by the plan and not by a
/// heuristic.
/// </summary>
/// <param name="Unit">The unit: one equal to it is in the pool, or will be
/// once the plan's mana abilities have been activated. Units with the same
/// fields are interchangeable (<see cref="ManaUnit"/>).</param>
/// <param name="Pays">The part of the cost it pays.</param>
public sealed record UnitAssignment(ManaUnit Unit, CostSymbol Pays);

/// <summary>
/// A part of a payment that is not mana (CR 118.3, 601.2h): what is sacrificed,
/// discarded, tapped or exiled, how much life.
/// <para>Step 7.2 moves the first kind here, the life paid for a Phyrexian
/// symbol. The objects an additional or alternative cost takes are still
/// chosen on the cost itself before the plan is asked for
/// (<see cref="TotalCost.Additional"/>); they become choices of the proposal
/// in step 7.6.</para>
/// </summary>
public abstract record NonManaChoice;

/// <summary>CR 107.4f — one Phyrexian symbol of <paramref name="Pip"/>'s colour
/// is paid with 2 life instead of mana.</summary>
public sealed record PhyrexianLife(ManaColor Pip) : NonManaChoice;

/// <summary>
/// CR 601.2g-h — the answer to "how do you pay": the mana abilities activated,
/// in order (CR 605), which unit of mana pays which part of the cost, and the
/// parts paid with something else. <see cref="Payment.Validate"/> is the one
/// judge of a plan and <see cref="Payment.Execute"/> the one thing that pays
/// it; the engine's own proposal (<see cref="Payment.Propose"/>) is judged like
/// a player's.
/// </summary>
/// <param name="Activations">The mana abilities to activate, in order.</param>
/// <param name="Assignments">The units that pay the mana of the cost, one for
/// each mana of it.</param>
/// <param name="Other">The parts paid with something other than mana.</param>
public sealed record PaymentPlan(
    ImmutableArray<ManaAbilityUse> Activations,
    ImmutableArray<UnitAssignment> Assignments,
    ImmutableArray<NonManaChoice> Other)
{
    /// <summary>The plan that activates and spends nothing: it pays a cost of
    /// no mana.</summary>
    public static PaymentPlan Empty { get; } = new([], [], []);

    public ImmutableArray<ManaAbilityUse> Activations { get; init; } = Activations.IsDefault ? [] : Activations;

    public ImmutableArray<UnitAssignment> Assignments { get; init; } = Assignments.IsDefault ? [] : Assignments;

    public ImmutableArray<NonManaChoice> Other { get; init; } = Other.IsDefault ? [] : Other;

    /// <summary>The colours of the Phyrexian symbols the plan pays with life.</summary>
    public IReadOnlyList<ManaColor> LifePips => Other.OfType<PhyrexianLife>().Select(l => l.Pip).ToList();

    /// <summary>The units the plan spends.</summary>
    public IEnumerable<ManaUnit> Units => Assignments.Select(a => a.Unit);

    /// <summary>Two plans with the same parts in the same order are the same
    /// plan: a seat that sends the engine's proposal back sends an equal one.</summary>
    public bool Equals(PaymentPlan? other) =>
        other is not null
        && Activations.SequenceEqual(other.Activations)
        && Assignments.SequenceEqual(other.Assignments)
        && Other.SequenceEqual(other.Other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var a in Activations) hash.Add(a);
        foreach (var a in Assignments) hash.Add(a);
        foreach (var o in Other) hash.Add(o);
        return hash.ToHashCode();
    }
}
