using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// Represents a creature card/permanent.
/// </summary>
public class Creature : Permanent
{
    private int _damage;
    private int _basePower;
    private int _baseToughness;

    /// <summary>
    /// The base power of the creature.
    /// </summary>
    public int BasePower
    {
        get => UpBackFace is { IsCreature: true } back ? back.Power : _basePower; // CR 712.8e
        set
        {
            if (value < 0)
            {
                throw new ArgumentException("Power cannot be negative", nameof(value));
            }
            _basePower = value;
            // CR 613 — base P/T feeds the layer pipeline's seed; invalidate the
            // owning service's memoization cache so a later GetPower recomputes.
            ActiveEffects?.BumpGeneration();
        }
    }

    /// <summary>
    /// The base toughness of the creature.
    /// </summary>
    public int BaseToughness
    {
        get => UpBackFace is { IsCreature: true } back ? back.Toughness : _baseToughness;
        set
        {
            if (value < 0)
            {
                throw new ArgumentException("Toughness cannot be negative", nameof(value));
            }
            _baseToughness = value;
            // CR 613 — invalidate memoization (see BasePower).
            ActiveEffects?.BumpGeneration();
        }
    }

    private CharacteristicPowerToughness? _definedPowerToughness;

    /// <summary>CR 604.3 — this creature's own ability that sets its power
    /// and/or toughness; null for a printed number, and while a back face is
    /// up (CR 712.8e: the front face's abilities are not the permanent's).</summary>
    public CharacteristicPowerToughness? CharacteristicPowerToughness =>
        UpBackFace is null ? _definedPowerToughness : null;

    /// <summary>Give this creature its characteristic-defining ability (CR 604.3).</summary>
    public void DefinePowerToughness(CharacteristicPowerToughness ability)
    {
        _definedPowerToughness = ability ?? throw new ArgumentNullException(nameof(ability));
        ActiveEffects?.BumpGeneration();
    }

    private PowerToughnessModifier? _powerToughnessModifier;

    /// <summary>CR 613.4c — this creature's own "gets +N/+N" static ability;
    /// null when it has none, and while a back face is up (CR 712.8e).</summary>
    public PowerToughnessModifier? PowerToughnessModifier =>
        UpBackFace is null ? _powerToughnessModifier : null;

