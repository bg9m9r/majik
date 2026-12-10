namespace Majik.Core.Abilities;

/// <summary>
/// Interface for mana abilities.
/// Mana abilities generate mana and don't use the stack (Rule 605).
/// </summary>
public interface IManaAbility : IAbility
{
    /// <summary>
    /// The source of this mana ability (usually a land or permanent).
    /// </summary>
    object Source { get; }

    /// <summary>
    /// The controller of this mana ability.
    /// </summary>
    Players.Player Controller { get; }

    /// <summary>
    /// The mana cost this ability generates.
    /// </summary>
    ValueObjects.ManaCost ManaGenerated { get; }

    /// <summary>
    /// Check if this mana ability can be activated.
    /// </summary>
    bool CanActivate();

    /// <summary>CR 106.12: the source has the tap symbol in this ability’s cost.</summary>
    bool TapsAsCost => false;

    Mana.SpendRestriction? SpendRestriction => null;

    Mana.ManaRider? Rider => null;

    /// <summary>
    /// Activate the mana ability and generate mana.
    /// </summary>
    ValueObjects.ManaCost Activate();

    internal ValueObjects.ManaCost ActivateWithPayment(IReadOnlyList<Mana.ManaUnit>? units) =>
        units is null ? Activate() : throw new InvalidOperationException("This ability does not declare a mana payment.");

    /// <summary>
    /// CR 601.2g / 605.3a — true when this ability's cost sacrifices a
    /// permanent (its own source included: a Treasure, an Eldrazi Spawn,
    /// Chromatic Sphere, Phyrexian Tower's creature) or discards a card.
    /// Auto-pay (<see cref="Costs.ManaPaymentResolver.TryAutoSelectSources(Players.Player, ValueObjects.ManaCost, out Players.Agents.ManaPayment, Cards.ICard?, Mana.ManaSpendContext?)"/>)
    /// never chooses such an ability; a seat that wants it names the source.
    /// Paying life, taking damage, paying mana or tapping another untapped
    /// permanent (Springleaf Drum) does not count.
    /// </summary>
    bool CostSacrificesOrDiscards => false;

    /// <summary>
    /// True when the only thing this ability's cost sacrifices is its own
    /// source (a Treasure, an Eldrazi Spawn, Chromatic Sphere, Wild Cantor).
    /// A bot may choose such a source deliberately when nothing else pays.
    /// </summary>
    bool CostSacrificesOnlyItsSource => false;

    /// <summary>#4023 / #3949 — what activating it costs beyond tapping its
    /// source (mana, life, other); null when nothing, or when the cost is a
    /// sacrifice or discard (<see cref="CostSacrificesOrDiscards"/>) or was
    /// not declared (<see cref="HasAdditionalCost"/>).</summary>
    ManaAbilityCost? ExtraCost => null;

    /// <summary>CR 732.1 — all its cost does is tap permanents, so a
    /// reversed action takes the activation back exactly.</summary>
    bool CostOnlyTaps => !CostSacrificesOrDiscards && (ExtraCost is { } cost ? cost.OnlyTaps : !HasAdditionalCost);

    /// <summary>Whether activating it pays anything beyond tapping its source
    /// (declared or not).</summary>
    bool HasAdditionalCost => false;

    /// <summary>CR 602.5b — "activate only once each turn", and it has been
    /// this turn.</summary>
    bool IsUsedUpThisTurn => false;
}
