using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Combat;

/// <summary>
/// Live "who is attacking / blocking right now" membership for the current
/// combat (CR 508 / CR 509). The live engine drives combat through
/// <see cref="CombatFlow"/>, which holds its attacker/blocker plan only in
/// method-local <c>CombatPlan</c> objects — there was previously no per-game,
/// queryable combat-membership surface an in-response activated ability could
/// consult mid-combat. (<see cref="CombatManager.CurrentCombat"/> is a parallel
/// model the live <c>TurnDriver</c>/<see cref="CombatFlow"/> path does NOT
/// populate.)
///
/// <para>This registry is that surface. <see cref="CombatFlow"/> records each
/// declared attacker (right after CR 508.1 declaration, before the
/// declare-attackers priority window) and each declared blocker (right after
/// CR 509.1 declaration, before the declare-blockers priority window), and
/// <see cref="Clear"/>s the set when combat ends. Because the records are
/// installed BEFORE the combat priority windows run, an ability activated in
/// response during combat (e.g. Eiganjo, Seat of the Empire's channel —
/// "deal 4 damage to target attacking or blocking creature", CR 702.74) reads
/// a faithful live membership at both candidate-gathering and resolution.</para>
///
/// <para>It is a per-game ambient registry, installed by
/// <see cref="Majik.Core.Game.Game.EnterScope"/> via
/// <see cref="CombatMembershipRegistryProvider"/> and mirrored on the
/// <see cref="AttackRestrictionRegistry"/> / <c>AdditionalCombatQueue</c>
/// pattern: the orchestrator installs one instance, <see cref="CombatFlow"/>
/// writes to it, and effect closures read it via the provider's
/// <c>Current</c>. Outside a game scope (most unit tests) the provider resolves
/// a process-wide fallback, so direct callers work unchanged.</para>
/// </summary>
public sealed class CombatMembershipRegistry
{
    private readonly object _lock = new();
    private readonly HashSet<Permanent> _attacking = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Permanent> _blocking = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Permanent> _removed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Permanent> _blocked = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Permanent, object> _attacked = new(ReferenceEqualityComparer.Instance);

    /// <summary>CR 509.1 — blockers have been declared this combat: from then
    /// on each attacking creature is blocked or unblocked (CR 509.1h).</summary>
    public bool BlockersDeclared { get; private set; }

    /// <summary>CR 510.2 — combat damage has been dealt this combat.</summary>
    public bool CombatDamageDealt { get; private set; }

    /// <summary>Who is fighting the current combat (CR 506.2); null outside
    /// combat.</summary>
    public CombatParties? Parties { get; private set; }

    private readonly List<Majik.Core.Players.Agents.AttackerDeclaration> _putAttacking = new();
    private readonly List<Majik.Core.Players.Agents.BlockerDeclaration> _putBlocking = new();

    /// <summary>A combat begins: drop anything left of an earlier one.</summary>
    public void BeginCombat(Player attackingPlayer, Player defendingPlayer, IReadOnlyList<Player> players)
    {
        ArgumentNullException.ThrowIfNull(attackingPlayer);
        ArgumentNullException.ThrowIfNull(defendingPlayer);
        ArgumentNullException.ThrowIfNull(players);
        Clear();
        Parties = new CombatParties(attackingPlayer, defendingPlayer, players);
    }

    /// <summary>#4431 — record a creature put onto the battlefield attacking
    /// (CR 508.4). Written only by <see cref="EntersAttacking"/>.</summary>
    internal void RecordPutAttacking(Majik.Core.Players.Agents.AttackerDeclaration attack)
    {
        lock (_lock)
        {
            _attacking.Add(attack.Attacker);
            _removed.Remove(attack.Attacker);
            _attacked[attack.Attacker] = attack.DefendingPlayerOrPlaneswalker;
            _putAttacking.Add(attack);
        }
    }