    /// <summary>Give this creature its own power and toughness modifying ability.</summary>
    public void DefinePowerToughnessModifier(PowerToughnessModifier ability)
    {
        _powerToughnessModifier = ability ?? throw new ArgumentNullException(nameof(ability));
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// The current power of the creature (base + effects).
    /// </summary>
    public int Power => GetPower();

    /// <summary>
    /// The current toughness of the creature (base + effects).
    /// </summary>
    public int Toughness => GetToughness();

    /// <summary>
    /// The damage marked on the creature.
    /// </summary>
    public int Damage
    {
        get => _damage;
        private set
        {
            if (value < 0)
            {
                throw new ArgumentException("Damage cannot be negative", nameof(value));
            }
            _damage = value;
        }
    }

    /// <inheritdoc/>
    internal override void TakeOverStatusFrom(Permanent faceDown)
    {
        base.TakeOverStatusFrom(faceDown);
        _damage = faceDown is Creature c ? c._damage : 0;
    }

    public Creature(string name, string manaCost, int power, int toughness, IEnumerable<CardSupertype>? supertypes = null, IEnumerable<CardSubtype>? subtypes = null)
        : base(name, manaCost, new[] { CardType.Creature }, supertypes, subtypes)
    {
        BasePower = power;
        BaseToughness = toughness;
        _damage = 0;
    }

    /// <summary>
    /// Simulation copy constructor. Chains to <see cref="Permanent(Permanent)"/>
    /// for base state, then copies Creature-level runtime state.
    /// </summary>
    protected Creature(Creature src) : base(src)
    {
        _basePower = src._basePower;
        _baseToughness = src._baseToughness;
        _definedPowerToughness = src._definedPowerToughness;
        _powerToughnessModifier = src._powerToughnessModifier;
        _damage = src._damage;
        MarkedForDestructionByDeathtouch = src.MarkedForDestructionByDeathtouch;
        IsCommander = src.IsCommander;
        EvokeWasPaid = src.EvokeWasPaid;
        BlitzWasPaid = src.BlitzWasPaid;
        CanAttackAsThoughItDidntHaveDefenderThisTurn = src.CanAttackAsThoughItDidntHaveDefenderThisTurn;
    }

    /// <inheritdoc cref="Card.CloneForSim"/>
    internal override Card CloneForSim() => new Creature(this);
    // ActiveEffects moved up to Permanent (CR 613) so non-creature
    // permanents can also consult the layer system (e.g. Layer-5
    // colour-changing on artifacts / enchantments). P/T and keyword
    // lookups below read the inherited property.

    /// <summary>Get the current power after applying continuous effects.
    /// CR 708.2 — face-down creatures are 2/2 with no other characteristics,
    /// short-circuited before consulting the layer system.</summary>
    public int GetPower()
    {
        if (IsFaceDown) return 2;
        // CR 604.3 — off the battlefield only the card's own ability applies.
        if (CharacteristicPowerToughness is not null && Zone != ZoneType.Battlefield) return DefinedPower();
        if (ActiveEffects == null) return DefinedPower() + OwnShift(PowerToughnessModifier?.Power) + CounterPowerShift();
        // Hot path — the scalar P/T cache returns an int with ZERO heap
        // allocation on a cache hit (no layered clone, no HashSets). See
        // ContinuousEffectsService.ComputePowerToughness.
        return ActiveEffects.ComputePowerToughness(this).Power;
    }

    /// <summary>Get the current toughness after applying continuous effects.
    /// CR 708.2 — face-down creatures are 2/2.</summary>
    public int GetToughness()
    {
        if (IsFaceDown) return 2;
        if (CharacteristicPowerToughness is not null && Zone != ZoneType.Battlefield) return DefinedToughness();
        if (ActiveEffects == null) return DefinedToughness() + OwnShift(PowerToughnessModifier?.Toughness) + CounterToughnessShift();
        // Hot path — see GetPower / ComputePowerToughness (zero-alloc on hit).
        return ActiveEffects.ComputePowerToughness(this).Toughness;
    }

    private int DefinedPower() =>
        CharacteristicPowerToughness?.Power is { } value && CharacteristicContext.For(this) is { } ctx
            ? value(ctx)
            : BasePower;

    private int DefinedToughness() =>
        CharacteristicPowerToughness?.Toughness is { } value && CharacteristicContext.For(this) is { } ctx
            ? value(ctx)
            : BaseToughness;

    // CR 613.4c — with no layer system wired, the own "gets +N/+N" ability
    // still functions on the battlefield (CR 113.6).
    private int OwnShift(Func<CharacteristicContext, int>? value) =>
        value is not null && Zone == ZoneType.Battlefield && CharacteristicContext.For(this) is { } ctx
            ? value(ctx)
            : 0;

    // CR 613.4c — counters that change power and toughness apply with no
    // layer system wired too (a token created by an effect, such as an
    // amassed Army, CR 701.49). Mirrors ContinuousEffectsService's counter
    // postlude.
    private int CounterPowerShift() =>
        Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne)
        - Counters.Count(Majik.Core.Counters.CounterType.MinusOneMinusOne);

    private int CounterToughnessShift() =>
        CounterPowerShift() - Counters.Count(Majik.Core.Counters.CounterType.MinusZeroMinusOne);

    /// <summary>
    /// Deal damage to the creature.
    /// </summary>
    public void TakeDamage(int amount)
    {
        if (amount < 0)
        {
            throw new ArgumentException("Damage amount cannot be negative", nameof(amount));
        }

        // CR 120.3 — stamp the per-turn "was dealt damage this turn" flag at
        // the single common creature-damage sink (every combat / noncombat /
        // ping path routes here). A 0-amount deal is not damage and is
        // filtered by RecordDamageDealt.
        RecordDamageDealt(amount);
        Damage += amount;

        // #3991 — damage reaches a creature through the one damage funnel. A
        // mark made outside it skipped the replacement bus and the source
        // rules; it is reported so a real game flags it.
        if (amount > 0 && Zone == Majik.Core.Zones.ZoneType.Battlefield && !Majik.Core.Effects.DamageFunnel.Dealing)
        {
            (Majik.Core.Events.EventBusRegistry.Get(Controller) ?? Majik.Core.Events.EventBusRegistry.Default)?.Publish(
                new Majik.Core.Effects.DamageOutsideFunnelEvent(this, amount, Name));
        }
    }

    /// <summary>
    /// Remove damage from the creature.
    /// </summary>
    public void RemoveDamage(int amount)
    {
        if (amount < 0)
        {
            throw new ArgumentException("Removal amount cannot be negative", nameof(amount));
        }

        Damage = Math.Max(0, Damage - amount);
    }

    /// <summary>
    /// Clear all damage from the creature.
    /// </summary>
    public void ClearDamage()
    {
        Damage = 0;
    }

    /// <summary>
    /// CR 701.15c — clear marked combat damage when a regeneration shield
    /// is consumed. Overrides the no-op default on <see cref="Permanent"/>
    /// so the shield-consume hook no longer needs a runtime type test.
    /// </summary>
    protected override void OnRegenerationShieldConsumed()
    {
        ClearDamage();
    }

    /// <summary>
    /// Check if the creature is dead (damage >= toughness).
    /// </summary>
    public bool IsDead()
    {
        return Damage >= Toughness;
    }

