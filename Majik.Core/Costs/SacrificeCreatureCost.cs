using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, sacrifice a creature."
/// Caller specifies WHICH creature; this class just performs the
/// payment + validation.
/// </summary>
public sealed class SacrificeCreatureCost : IAdditionalCost, IRemovesPermanentCost, IRecordsSacrifice
{
    private readonly Creature _target;
    private readonly IEventBus? _eventBus;

    /// <param name="target">The creature sacrificed as the cost.</param>
    /// <param name="eventBus">Optional event bus. When supplied, paying the
    /// cost publishes a <see cref="PermanentSacrificedEvent"/> (CR 701.16a)
    /// crediting the caster so aristocrat payoffs fire. Null preserves the
    /// legacy publish-nothing posture.</param>
    public SacrificeCreatureCost(Creature target, IEventBus? eventBus = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _eventBus = eventBus;
    }

    public string Description => $"sacrifice {_target.Name}";

    /// <summary>
    /// The creature that was sacrificed once <see cref="Pay"/> succeeded.
    /// Null before payment. Effect closures (Fling, Thud, Life's Legacy …)
    /// read this to compute "sacrificed creature's power / toughness".
    /// </summary>
    public Creature? Sacrificed { get; private set; }

    /// <inheritdoc/>
    public SacrificeRecord? Record { get; private set; }

    public bool CanPay(Player caster) =>
        ReferenceEquals(_target.Controller, caster)
        && _target.Zone == ZoneType.Battlefield
        && _target.IsEffectivelyCreature();

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        var record = new SacrificeRecord(_target, _target.Ref);
        SacrificeCostHelper.Sacrifice(caster, _target, _eventBus);
        Record = record;
        Sacrificed = _target;
        return true;
    }
}

/// <summary>
/// "As an additional cost to cast this spell, sacrifice a creature." —
/// data-driven binder variant that defers target choice to
/// <see cref="Pay"/>. The first eligible creature the caster controls is
/// sacrificed (deterministic v1 — matches
/// <see cref="SacrificeAnotherCreatureCost"/>). After payment,
/// <see cref="Sacrificed"/> exposes the creature for downstream effects
/// that reference "the sacrificed creature's power" (Fling, Thud, …).
/// </summary>
public sealed class SacrificeACreatureAdditionalCost : SacrificeOneAdditionalCost
{
    public SacrificeACreatureAdditionalCost(IEventBus? eventBus = null) : base(eventBus) { }

    public Permanent? Sacrificed => SacrificedPermanent;

    public override string Description => "sacrifice a creature";

    protected override bool IsKind(Permanent p) => p.IsEffectivelyCreature();
}

/// <summary>
/// "As an additional cost to cast this spell, sacrifice an artifact." —
/// same shape as <see cref="SacrificeACreatureAdditionalCost"/> but for
/// artifacts. <see cref="Sacrificed"/> exposes the chosen artifact after
/// payment so effects can reference its mana value.
/// </summary>
public sealed class SacrificeAnArtifactAdditionalCost : SacrificeOneAdditionalCost
{
    public SacrificeAnArtifactAdditionalCost(IEventBus? eventBus = null) : base(eventBus) { }

    public Permanent? Sacrificed => SacrificedPermanent as Permanent;

    public override string Description => "sacrifice an artifact";

    protected override bool IsKind(Permanent p) => CurrentTypes.HasType(p, CardType.Artifact);
}

/// <summary>
/// "As an additional cost to cast this spell, pay N life." Life payment
/// is deducted from the caster on <see cref="Pay"/>. Used by Hatred,
/// Toxic Deluge, Bond of Agony, etc. — those cards pay X life where X
/// equals the spell's X cost; the resolver passes the X value to the
/// constructor.
/// </summary>
public sealed class PayLifeAdditionalCost : IAdditionalCost
{
    private readonly int _amount;

    public PayLifeAdditionalCost(int amount)
    {
        _amount = amount;
    }

    /// <summary>The amount of life paid on <see cref="Pay"/>.</summary>
    public int Amount => _amount;

    public string Description => $"pay {_amount} life";

    public bool CanPay(Player caster) => Majik.Core.Rules.LifePayment.CanPay(caster, _amount);

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        Majik.Core.Primitives.Fx.PayLife(caster, _amount);
        return true;
    }
}