    /// <summary>#4431 — record a creature put onto the battlefield blocking
    /// (CR 509.4).</summary>
    internal void RecordPutBlocking(Majik.Core.Players.Agents.BlockerDeclaration block)
    {
        lock (_lock)
        {
            _blocking.Add(block.Blocker);
            _removed.Remove(block.Blocker);
            // CR 509.1h, 509.4 — the attacker it is put blocking is blocked.
            _blocked.Add(block.Attacker);
            _putBlocking.Add(block);
        }
    }

    /// <summary>The creatures put onto the battlefield attacking this combat
    /// and still in it, with what each attacks.</summary>
    public IReadOnlyList<Majik.Core.Players.Agents.AttackerDeclaration> PutAttacking()
    {
        lock (_lock) { return _putAttacking.Where(a => _attacking.Contains(a.Attacker)).ToList(); }
    }

    /// <summary>The creatures put onto the battlefield blocking this combat
    /// and still in it.</summary>
    public IReadOnlyList<Majik.Core.Players.Agents.BlockerDeclaration> PutBlocking()
    {
        lock (_lock) { return _putBlocking.Where(b => _blocking.Contains(b.Blocker)).ToList(); }
    }

    /// <summary>Mark <paramref name="creature"/> as a declared attacker
    /// (CR 508.1) in the current combat.</summary>
    public void RecordAttacker(Permanent creature)
    {
        if (creature == null) return;
        lock (_lock) { _attacking.Add(creature); _removed.Remove(creature); }
    }

    /// <summary>CR 508.1b — record a declared attacker with the player or
    /// planeswalker it attacks, which <see cref="AttackedBy"/> answers.</summary>
    public void RecordAttacker(Majik.Core.Players.Agents.AttackerDeclaration attack)
    {
        ArgumentNullException.ThrowIfNull(attack);
        lock (_lock)
        {
            _attacking.Add(attack.Attacker);
            _removed.Remove(attack.Attacker);
            _attacked[attack.Attacker] = attack.DefendingPlayerOrPlaneswalker;
        }
    }

    /// <summary>CR 509.1 — record a declared block: the blocker is blocking
    /// and its attacker is a blocked creature (CR 509.1h).</summary>
    public void RecordBlock(Majik.Core.Players.Agents.BlockerDeclaration block)
    {
        ArgumentNullException.ThrowIfNull(block);
        lock (_lock)
        {
            _blocking.Add(block.Blocker);
            _removed.Remove(block.Blocker);
            _blocked.Add(block.Attacker);
        }
    }

    /// <summary>CR 509.1h — the declaration of blockers is complete: every
    /// attacking creature with no blocker declared for it is unblocked.</summary>
    public void MarkBlockersDeclared()
    {
        lock (_lock) { BlockersDeclared = true; }
    }

    /// <summary>CR 510.2 — this combat's damage has been dealt.</summary>
    public void MarkCombatDamageDealt()
    {
        lock (_lock) { CombatDamageDealt = true; }
    }

    /// <summary>
    /// CR 509.1h — <paramref name="creature"/> is an unblocked attacking
    /// creature: it is attacking, blockers have been declared, and none was
    /// declared for it (or put onto the battlefield blocking it). It stays
    /// blocked or unblocked until it leaves combat, whatever happens to its
    /// blockers. A creature put onto the battlefield attacking after blockers
    /// were declared is unblocked (CR 508.4, 509.1h).
    /// </summary>
    public bool IsUnblocked(Permanent creature)
    {
        if (creature == null) return false;
        lock (_lock) { return BlockersDeclared && _attacking.Contains(creature) && !_blocked.Contains(creature); }
    }

    /// <summary>CR 506.4c, 508.1b — the player or planeswalker
    /// <paramref name="creature"/> is attacking; null when it is not attacking
    /// or the declaration did not say.</summary>
    public object? AttackedBy(Permanent creature)
    {
        if (creature == null) return null;
        lock (_lock) { return _attacking.Contains(creature) && _attacked.TryGetValue(creature, out var what) ? what : null; }
    }

