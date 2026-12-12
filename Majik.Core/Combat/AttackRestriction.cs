using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Combat;

/// <summary>
/// CR 508.1c, 508.1g, 802.3a — a restriction or a cost on attacking one
/// player, planeswalker or battle: "can't attack you"
/// (<see cref="CantAttackRestriction"/>), or Ghostly Prison's "Creatures can't
/// attack you unless their controller pays {2} for each creature attacking
/// you" (<see cref="PayPerAttackerRestriction"/>). It is asked about one
/// attacker and what that attacker would attack, so with several players it
/// touches only the attackers declared against the one it names. Registered
/// with the game's <see cref="AttackRestrictionRegistry"/>, which
/// <see cref="AttackRequest"/> reads: the defenders offered to each creature,
/// and the total cost of a declaration (CR 508.1h), paid once.
/// </summary>
public abstract class AttackRestriction
{
    /// <summary>Player or planeswalker this restriction protects.</summary>
    public abstract bool Protects(object defender);

    /// <summary>CR 508.1c — <paramref name="attacker"/> can't be declared
    /// attacking <paramref name="defender"/> at all.</summary>
    public virtual bool Forbids(Permanent attacker, object defender) => false;

    /// <summary>The generic mana <paramref name="attacker"/> costs to attack
    /// <paramref name="defender"/>; 0 when this asks nothing.</summary>
    public virtual int CostToAttack(Permanent attacker, object defender) => 0;
}

/// <summary>CR 508.1c, 802.3a — a creature can't attack some player,
/// planeswalker or battle ("enchanted creature can't attack you or
/// planeswalkers you control").</summary>
/// <param name="forbids">Whether that creature is kept from attacking that
/// defender now.</param>
public sealed class CantAttackRestriction(Func<Permanent, object, bool> forbids) : AttackRestriction
{
    public override bool Protects(object defender) => false;

    public override bool Forbids(Permanent attacker, object defender) => forbids(attacker, defender);
}

/// <summary>
/// CR 508.1d, 802.3a — one requirement about whom a creature attacks ("attacks
/// that player each combat if able"; goad's "attacks a player other than you if
/// able", CR 701.15b). A legal declaration obeys as many requirements as the
/// restrictions allow, counting this one for each creature it is obeyed by. The
/// plain "attacks each combat if able" is the creature's own marker
/// (<see cref="CombatAbilities.MustAttackEachCombat"/>).
/// </summary>
/// <param name="obeyedBy">Whether that creature attacking that defender obeys
/// this requirement; false for every defender of a creature it does not apply
/// to.</param>
public sealed class AttackRequirement(Func<Permanent, object, bool> obeyedBy)
{
    public bool ObeyedBy(Permanent attacker, object defender) => obeyedBy(attacker, defender);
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
public sealed class BlockCost
{
    private readonly Func<Permanent, Permanent, int>? _perPair;
    private readonly Func<Permanent, int>? _perBlocker;

    // Awesome Presence charges for blocking the enchanted attacker.
    public BlockCost(Func<Permanent, Permanent, int> genericFor) => _perPair = genericFor;

    private BlockCost(Func<Permanent, int> genericFor) => _perBlocker = genericFor;

    // Archangel of Tithes and War Cadence charge once for each creature declared.
    public static BlockCost PerBlocker(Func<Permanent, int> genericFor) => new(genericFor);

    internal bool IsPerBlocker => _perBlocker is not null;

    public int CostToBlock(Permanent blocker, Permanent attacker) =>
        _perBlocker?.Invoke(blocker) ?? _perPair!(blocker, attacker);
}

/// <summary>The restrictions, requirements and costs on attacking, and the costs
/// to block, in force in a game.</summary>
public sealed class AttackRestrictionRegistry
{
    private readonly List<AttackRestriction> _entries = new();
    private readonly List<AttackRequirement> _requirements = new();
    private readonly List<BlockCost> _blockCosts = new();
    public IReadOnlyList<AttackRestriction> Active => _entries.AsReadOnly();
    public void Register(AttackRestriction r) => _entries.Add(r);
    public void Unregister(AttackRestriction r) => _entries.Remove(r);
    public void Register(AttackRequirement r) => _requirements.Add(r);
    public void Unregister(AttackRequirement r) => _requirements.Remove(r);
    internal int BlockCostVersion { get; private set; }

    internal bool HasBlockCosts => _blockCosts.Count > 0;

    public void Register(BlockCost cost)
    {
        _blockCosts.Add(cost);
        BlockCostVersion++;
    }

    public void Unregister(BlockCost cost)
    {
        if (_blockCosts.Remove(cost)) BlockCostVersion++;
    }

    /// <summary>CR 508.1g — the generic mana <paramref name="attacker"/> costs
    /// to attack <paramref name="defender"/>, from every cost in force.</summary>
    public int CostToAttack(Permanent attacker, object defender) =>
        _entries.Sum(r => r.CostToAttack(attacker, defender));

    /// <summary>CR 508.1c — some restriction in force keeps
    /// <paramref name="attacker"/> from attacking <paramref name="defender"/>.</summary>
    public bool Forbids(Permanent attacker, object defender) =>
        _entries.Exists(r => r.Forbids(attacker, defender));

    /// <summary>CR 508.1d — how many of the requirements registered here
    /// <paramref name="attacker"/> obeys by attacking
    /// <paramref name="defender"/>.</summary>
    public int RequirementsObeyed(Permanent attacker, object defender) =>
        _requirements.Count(r => r.ObeyedBy(attacker, defender));

    /// <summary>CR 509.1d — the generic mana <paramref name="blocker"/> costs
    /// to block <paramref name="attacker"/>, from every cost in force.</summary>
    public int CostToBlock(Permanent blocker, Permanent attacker) =>
        _blockCosts.Sum(c => c.CostToBlock(blocker, attacker));

    // CR 509.1d — a blocker-wide cost is incurred at that blocker's first pair.
    // At the same pair, drop a pair-specific charge before dropping the whole blocker.
    internal IEnumerable<(BlockerDeclaration Block, bool PerBlocker, int Generic)> BlockCharges(
        IReadOnlyList<BlockerDeclaration> blocks)
    {
        if (!HasBlockCosts) yield break;
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        foreach (var block in blocks)
        {
            var first = seen.Add(block.Blocker);
            int wide = 0, pair = 0;
            foreach (var cost in _blockCosts)
            {
                if (!cost.IsPerBlocker) pair += cost.CostToBlock(block.Blocker, block.Attacker);
                else if (first) wide += cost.CostToBlock(block.Blocker, block.Attacker);
            }
            if (wide > 0) yield return (block, true, wide);
            if (pair > 0) yield return (block, false, pair);
        }
    }

    internal bool IsTaxed(Permanent blocker, Permanent attacker) =>
        CostToBlock(blocker, attacker) > 0;
}