/// <summary>
/// "As an additional cost to cast this spell, sacrifice a Goblin." —
/// subtype-restricted variant of <see cref="SacrificeACreatureAdditionalCost"/>.
/// Used by Goblin Grenade (CR 601.2f). Picks the first eligible Goblin
/// (creature with the Goblin subtype) the caster controls on the battlefield
/// — deterministic v1, same posture as the other sacrifice picker costs
/// in this file. Self-sacrifice (the spell sacrificing itself) is impossible
/// here because Goblin Grenade is a Sorcery, not a Goblin creature.
///
/// <para><see cref="Sacrificed"/> exposes the sacrificed Goblin after
/// payment so downstream effects could reference it if needed; Goblin
/// Grenade itself doesn't read the sacrificed creature's stats — the
/// 5 damage is a flat amount independent of the sacrificed Goblin.</para>
/// </summary>
public sealed class SacrificeAGoblinAdditionalCost : SacrificeOneAdditionalCost
{
    public SacrificeAGoblinAdditionalCost(IEventBus? eventBus = null) : base(eventBus) { }

    public Permanent? Sacrificed => SacrificedPermanent;

    public override string Description => "sacrifice a Goblin";

    protected override bool IsKind(Permanent p) => p.IsEffectivelyCreature() && CurrentTypes.HasSubtype(p, CardSubtype.Goblin);
}

/// <summary>
/// "As an additional cost to cast this spell, sacrifice a land." —
/// land variant of <see cref="SacrificeACreatureAdditionalCost"/> /
/// <see cref="SacrificeAnArtifactAdditionalCost"/>. Used by Shard Volley
/// (CR 601.2f). Any land qualifies — basic or nonbasic — so the filter is
/// the broad <see cref="CardType.Land"/> type (CR 305), not a basic-land
/// subtype like <see cref="SacrificeBasicLandCost"/>.
///
/// Picks the first eligible land the caster controls on the battlefield
/// (deterministic v1 — same posture as the sibling sacrifice-picker costs
/// in this file). A real "choose a land to sacrifice" agent prompt is
/// deferred behind the same prompting MVP those costs wait on.
///
/// <para><see cref="Sacrificed"/> exposes the sacrificed land after payment.
/// Shard Volley doesn't read it (the 3 damage is a flat amount independent
/// of the land), but the property mirrors the other costs' shape.</para>
/// </summary>
public sealed class SacrificeALandAdditionalCost : SacrificeOneAdditionalCost
{
    public SacrificeALandAdditionalCost(IEventBus? eventBus = null) : base(eventBus) { }

    public Permanent? Sacrificed => SacrificedPermanent as Permanent;

    public override string Description => "sacrifice a land";

    protected override bool IsKind(Permanent p) => CurrentTypes.HasType(p, CardType.Land);
}

/// <summary>
/// CR 601.2b / 601.2h — "As an additional cost to cast this spell, sacrifice a
/// [kind]": the caster chooses which permanent of the kind they control to
/// sacrifice, whoever owns it (<see cref="ISacrificeChoiceCost"/>; asked by the
/// cast flow through <c>SacrificeChoice.ChooseForCostAsync</c>). Without a
/// choice (a direct unit-test cast) the least valuable eligible permanent is
/// sacrificed.
/// </summary>
public abstract class SacrificeOneAdditionalCost : IAdditionalCost, ISacrificeChoiceCost, IRecordsSacrifice
{
    private readonly IEventBus? _eventBus;
    private Permanent? _chosen;

    protected SacrificeOneAdditionalCost(IEventBus? eventBus) => _eventBus = eventBus;

    public abstract string Description { get; }

    /// <summary>The kind of permanent the text names.</summary>
    protected abstract bool IsKind(Permanent p);

    /// <summary>The permanent this cost sacrificed, once paid.</summary>
    public Permanent? SacrificedPermanent { get; private set; }

    /// <inheritdoc/>
    public SacrificeRecord? Record { get; private set; }

    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null ? Array.Empty<Permanent>() : SacrificeChoice.Eligible(player, IsKind);

    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        _chosen = chosen.Count > 0 ? chosen[0] : null;

    public bool CanPay(Player caster) => caster != null && EligiblePermanents(caster).Count > 0;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        var eligible = EligiblePermanents(caster);
        // CR 400.7 — a choice counts only while it is still eligible.
        var pick = _chosen is { } c && eligible.Contains(c)
            ? c
            : Majik.Core.Players.Agents.SacrificeTradePolicy.LeastValuableFirst(eligible).FirstOrDefault();
        if (pick == null) return false;
        var record = new SacrificeRecord(pick, pick.Ref);
        SacrificeCostHelper.Sacrifice(caster, pick, _eventBus);
        Record = record;
        SacrificedPermanent = pick;
        return true;
    }
}