    /// <summary>
    /// CR 702.2b — set by combat when a deathtouch source deals nonzero
    /// damage to this creature. The SBA pass uses this as a synonym for
    /// "lethal damage marked." Cleared in cleanup along with Damage.
    /// Overrides the <see cref="Permanent"/>-level field with the creature's own
    /// authoritative store (single source of truth — see the combat-body surface
    /// on <see cref="Permanent"/>).
    /// </summary>
    public override bool MarkedForDestructionByDeathtouch { get; set; }

    // -----------------------------------------------------------------------
    // Permanent-level combat-body surface (CR 119 / 613 / 704.5f) — a real
    // Creature routes every member to its own authoritative Power/Toughness/
    // Damage fields so the lifted Permanent surface is inert on it (mirrors how
    // Planeswalker overrides the transient-loyalty surface). An animated
    // non-Creature instance uses the Permanent defaults instead.
    // -----------------------------------------------------------------------

    /// <inheritdoc/>
    public override int GetEffectivePower() => Power;

    /// <inheritdoc/>
    public override int GetEffectiveToughness() => Toughness;

    /// <inheritdoc/>
    public override int MarkedDamage => Damage;

    /// <inheritdoc/>
    public override void MarkDamage(int amount) => TakeDamage(amount);

    /// <inheritdoc/>
    public override void ClearMarkedDamage()
    {
        ClearDamage();
        MarkedForDestructionByDeathtouch = false;
    }

    /// <summary>CR 903.3 — flagged if this creature is its controller's
    /// commander. Combat damage from a commander is tracked per-opponent
    /// for the 21-damage loss condition (CR 903.10a).</summary>
    public bool IsCommander { get; set; }

    /// <summary>
    /// CR 702.74b — set by <see cref="Majik.Core.Costs.EvokeAlternativeCost"/>
    /// when the spell was cast for its evoke cost. The "sacrifice this
    /// creature" ETB trigger added to evoke creatures (CR 702.74c) reads
    /// this as an intervening-if to decide whether to fire. Tagged on the
    /// Creature object so it survives the Stack → Battlefield transition
    /// (we set it during the alt-cost's <c>OnResolved</c>, which runs
    /// before <see cref="Majik.Core.Services.StackResolver"/> moves the
    /// card to the battlefield and fires the ETB <see cref="CardMovedEvent"/>).
    /// </summary>
    public bool EvokeWasPaid { get; set; }

    /// <summary>
    /// CR 702.152b — set by <see cref="Majik.Core.Costs.BlitzAlternativeCost"/>
    /// when the spell was cast for its blitz cost. The three blitz riders added
    /// to blitz creatures (CR 702.152c — gains haste; "when this creature dies,
    /// draw a card"; and a delayed "sacrifice it at the beginning of the next
    /// end step") all gate on this flag so a creature cast for its normal mana
    /// cost (or returned to the battlefield some other way) gets none of them.
    /// Tagged on the Creature object so it survives the Stack → Battlefield
    /// transition (we set it during the alt-cost's <c>OnResolved</c>, which runs
    /// before <see cref="Majik.Core.Services.StackResolver"/> moves the card to
    /// the battlefield and fires the ETB <see cref="Majik.Core.Domain.DomainEvents.CardMovedEvent"/>).
    /// Mirror of <see cref="EvokeWasPaid"/>.
    /// </summary>
    public bool BlitzWasPaid { get; set; }

    /// <summary>
    /// CR 508.1a relaxation — set by effects that let a creature "attack this
    /// turn as though it didn't have defender" (Nivix Cyclops, Axebane
    /// Stag/Assault Formation family). When true, the Defender keyword's
    /// can't-attack rule (CR 702.3b) is ignored for THIS creature for the rest
    /// of the turn; every OTHER attack-legality check (tapped, summoning
    /// sickness, "can't attack" restrictions) still applies normally. This is a
    /// per-turn permission grant, not a keyword removal — the creature still
    /// HAS defender (e.g. for "can't block" effects keyed on defender), it is
    /// merely permitted to be declared as an attacker. Cleared at cleanup
    /// (CR 514.2) alongside other "until end of turn" effects.
    /// </summary>
    public bool CanAttackAsThoughItDidntHaveDefenderThisTurn { get; set; }

    /// <inheritdoc/>
    internal override void ResetOnEnterBattlefield(Majik.Core.Zones.ZoneType from)
    {
        if (from == Majik.Core.Zones.ZoneType.Battlefield) return;
        base.ResetOnEnterBattlefield(from);
        CanAttackAsThoughItDidntHaveDefenderThisTurn = false;
        if (from != Majik.Core.Zones.ZoneType.Stack)
        {
            EvokeWasPaid = false;
            BlitzWasPaid = false;
        }
    }
}
