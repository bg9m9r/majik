using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Payments;
using Majik.Core.Spells;

namespace Majik.Core.Mana;

/// <summary>
/// CR 106.4 — the object a unit of mana is being SPENT ON, evaluated against a
/// <see cref="SpendRestriction"/> at payment time. A spend is one of three
/// shapes:
/// <list type="bullet">
/// <item><b>A spell being cast</b> (<see cref="ForSpell"/>) — the
/// spell-cast path. The restriction's spell predicate decides eligibility
/// (Cavern of Souls "creature spell of the chosen type", Ancient Ziggurat
/// "creature spell", Eldrazi Temple "Eldrazi spell").</item>
/// <item><b>An ability activation</b> (<see cref="ForAbilityCost"/>) — the
/// ability-cost path. Carries the ability's SOURCE object so the restriction's
/// ability predicate can read the source's types/subtypes (Sunken Citadel
/// "abilities of land sources", Eldrazi Temple "or activate abilities of
/// Eldrazi").</item>
/// <item><b>No context</b> (<see cref="None"/>) — a non-spell, non-typed
/// payment (or a caller that hasn't threaded a context). Restricted mana is
/// treated as UNAVAILABLE for a None spend (CR 106.4 — a restriction only
/// permits the named kind of spend), while unrestricted mana pays freely.</item>
/// </list>
///
/// <para>Why a discriminated context instead of just an <see cref="ISpell"/>:
/// the existing payment gate threaded only a spell, so the "or activate
/// abilities of X" half of a restriction (Eldrazi Temple, Sunken Citadel) had
/// no surface to read and the ability-cost path bypassed the gate entirely.
/// This carries enough to evaluate BOTH halves at the one spend site.</para>
/// </summary>
public readonly struct ManaSpendContext
{
    /// <summary>The spell being cast, when this is a spell-cast spend.</summary>
    public ISpell? Spell { get; }

    /// <summary>
    /// The SOURCE of the activated ability whose cost is being paid, when this
    /// is an ability-cost spend (e.g. the land/creature/artifact whose
    /// <c>{T}: …</c> ability is being activated). <c>null</c> for a spell spend
    /// or <see cref="None"/>.
    /// </summary>
    public ICard? AbilitySource { get; }

    /// <summary>
    /// <c>true</c> when this is an ability-cost spend (even if
    /// <see cref="AbilitySource"/> happens to be null — a source-less ability
    /// still counts as an ability spend, not a spell spend).
    /// </summary>
    public bool IsAbilitySpend { get; }

    /// <summary>CR 702.24: an upkeep cost paid while its trigger resolves.</summary>
    internal bool IsCumulativeUpkeep { get; private init; }

    internal static ManaSpendContext ForCumulativeUpkeep => None with { IsCumulativeUpkeep = true };

    /// <summary>
    /// CR 609.4b — <c>true</c> when the player paying may spend mana as though
    /// it were mana of any color for THIS spend: an ability spend whose source
    /// is a creature its controller controls, while that player has an active
    /// <see cref="Costs.ManaColorSubstitutionPermission"/> for
    /// <see cref="Costs.ManaSpendPurpose.ActivateCreatureAbilities"/> (Agatha's
    /// Soul Cauldron). Mana-cost components read it
    /// (<see cref="Costs.ManaCostCost.CostFor(Players.Player?, ManaSpendContext)"/>)
    /// so the offer, the source selection and the payment widen together.
    /// </summary>
    public bool SpendsAsAnyColor { get; }

    /// <summary>
    /// CR 601.2g-h — the objects the other costs of the same cast use, one
    /// rule for all of them (<see cref="Withholds"/>): the permanents a cost
    /// taps (<see cref="Tapped"/>: an artifact for improvise, CR 702.126a; a
    /// creature for convoke, CR 702.51a) and the objects a cost takes away
    /// (<see cref="Taken"/>: what a printed alternative cost sacrifices,
    /// returns, exiles or discards, CR 118.9). Built for a cast by
    /// <see cref="Game.CastSpend"/>; the source selection, the refusal of a
    /// named source and the offer all read it. Null: none.
    /// </summary>
    public IReadOnlyCollection<ICard>? Tapped { get; private init; }

    /// <summary>The objects another cost of the same cast takes away
    /// (<see cref="Tapped"/> has the rule).</summary>
    public IReadOnlyCollection<ICard>? Taken { get; private init; }

    internal IReadOnlyList<ObjectPayment.Entry>? ObjectCosts { get; private init; }
    internal IReadOnlyDictionary<int, ObjectPayment.Nomination>? ObjectNominations { get; init; }
    internal bool HasTapChoices { get; private init; }

    internal ManaSpendContext ReadEligibility(Players.Player payer) =>
        ObjectCosts is { } entries && entries.Any(entry => entry.Part is null)
            && !(entries.Count == 1 && entries[0].Cost is Costs.IObjectSelectionCost && ObjectNominations is null)
            ? this with { ObjectCosts = entries.Select(entry => entry.Read(payer)).ToArray() } : this;

    internal bool ReusesFixedObject { get; private init; }
    internal int ReservedLife { get; private init; }
    internal bool HasReservations => ObjectCosts is not null || ReservedLife > 0 || ReusesFixedObject;

    internal ManaSpendContext Reserving(IEnumerable<object> costs, Players.Player payer, int alternativeLife = 0,
        ICard? source = null)
    {
        List<ObjectPayment.Entry>? objects = null;
        var life = alternativeLife;
        var reserved = this;
        var repeated = false;
        var hasTapChoices = false;
        var index = -1;
        foreach (var cost in costs)
        {
            index++;
            var part = cost is Costs.OneOfAdditionalCost { ChosenCost: { } chosen } ? chosen : cost;
            Costs.CostWithSource.Bind(part, source ?? Spell?.Card ?? AbilitySource);
            hasTapChoices |= part is Costs.ITapChoiceCost;
            if (ObjectPayment.ConsumesObjects(part))
            {
                (objects ??= []).Add(new(index, part, source ?? Spell?.Card ?? AbilitySource,
                    part is Costs.DiscardXCardsAdditionalCost ? Spell?.ChosenX : null));
                if (part is Costs.IObjectSelectionCost selected)
                    selected.Selection.Bind(payer, source ?? Spell?.Card ?? AbilitySource);
            }

            life += part switch
            {
                Costs.PayLifeCost payment => payment.Amount,
                Costs.AdditionalCost additional => additional.LifeAmount,
                Costs.PayLifeAdditionalCost extra => extra.Amount,
                Costs.PayXLifeAdditionalCost variable => variable.X,
                _ => 0,
            };
            ICard? taken = part switch
            {
                Costs.SacrificeSelfCost sacrifice => sacrifice.Self,
                Costs.SacrificeCreatureCost sacrifice => sacrifice.Target,
                Costs.DiscardSelfCost discard => discard.Self,
                Costs.AdditionalCost { CostType: Costs.AdditionalCostType.Sacrifice } additional => additional.Permanent,
                _ => null,
            };
            if (taken is not null)
            {
                repeated |= reserved.Taken?.Contains(taken, ReferenceEqualityComparer.Instance) == true;
                reserved = reserved.Taking([taken]);
            }
            if (part is Costs.AdditionalCost { CostType: Costs.AdditionalCostType.Tap, Permanent: { } tapped })
            {
                repeated |= reserved.Tapped?.Contains(tapped) == true;
                reserved = reserved.Withholding([tapped]);
            }
        }
        if (objects is not null && Spell is { } spell) reserved = reserved.Taking([spell.Card]);
        return reserved with { ObjectCosts = objects, HasTapChoices = hasTapChoices, ReservedLife = life, ReusesFixedObject = repeated };
    }

    /// <summary>CR 508.1f, 508.1i — the creatures that tap to attack: they are
    /// tapped before mana abilities are activated for the attack's cost, so
    /// they make no mana for it. Null: none.</summary>
    public IReadOnlyCollection<ICard>? Attacking { get; private init; }

    /// <summary>This spend with <paramref name="attackers"/> tapped by
    /// declaring them (<see cref="Attacking"/>).</summary>
    public ManaSpendContext TappedByDeclaring(IReadOnlyCollection<ICard> attackers) =>
        attackers.Count > 0 ? this with { Attacking = attackers } : this;

    private ManaSpendContext(ISpell? spell, ICard? abilitySource, bool isAbilitySpend,
        bool spendsAsAnyColor = false)
    {
        Spell = spell;
        AbilitySource = abilitySource;
        IsAbilitySpend = isAbilitySpend;
        SpendsAsAnyColor = spendsAsAnyColor;
    }

    /// <summary>This spend with <paramref name="permanents"/> also tapped by
    /// another cost of the same cast (<see cref="Tapped"/>).</summary>
    public ManaSpendContext Withholding(IReadOnlyCollection<ICard>? permanents) =>
        permanents is { Count: > 0 } ? this with { Tapped = Tapped is { } t ? [.. t, .. permanents] : permanents } : this;

    /// <summary>This spend with <paramref name="objects"/> also taken away by
    /// another cost of the same cast (<see cref="Taken"/>).</summary>
    public ManaSpendContext Taking(IReadOnlyCollection<ICard>? objects) =>
        objects is { Count: > 0 } ? this with { Taken = Taken is { } t ? [.. t, .. objects] : objects } : this;

    /// <summary>
    /// CR 601.2g-h — true when <paramref name="ability"/> makes no mana for
    /// this spend, because another cost of the same cast uses what it would:
    /// <list type="bullet">
    /// <item>its source is tapped by a cost (it cannot be tapped twice, and a
    /// mana ability that sacrifices it would take it from that cost);</item>
    /// <item>its source is taken away by a cost and the ability would use it
    /// up (a Treasure chosen for "sacrifice three artifacts"). Tapping such a
    /// source for mana is legal: it is still there when costs are paid
    /// (Fireblast's Mountains);</item>
    /// <item>the eligible objects left cannot pay its sacrifice or discard
    /// cost. An opaque choice leaves no guarantee that it can pay while
    /// another cost keeps objects.</item>
    /// </list>
    /// </summary>
    public bool Withholds(Abilities.IManaAbility? ability)
    {
        if (ability is null) return false;
        var source = ability.Source as ICard;
        // An ability with no {T} in its cost (an Eldrazi Spawn's sacrifice)
        // may still be activated (CR 508.1i).
        if (source is not null && Attacking is { } attacking && ability.TapsAsCost
            && attacking.Contains(source, ReferenceEqualityComparer.Instance))
            return true;
        if (Tapped is null && Taken is null) return false;
        if (source is not null && Tapped is { } tapped && tapped.Contains(source, ReferenceEqualityComparer.Instance)
            && (ability.TapsAsCost || ability.CostSacrificesOnlyItsSource)) return true;
        if (!ability.CostSacrificesOrDiscards) return false;
        if (ability.CostSacrificesOnlyItsSource)
            return source is not null && Taken is { } taken && taken.Contains(source, ReferenceEqualityComparer.Instance);
        if (Payments.ManaPaymentState.CardChoiceOf(ability, ability.Controller) is not { } choice)
        {
            // CR 601.2a, g: the spell is already on the stack when mana abilities
            // are activated. Its exclusion from hand choices reserves no mana resource.
            var castingCard = Spell?.Card;
            return Tapped is { Count: > 0 } || Taken?.Any(card => !ReferenceEquals(card, castingCard)) == true;
        }
        var reservedTapped = Tapped;
        var reservedTaken = Taken;
        return choice.Eligible.Count(c =>
            reservedTapped?.Contains(c, ReferenceEqualityComparer.Instance) != true
            && reservedTaken?.Contains(c, ReferenceEqualityComparer.Instance) != true) < choice.Count;
    }

    /// <summary>A spend with no spell and no ability context (CR 106.4 — a
    /// restriction permits no such spend). Restricted mana is unavailable.</summary>
    public static ManaSpendContext None => new(null, null, isAbilitySpend: false);

    /// <summary>A spell-cast spend. The restriction's spell predicate decides
    /// eligibility.</summary>
    public static ManaSpendContext ForSpell(ISpell spell) =>
        new(spell ?? throw new ArgumentNullException(nameof(spell)), null, isAbilitySpend: false);

    /// <summary>The spend for casting <paramref name="card"/>, asked before it is
    /// cast (an offer, a bot's plan): the restriction's spell predicate sees the
    /// card as a <see cref="ProspectiveSpell"/>.</summary>
    public static ManaSpendContext ForProspectiveCast(ICard card, Players.Player caster) =>
        ForSpell(new ProspectiveSpell(card, caster));
    /// <summary>An ability-activation cost spend, carrying the ability's source
    /// object so a restriction's ability predicate can inspect it. The
    /// <paramref name="abilitySource"/> may be null when the activator can't
    /// surface a card source.</summary>
    public static ManaSpendContext ForAbilityCost(ICard? abilitySource) =>
        new(null, abilitySource, isAbilitySpend: true,
            Costs.ManaColorSubstitutionPermission.AppliesToAbilityOf(abilitySource));

    /// <summary>
    /// CR 106.4 — whether mana carrying <paramref name="restriction"/> may be
    /// spent under this context. Unrestricted mana (<paramref name="restriction"/>
    /// null) is always spendable. A spell spend defers to the restriction's
    /// spell predicate; an ability spend defers to its ability predicate; a
    /// <see cref="None"/> spend is never permitted for restricted mana.
    /// </summary>
    public bool Permits(SpendRestriction? restriction)
    {
        if (restriction is null) return true;
        if (restriction.ResolutionPredicate is { } resolution) return resolution(this);
        if (IsAbilitySpend) return restriction.SatisfiedBy(this);
        return restriction.SatisfiedBy(Spell);
    }

    /// <summary>Convenience: does the ability source carry
    /// <paramref name="type"/>? <c>false</c> when this isn't an ability spend or
    /// the source is null. Used by restriction ability-predicates (Sunken
    /// Citadel "land sources").</summary>
    public bool SourceHasType(CardType type) =>
        AbilitySource is not null && CurrentTypes.HasType(AbilitySource, type);

    /// <summary>Convenience: does the ability source carry
    /// <paramref name="subtype"/>? <c>false</c> when this isn't an ability spend
    /// or the source is null. Used by restriction ability-predicates (Eldrazi
    /// Temple "abilities of Eldrazi").</summary>
    public bool SourceHasSubtype(CardSubtype subtype) =>
        AbilitySource is not null && CurrentTypes.HasSubtype(AbilitySource, subtype);
}