    /// <summary>Mark <paramref name="creature"/> as a declared blocker
    /// (CR 509.1) in the current combat.</summary>
    public void RecordBlocker(Permanent creature)
    {
        if (creature == null) return;
        lock (_lock) { _blocking.Add(creature); _removed.Remove(creature); }
    }

    /// <summary>Remove <paramref name="creature"/> from combat — it is no longer
    /// an attacker or a blocker (CR 506.4). Unlike <see cref="Clear"/> (which
    /// ends the whole combat), this drops a SINGLE creature while the rest of
    /// combat continues: e.g. a creature that regenerated (CR 701.15c), was made
    /// to stop attacking/blocking, or otherwise left combat without combat
    /// ending. A non-member is a no-op.</summary>
    public void RemoveFromCombat(Permanent creature)
    {
        if (creature == null) return;
        lock (_lock)
        {
            if (_attacking.Remove(creature) | _blocking.Remove(creature)) _removed.Add(creature);
            _attacked.Remove(creature);
            _blocked.Remove(creature);
            _putAttacking.RemoveAll(a => ReferenceEquals(a.Attacker, creature));
            _putBlocking.RemoveAll(b => ReferenceEquals(b.Blocker, creature));
        }
    }

    /// <summary>Drop all membership — called when a combat ends (CR 511.3) so
    /// the set never leaks an attacker/blocker into a later combat or the
    /// post-combat main phase.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _attacking.Clear();
            _blocking.Clear();
            _removed.Clear();
            _blocked.Clear();
            _attacked.Clear();
            _putAttacking.Clear();
            _putBlocking.Clear();
            BlockersDeclared = false;
            CombatDamageDealt = false;
            Parties = null;
        }
    }

    /// <summary>True iff <paramref name="creature"/> was attacking or blocking
    /// in this combat and has been removed from it (CR 506.4) — also when the
    /// same card is back on the battlefield as a new object (CR 400.7).</summary>
    public bool WasRemovedFromCombat(Permanent creature)
    {
        if (creature == null) return false;
        lock (_lock) { return _removed.Contains(creature); }
    }

    /// <summary>True iff <paramref name="creature"/> is a declared attacker in
    /// the current combat (CR 508.4 — "attacking" until removed from combat /
    /// combat ends).</summary>
    public bool IsAttacking(Permanent creature)
    {
        if (creature == null) return false;
        lock (_lock) { return _attacking.Contains(creature); }
    }

    /// <summary>True iff <paramref name="creature"/> is a declared blocker in
    /// the current combat (CR 509.1 — "blocking" until removed from combat /
    /// combat ends).</summary>
    public bool IsBlocking(Permanent creature)
    {
        if (creature == null) return false;
        lock (_lock) { return _blocking.Contains(creature); }
    }

    /// <summary>True iff <paramref name="creature"/> is attacking OR blocking in
    /// the current combat — the Eiganjo / Desert combat-state target gate.</summary>
    public bool IsAttackingOrBlocking(Permanent creature)
        => IsAttacking(creature) || IsBlocking(creature);

    /// <summary>Snapshot of the creatures currently attacking or blocking
    /// (de-duplicated by reference). Used by candidate gatherers to offer only
    /// legal targets (CR 601.2c).</summary>
    /// <summary>#4218 — the declared attackers of the current combat (CR 508.1),
    /// still in combat (CR 506.4).</summary>
    public IReadOnlyList<Permanent> Attacking()
    {
        lock (_lock) { return _attacking.ToList(); }
    }

    public IReadOnlyList<Permanent> AttackingOrBlocking()
    {
        lock (_lock)
        {
            var result = new List<Permanent>(_attacking.Count + _blocking.Count);
            foreach (var c in _attacking) result.Add(c);
            foreach (var c in _blocking)
            {
                if (!_attacking.Contains(c)) result.Add(c);
            }
            return result;
        }
    }
}

/// <summary>CR 506.2 — the attacking player, the player the combat is against,
/// and the game's players.</summary>
public sealed record CombatParties(
    Player AttackingPlayer, Player DefendingPlayer, IReadOnlyList<Player> Players);
