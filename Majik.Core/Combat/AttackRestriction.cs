using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Combat;

/// <summary>
/// CR 508.1g — a cost to attack: Ghostly Prison ("Creatures can't attack you
/// unless their controller pays {2} for each creature attacking you"),
/// Propaganda, Sphere of Safety. Registered with the game's
/// <see cref="AttackRestrictionRegistry"/>; <see cref="AttackRequest"/> totals
/// them for a declaration (CR 508.1h) and the total is paid once.
/// </summary>
public abstract class AttackRestriction
{
    /// <summary>Player or planeswalker this restriction protects.</summary>
    public abstract bool Protects(object defender);

    /// <summary>The generic mana <paramref name="attacker"/> costs to attack
    /// <paramref name="defender"/>; 0 when this asks nothing.</summary>
    public abstract int CostToAttack(Permanent attacker, object defender);
}

/// <summary>
/// Pay-N-per-attacker (CR 508.1g): "Creatures can't attack [you / you or
/// planeswalkers you control] unless their controller pays {cost} for each
/// creature [attacking that defender]."
///
/// The protected defender is the controlling player; optionally the
/// planeswalkers that player controls are also protected (Sphere of Safety —
/// "you or planeswalkers you control"). The cost is a
/// <see cref="Func{ManaCost}"/> evaluated when a declaration is judged, so a
/// dynamic tax (Sphere of Safety: {X} where X is the number of enchantments
/// the protected player controls) recomputes against the current board, while
/// a flat tax (Ghostly Prison / Propaganda: {2}) is just a constant.
/// </summary>
public sealed class PayPerAttackerRestriction : AttackRestriction
{
    private readonly Player _protectedPlayer;
    private readonly Func<ManaCost> _costPerAttacker;
    private readonly bool _protectsPlaneswalkers;
    private readonly Func<bool>? _isActive;

    private PayPerAttackerRestriction(
        Player protectedPlayer,
        Func<ManaCost> costPerAttacker,
        bool protectsPlaneswalkers,
        Func<bool>? isActive = null)
    {
        _protectedPlayer = protectedPlayer ?? throw new ArgumentNullException(nameof(protectedPlayer));
        _costPerAttacker = costPerAttacker ?? throw new ArgumentNullException(nameof(costPerAttacker));
        _protectsPlaneswalkers = protectsPlaneswalkers;
        _isActive = isActive;
    }

    /// <summary>The protected player.</summary>
    public Player ProtectedPlayer => _protectedPlayer;

    /// <summary>True when this restriction also protects the planeswalkers the
    /// protected player controls (Sphere of Safety).</summary>
    public bool ProtectsPlaneswalkers => _protectsPlaneswalkers;

    /// <summary>Ghostly Prison / Propaganda — flat {cost} per attacker on the
    /// protected player only. <paramref name="isActive"/>, when supplied, gates
    /// the paywall on the source enchantment still being on the battlefield, so
    /// the restriction auto-deactivates when the enchantment leaves (no LTB
    /// unregister needed — mirrors Static Prison's zone-guarded replacement).</summary>
    public static PayPerAttackerRestriction FlatMana(
        Player protectedPlayer, ManaCost cost, Func<bool>? isActive = null)
    {
        ArgumentNullException.ThrowIfNull(cost);
        return new PayPerAttackerRestriction(
            protectedPlayer, () => cost, protectsPlaneswalkers: false, isActive);
    }

    /// <summary>Sphere of Safety / Norn's Annex — dynamic per-attacker cost
    /// plus optional planeswalker protection. <paramref name="isActive"/> gates
    /// the paywall on the source still being on the battlefield (see
    /// <see cref="FlatMana"/>).</summary>
    public static PayPerAttackerRestriction Dynamic(
        Player protectedPlayer,
        Func<ManaCost> costPerAttacker,
        bool protectsPlaneswalkers = false,
        Func<bool>? isActive = null)
        => new(protectedPlayer, costPerAttacker, protectsPlaneswalkers, isActive);

    /// <summary>CR 508.1g — the cost the controller must pay for each attacker
    /// attacking the protected defender, evaluated now (so a dynamic tax sees
    /// the current board).</summary>
    public ManaCost CostPerAttacker => _costPerAttacker();

    /// <summary>True when the paywall is currently in force (the source
    /// enchantment is on the battlefield). Always true when no
    /// <c>isActive</c> gate was supplied.</summary>
    public bool IsActive => _isActive?.Invoke() ?? true;

    public override bool Protects(object defender)
    {
        if (!IsActive) return false;
        if (ReferenceEquals(defender, _protectedPlayer)) return true;
        // CR 711 — typed Permanent (not the Planeswalker subclass) so a
        // creature-front transform DFC flipped to its planeswalker back, which
        // carries a transient loyalty body (IsEffectivePlaneswalker) without
        // re-classing the runtime object, is also protected. Mirrors the
        // defender-side combat widening (Combat.TargetPlaneswalker /
        // CombatValidator.CanAttackPlaneswalker / DamageIntent.TargetPlaneswalker).
        if (_protectsPlaneswalkers && defender is Permanent pw && pw.IsEffectivePlaneswalker())
            return ReferenceEquals(pw.Controller, _protectedPlayer);
        return false;
    }

    public override int CostToAttack(Permanent attacker, object defender) =>
        Protects(defender) ? CostPerAttacker.TotalValue : 0;
}

/// <summary>CR 509.1d — a cost to block: "creatures can't block unless their
/// controller pays {cost} for each of those creatures".</summary>
/// <param name="genericFor">The generic mana the blocker costs to block that
/// attacker now; 0 when this asks nothing.</param>
public sealed class BlockCost(Func<Permanent, Permanent, int> genericFor)
{
    public int CostToBlock(Permanent blocker, Permanent attacker) => genericFor(blocker, attacker);
}

/// <summary>The costs to attack and to block in force in a game.</summary>
public sealed class AttackRestrictionRegistry
{
    private readonly List<AttackRestriction> _entries = new();
    private readonly List<BlockCost> _blockCosts = new();
    public IReadOnlyList<AttackRestriction> Active => _entries.AsReadOnly();
    public void Register(AttackRestriction r) => _entries.Add(r);
    public void Unregister(AttackRestriction r) => _entries.Remove(r);
    public void Register(BlockCost cost) => _blockCosts.Add(cost);
    public void Unregister(BlockCost cost) => _blockCosts.Remove(cost);

    /// <summary>CR 508.1g — the generic mana <paramref name="attacker"/> costs
    /// to attack <paramref name="defender"/>, from every cost in force.</summary>
    public int CostToAttack(Permanent attacker, object defender) =>
        _entries.Sum(r => r.CostToAttack(attacker, defender));

    /// <summary>CR 509.1d — the generic mana <paramref name="blocker"/> costs
    /// to block <paramref name="attacker"/>, from every cost in force.</summary>
    public int CostToBlock(Permanent blocker, Permanent attacker) =>
        _blockCosts.Sum(c => c.CostToBlock(blocker, attacker));
}
