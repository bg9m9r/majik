using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

/// <summary>
/// CR 508.1b, 802.3 — what one attacking creature attacks: a defending player,
/// or a planeswalker or battle of theirs. Every attack has a defending player
/// (CR 508.5, 802.2a): the player attacked, the controller of the planeswalker
/// or the protector of the battle, as it was when the creature began attacking
/// it. Ids only, so it is the same value in a simulated copy of the game.
/// </summary>
/// <param name="DefendingPlayer">The id of the defending player of this attack.</param>
/// <param name="Permanent">The planeswalker or battle attacked; null when the
/// player is attacked.</param>
public readonly record struct AttackTarget(Guid DefendingPlayer, ObjectRef? Permanent, bool IsBattle = false)
{
    /// <summary>The player is what is attacked.</summary>
    public bool IsPlayer => Permanent is null;

    /// <summary>An attack on <paramref name="player"/>.</summary>
    public static AttackTarget Player(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return new AttackTarget(player.Id, null);
    }

    /// <summary>An attack on <paramref name="planeswalker"/>, whose controller
    /// is the defending player (CR 508.5).</summary>
    public static AttackTarget Planeswalker(Permanent planeswalker)
    {
        ArgumentNullException.ThrowIfNull(planeswalker);
        var controller = planeswalker.Controller
            ?? throw new ArgumentException($"{planeswalker.Name} has no controller, so nobody defends it.", nameof(planeswalker));
        return new AttackTarget(controller.Id, planeswalker.Ref);
    }

    /// <summary>An attack on <paramref name="battle"/>, whose protector
    /// <paramref name="protector"/> is the defending player (CR 508.5).</summary>
    public static AttackTarget Battle(Permanent battle, Player protector)
    {
        ArgumentNullException.ThrowIfNull(battle);
        ArgumentNullException.ThrowIfNull(protector);
        return new AttackTarget(protector.Id, battle.Ref, IsBattle: true);
    }

    /// <summary>The target a declaration names
    /// (<see cref="AttackerDeclaration.DefendingPlayerOrPlaneswalker"/>): a
    /// player or a permanent. Null for anything else.</summary>
    public static AttackTarget? From(object? playerOrPermanent) => playerOrPermanent switch
    {
        Player player => Player(player),
        Permanent { IsBattle: true } battle => Services.BattleProtection.Protector(battle) is { } protector
            ? Battle(battle, protector) : null,
        Permanent { Controller: not null } permanent => Planeswalker(permanent),
        _ => null,
    };
}

/// <summary>One creature that is attacking (CR 508.1k, 508.4).</summary>
/// <param name="Attacker">The attacking creature.</param>
/// <param name="Target">What it attacks.</param>
/// <param name="Declared">True when it was declared as an attacker (CR 508.1);
/// false when it was put onto the battlefield attacking, which is "attacking"
/// but never "attacked" (CR 508.4).</param>
public sealed record Attack(ObjectRef Attacker, AttackTarget Target, bool Declared)
{
    public int? Band { get; init; }
}

/// <summary>One creature blocking one attacking creature (CR 509.1g, 509.4).</summary>
/// <param name="Blocker">The blocking creature.</param>
/// <param name="Attacker">The creature it blocks. It may be gone: the blocker
/// stays a blocking creature (CR 509.1g).</param>
/// <param name="Declared">True when it was declared as a blocker (CR 509.1);
/// false when it was put onto the battlefield blocking, which is "blocking"
/// but never "blocked" (CR 509.4).</param>
public sealed record Block(ObjectRef Blocker, ObjectRef Attacker, bool Declared);

/// <summary>
/// CR 506 to 511 — one combat as data of the game
/// (<see cref="Majik.Core.Game.Game.Combat"/>; null when no creature is
/// attacking): who the attacking player is, what each attacking creature
/// attacks, which creatures block which, which attackers are blocked, and what
/// attacked and blocked earlier in this combat. <see cref="CombatFlow"/>
/// writes it and everything else reads it.
///
/// <para><b>Shaped for any number of players.</b> An attack names its own
/// target and with it its own defending player (CR 802.2a, 802.3). Nothing
/// here is "the defender" of the combat: the defending players are every
/// opponent of the attacking player (<see cref="DefendingPlayers"/>, CR
/// 802.2), and the ones who declare blockers are those something attacks
/// (<see cref="AttackedPlayers"/>, CR 802.4).</para>
///
/// <para><b>Keyed by object.</b> Creatures and what they attack are named by
/// <see cref="ObjectRef"/>, never held. A permanent that leaves the
/// battlefield is another object when it returns (CR 400.7), so it is out of
/// combat without anything removing it (CR 506.4), and an attacked
/// planeswalker that leaves is no longer attacked (CR 506.4c). A face-down
/// creature turned face up is the same object and stays in combat (CR
/// 708.8). Every query answers for objects on the battlefield now; a record
/// of one that has gone answers nothing, except what it was attacking (CR
/// 508.5).</para>
///
/// <para>Ids and values only: a simulated copy of the game gets the same
/// record (<see cref="Majik.Core.Game.GameBuilder.BuildCopy"/>), which is how
/// a copy made in the middle of a combat is in that combat.</para>
/// </summary>
public sealed class CombatState
{
    private sealed record Data(
        ImmutableList<Attack> Attacks,
        ImmutableList<Block> Blocks,
        ImmutableHashSet<ObjectRef> Blocked,
        ImmutableDictionary<ObjectRef, Attack> EverAttacking,
        ImmutableHashSet<ObjectRef> EverBlocking,
        bool BlockersDeclared,
        bool CombatDamageDealt)
    {
        public bool HasDeclaredBands { get; init; }

        public static readonly Data Empty = new(
            ImmutableList<Attack>.Empty,
            ImmutableList<Block>.Empty,
            ImmutableHashSet<ObjectRef>.Empty,
            ImmutableDictionary<ObjectRef, Attack>.Empty,
            ImmutableHashSet<ObjectRef>.Empty,
            BlockersDeclared: false,
            CombatDamageDealt: false);
    }

    private readonly Majik.Core.Game.Game _game;

    /// <summary>No object: what the attackers of a planeswalker or battle that
    /// was removed from combat are attacking (CR 506.4c).</summary>
    private static readonly ObjectRef NothingAttacked = new(Guid.Empty, 0);

    // One immutable value, replaced whole: a reader off the game's flow (a
    // snapshot for a client) sees one consistent combat.
    private volatile Data _data = Data.Empty;

    internal CombatState(Majik.Core.Game.Game game, Player attackingPlayer)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(attackingPlayer);
        _game = game;
        AttackingPlayerId = attackingPlayer.Id;
    }

    /// <summary>The same combat for <paramref name="game"/>, a simulated copy
    /// of the game <paramref name="source"/> belongs to: its cards and players
    /// have the source's ids, so the record needs no translation.</summary>
    internal CombatState(Majik.Core.Game.Game game, CombatState source)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(source);
        _game = game;
        AttackingPlayerId = source.AttackingPlayerId;
        _data = source._data;
    }

    // ------------------------------------------------------------------
    // The players
    // ------------------------------------------------------------------

    /// <summary>The game this combat is fought in.</summary>
    internal Majik.Core.Game.Game Game => _game;

    /// <summary>CR 506.2 — the id of the attacking player.</summary>
    public Guid AttackingPlayerId { get; }

    /// <summary>CR 506.2 — the attacking player.</summary>
    public Player AttackingPlayer => PlayerOf(AttackingPlayerId)
        ?? throw new InvalidOperationException("The attacking player is not seated in this game.");

    /// <summary>
    /// CR 802.2 — the defending players: every opponent of the attacking
    /// player still in the game, in turn order after the attacking player
    /// (APNAP order, CR 101.4). In a two-player game, the other player (CR
    /// 506.2).
    /// </summary>
    public IReadOnlyList<Player> DefendingPlayers =>
        PlayersAfterTheAttackingPlayer().Where(p => !p.HasLost).ToList();

    /// <summary>
    /// CR 802.4 — the defending players something attacks: each player who is
    /// attacked, controls an attacked planeswalker or protects an attacked
    /// battle. These declare blockers, in this order (APNAP).
    /// </summary>
    public IReadOnlyList<Player> AttackedPlayers
    {
        get
        {
            var attacked = LiveAttacks().Select(a => a.Record.Target.DefendingPlayer).ToHashSet();
            return PlayersAfterTheAttackingPlayer().Where(p => !p.HasLost && attacked.Contains(p.Id)).ToList();
        }
    }

    // ------------------------------------------------------------------
    // The record
    // ------------------------------------------------------------------

    /// <summary>The attacking creatures, in the order they were declared or
    /// arrived, each with what it attacks.</summary>
    public IReadOnlyList<Attack> Attacks => LiveAttacks().Select(a => a.Record).ToList();

    /// <summary>The blocks of the creatures that are blocking, in the order
    /// they were declared or arrived.</summary>
    public IReadOnlyList<Block> Blocks => LiveBlocks().Select(b => b.Record).ToList();

    /// <summary>CR 509.1h — the attacking creatures that are blocked. One stays
    /// blocked when every creature blocking it has gone.</summary>
    public IReadOnlyList<ObjectRef> Blocked
    {
        get
        {
            var blocked = _data.Blocked;
            return LiveAttacks().Select(a => a.Record.Attacker).Where(blocked.Contains).ToList();
        }
    }

    /// <summary>Every creature that has been attacking in this combat, with
    /// what it attacked, also once it has left combat (CR 508.5).</summary>
    public IReadOnlyCollection<Attack> AttackedThisCombat => _data.EverAttacking.Values.ToList();

    /// <summary>Every creature that has been blocking in this combat, also once
    /// it has left combat.</summary>
    public IReadOnlyCollection<ObjectRef> BlockedThisCombat => _data.EverBlocking;

    /// <summary>CR 509.1 — blockers have been declared this combat: from then
    /// on each attacking creature is blocked or unblocked (CR 509.1h).</summary>
    public bool BlockersDeclared => _data.BlockersDeclared;

    /// <summary>CR 510.2 — combat damage has been dealt this combat.</summary>
    public bool CombatDamageDealt => _data.CombatDamageDealt;

    // ------------------------------------------------------------------
    // Questions about one permanent
    // ------------------------------------------------------------------

    /// <summary>CR 508.1k, 508.4 — <paramref name="creature"/> is an attacking
    /// creature.</summary>
    public bool IsAttacking(Permanent? creature) => AttackOf(creature) is not null;

    /// <summary>CR 506.5 — the creature is attacking and no other creature is attacking.</summary>
    internal bool IsAttackingAlone(Permanent creature)
    {
        if (!IsAttacking(creature)) return false;
        return _data.Attacks.Count == 1 || !_data.Attacks.Any(attack =>
            attack.Attacker != creature.Ref && OnBattlefield(attack.Attacker) is not null);
    }

    /// <summary>CR 509.1g, 509.4 — the current attack assignments of a blocking creature.</summary>
    internal IEnumerable<ObjectRef> AttackerRefsBlockedBy(Permanent blocker) =>
        AttackersBlockedBy(blocker).Select(attacker => attacker.Ref);

    /// <summary>CR 509.1g, 509.4 — <paramref name="creature"/> is a blocking
    /// creature.</summary>
    public bool IsBlocking(Permanent? creature)
    {
        if (creature is null || creature.Zone != ZoneType.Battlefield) return false;
        var self = creature.Ref;
        foreach (var block in _data.Blocks)
        {
            if (block.Blocker == self) return true;
        }
        return false;
    }

    /// <summary><paramref name="creature"/> is attacking or blocking.</summary>
    public bool IsAttackingOrBlocking(Permanent? creature) => IsAttacking(creature) || IsBlocking(creature);

    /// <summary>CR 509.1h — <paramref name="creature"/> is a blocked creature:
    /// it is attacking and a creature was declared as a blocker for it, or put
    /// onto the battlefield blocking it. It stays blocked whatever happens to
    /// its blockers.</summary>
    public bool IsBlocked(Permanent? creature) =>
        AttackOf(creature) is { } attack && _data.Blocked.Contains(attack.Attacker);

    /// <summary>CR 509.1h — <paramref name="creature"/> is an unblocked
    /// creature: it is attacking, blockers have been declared, and none was
    /// declared for it. One put onto the battlefield attacking after blockers
    /// were declared is unblocked (CR 508.4).</summary>
    public bool IsUnblocked(Permanent? creature)
    {
        var data = _data;
        return data.BlockersDeclared && AttackOf(creature) is { } attack && !data.Blocked.Contains(attack.Attacker);
    }

    /// <summary>The attack of <paramref name="creature"/>; null when it is not
    /// attacking.</summary>
    public Attack? AttackOf(Permanent? creature)
    {
        if (creature is null || creature.Zone != ZoneType.Battlefield) return null;
        var self = creature.Ref;
        foreach (var attack in _data.Attacks)
        {
            if (attack.Attacker == self) return attack;
        }
        return null;
    }

    /// <summary>Whether any attack declaration in this combat used a band.</summary>
    public bool HasDeclaredBands => _data.HasDeclaredBands;

    internal ImmutableDictionary<ObjectRef, int> LiveBands() =>
        LiveAttacks().Where(a => a.Record.Band is not null)
            .ToImmutableDictionary(a => a.Record.Attacker, a => a.Record.Band!.Value);

    /// <summary>Whether two distinct attackers are still members of the same declared band (CR 702.22e-f).</summary>
    internal bool AreBandmates(Permanent source, Permanent candidate) =>
        source.Ref != candidate.Ref && AttackOf(source)?.Band is { } band && AttackOf(candidate)?.Band == band;

    /// <summary>CR 702.22e-f — the other live members of this attacker's declared band.</summary>
    public IReadOnlyList<Permanent> BandmatesOf(Permanent attacker) =>
        AttackOf(attacker)?.Band is { } band
            ? LiveAttacks().Where(a => a.Record.Band == band && a.Record.Attacker != attacker.Ref)
                .Select(a => a.Creature).ToArray()
            : [];

    /// <summary>
    /// CR 508.1b — the player, planeswalker or battle
    /// <paramref name="creature"/> is attacking. Null when it is not attacking,
    /// and when the planeswalker or battle it attacks has gone: it is still an
    /// attacking creature, attacking nothing (CR 506.4c).
    /// </summary>
    public object? DefenderOf(Permanent? creature) =>
        AttackOf(creature) is { } attack ? Resolve(attack.Target) : null;

    /// <summary>CR 704.5w — an attacking creature is attacking <paramref name="permanent"/>.</summary>
    internal bool IsBeingAttacked(Permanent permanent) =>
        _data.Attacks.Any(a => a.Target.Permanent == permanent.Ref && OnBattlefield(a.Attacker) is not null
            && ReferenceEquals(Resolve(a.Target), permanent));

    /// <summary>
    /// CR 508.5, 802.2a — the defending player for <paramref name="creature"/>:
    /// the player it attacks, the controller of the planeswalker it attacks or
    /// the protector of the battle it attacks. For a creature no longer
    /// attacking, the one it was attacking before it left combat. Null when it
    /// has not been attacking in this combat.
    /// </summary>
    public Player? DefendingPlayerOf(Permanent? creature) =>
        creature is null ? null : DefendingPlayerOf(creature.Ref);

    // CR 702.19e preserves the defending seat when the attacked planeswalker leaves combat.
    internal Player? RemovedPlaneswalkerDefender(Permanent creature) =>
        _data.EverAttacking.TryGetValue(creature.Ref, out var attack)
        && attack.Target is { IsBattle: false, IsPlayer: false }
            ? PlayerOf(attack.Target.DefendingPlayer)
            : null;

    /// <inheritdoc cref="DefendingPlayerOf(Permanent?)"/>
    public Player? DefendingPlayerOf(ObjectRef creature) =>
        _data.EverAttacking.TryGetValue(creature, out var attack) ? PlayerOf(attack.Target.DefendingPlayer) : null;

    // ------------------------------------------------------------------
    // Lists
    // ------------------------------------------------------------------

    /// <summary>The attacking creatures, in the order they were declared or
    /// arrived.</summary>
    public IReadOnlyList<Permanent> AttackingCreatures() => LiveAttacks().Select(a => a.Creature).ToList();

    /// <summary>The creatures attacking <paramref name="defendingPlayer"/>, a
    /// planeswalker they control or a battle they protect (CR 802.4a).</summary>
    public IReadOnlyList<Permanent> AttackingCreatures(Player defendingPlayer)
    {
        ArgumentNullException.ThrowIfNull(defendingPlayer);
        return LiveAttacks()
            .Where(a => a.Record.Target.DefendingPlayer == defendingPlayer.Id)
            .Select(a => a.Creature)
            .ToList();
    }

    /// <summary>The blocking creatures, each once, in the order they were
    /// declared or arrived.</summary>
    public IReadOnlyList<Permanent> BlockingCreatures()
    {
        var result = new List<Permanent>();
        foreach (var (_, blocker) in LiveBlocks())
        {
            if (!result.Any(b => ReferenceEquals(b, blocker))) result.Add(blocker);
        }
        return result;
    }

    /// <summary>The attacking creatures, then the blocking creatures.</summary>
    public IReadOnlyList<Permanent> AttackingOrBlocking()
    {
        var result = new List<Permanent>(AttackingCreatures());
        foreach (var blocker in BlockingCreatures())
        {
            if (!result.Any(c => ReferenceEquals(c, blocker))) result.Add(blocker);
        }
        return result;
    }

    /// <summary>The creatures blocking <paramref name="attacker"/> that are
    /// still in combat, in the order they were declared or arrived.</summary>
    public IReadOnlyList<Permanent> BlockersOf(Permanent attacker)
    {
        ArgumentNullException.ThrowIfNull(attacker);
        if (!IsAttacking(attacker)) return Array.Empty<Permanent>();
        var self = attacker.Ref;
        return LiveBlocks().Where(b => b.Record.Attacker == self).Select(b => b.Creature).ToList();
    }

    /// <summary>The attacking creatures <paramref name="blocker"/> is blocking
    /// that are still in combat, in attack order.</summary>
    public IReadOnlyList<Permanent> AttackersBlockedBy(Permanent blocker)
    {
        ArgumentNullException.ThrowIfNull(blocker);
        if (blocker.Zone != ZoneType.Battlefield) return Array.Empty<Permanent>();
        var self = blocker.Ref;
        var blocked = _data.Blocks.Where(b => b.Blocker == self).Select(b => b.Attacker).ToHashSet();
        if (blocked.Count == 0) return Array.Empty<Permanent>();
        return LiveAttacks().Where(a => blocked.Contains(a.Record.Attacker)).Select(a => a.Creature).ToList();
    }

    // ------------------------------------------------------------------
    // Changes: the combat flow's, and the effects that say "attacking",
    // "blocking" or "remove from combat"
    // ------------------------------------------------------------------

    /// <summary>CR 508.1k — each declared creature becomes an attacking
    /// creature, all of them before anything triggers on the attack.</summary>
    internal void DeclareAttackers(IEnumerable<Majik.Core.Players.Agents.AttackerDeclaration> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        foreach (var attack in declared)
        {
            var target = AttackTarget.From(attack.DefendingPlayerOrPlaneswalker)
                ?? throw new ArgumentException(
                    $"{attack.Attacker.Name} is declared attacking something that is neither a player nor a permanent (CR 506.3).",
                    nameof(declared));
            AddAttack(attack.Attacker, target, declared: true, attack.Band);
            attack.Attacker.NoteAttackedOnTurn(Game.TurnNumber);
        }
    }

    /// <summary>CR 508.4 — <paramref name="creature"/>, just put onto the
    /// battlefield attacking, is attacking <paramref name="target"/>. It was
    /// never declared.</summary>
    internal void PutAttacking(Permanent creature, AttackTarget target) =>
        AddAttack(creature, target, declared: false);

    private void AddAttack(Permanent creature, AttackTarget target, bool declared, int? band = null)
    {
        ArgumentNullException.ThrowIfNull(creature);
        var data = _data;
        var self = creature.Ref;
        if (data.Attacks.Any(a => a.Attacker == self)) return;
        var attack = new Attack(self, target, declared) { Band = band };
        _data = data with
        {
            Attacks = data.Attacks.Add(attack),
            HasDeclaredBands = data.HasDeclaredBands || band is not null,
            EverAttacking = data.EverAttacking.SetItem(self, attack),
        };
    }

    /// <summary>CR 509.1g, 509.1h — each declared creature becomes a blocking
    /// creature and its attacker a blocked one; the declaration is complete, so
    /// every other attacking creature is unblocked.</summary>
    internal void DeclareBlockers(IEnumerable<Majik.Core.Players.Agents.BlockerDeclaration> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        var added = new List<(Permanent Blocker, Permanent Attacker)>();
        var declarations = declared as IReadOnlyList<Majik.Core.Players.Agents.BlockerDeclaration> ?? declared.ToList();
        foreach (var block in declarations)
            Add(block.Blocker, block.Attacker, declared: true);
        if (HasDeclaredBands)
            foreach (var block in declarations)
                foreach (var bandmate in BandmatesOf(block.Attacker))
                    Add(block.Blocker, bandmate, declared: false);
        _data = _data with { BlockersDeclared = true };
        foreach (var (blocker, attacker) in added)
            Flanking.OnBlocked(Game.Services.Triggers, attacker, blocker);

        void Add(Permanent blocker, Permanent attacker, bool declared)
        {
            if (AddBlock(blocker, attacker, declared)) added.Add((blocker, attacker));
        }
    }

    /// <summary>CR 509.4 — <paramref name="blocker"/>, just put onto the
    /// battlefield blocking, is blocking <paramref name="attacker"/>, which is
    /// a blocked creature from now on (CR 509.1h). It was never declared.</summary>
    internal void PutBlocking(Permanent blocker, Permanent attacker)
    {
        var added = new List<Permanent>();
        if (AddBlock(blocker, attacker, declared: false)) added.Add(attacker);
        foreach (var bandmate in BandmatesOf(attacker))
            if (AddBlock(blocker, bandmate, declared: false)) added.Add(bandmate);
        foreach (var blocked in added)
            Flanking.OnBlocked(Game.Services.Triggers, blocked, blocker);
    }

    private bool AddBlock(Permanent blocker, Permanent attacker, bool declared)
    {
        ArgumentNullException.ThrowIfNull(blocker);
        ArgumentNullException.ThrowIfNull(attacker);
        var data = _data;
        var block = new Block(blocker.Ref, attacker.Ref, declared);
        if (data.Blocks.Any(b => b.Blocker == block.Blocker && b.Attacker == block.Attacker)) return false;
        _data = data with
        {
            Blocks = data.Blocks.Add(block),
            Blocked = data.Blocked.Add(block.Attacker),
            EverBlocking = data.EverBlocking.Add(block.Blocker),
        };
        return true;
    }

    /// <summary>CR 509.1h, 702.22i — an effect makes this attacker and its band blocked,
    /// without making any creature a blocker.</summary>
    public void MakeBlocked(Permanent attacker)
    {
        if (!IsUnblocked(attacker)) return;
        _data = _data with { Blocked = _data.Blocked.Add(attacker.Ref).Union(BandmatesOf(attacker).Select(a => a.Ref)) };
    }

    /// <summary>CR 510.2 — this combat's damage has been dealt.</summary>
    internal void MarkCombatDamageDealt() => _data = _data with { CombatDamageDealt = true };

    /// <summary>
    /// CR 506.4 — remove <paramref name="permanent"/> from combat, for an
    /// effect that says so, a creature that regenerates (CR 701.19c) or a
    /// permanent whose controller changed: it stops being an attacking,
    /// blocking, blocked and unblocked creature, and the rest of the combat
    /// goes on. An attacker it was blocking stays blocked (CR 509.1h). A
    /// planeswalker or battle that was attacked is no longer attacked: its
    /// attackers go on attacking nothing (CR 506.4c). A permanent that leaves
    /// the battlefield needs no call: it is no longer the object recorded here.
    /// </summary>
    public void RemoveFromCombat(Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        var data = _data;
        var self = permanent.Ref;
        _data = data with
        {
            Attacks = data.Attacks.RemoveAll(a => a.Attacker == self)
                .ConvertAll(a => a.Target.Permanent == self
                    ? a with { Target = a.Target with { Permanent = NothingAttacked } }
                    : a),
            Blocks = data.Blocks.RemoveAll(b => b.Blocker == self),
            Blocked = data.Blocked.Remove(self),
        };
    }

    // ------------------------------------------------------------------
    // Resolution: a record names an object; the object is found on the
    // battlefield or it is gone.
    // ------------------------------------------------------------------

    // CR 506.4. Once an object stops being a combatant, a later type change
    // cannot make it rejoin that combat. Keep the defending seat for CR 508.5.
    internal void ReconcileBattleTypes()
    {
        var data = _data;
        var combatants = data.Attacks.Select(a => a.Attacker).Concat(data.Blocks.Select(b => b.Blocker)).Distinct();
        foreach (var reference in combatants)
            if (OnBattlefield(reference) is { IsBattle: true } battle) RemoveFromCombat(battle);

        var attacks = _data.Attacks;
        foreach (var attack in attacks)
        {
            if (!attack.Target.IsBattle || attack.Target.Permanent is not { } reference ||
                reference == NothingAttacked || Resolve(attack.Target) is not null) continue;
            _data = _data with
            {
                Attacks = _data.Attacks.Replace(attack,
                    attack with { Target = attack.Target with { Permanent = NothingAttacked } }),
            };
        }
    }

    private List<(Attack Record, Permanent Creature)> LiveAttacks()
    {
        var attacks = _data.Attacks;
        var result = new List<(Attack, Permanent)>(attacks.Count);
        foreach (var attack in attacks)
        {
            if (OnBattlefield(attack.Attacker) is { } creature) result.Add((attack, creature));
        }
        return result;
    }

    private List<(Block Record, Permanent Creature)> LiveBlocks()
    {
        var blocks = _data.Blocks;
        var result = new List<(Block, Permanent)>(blocks.Count);
        foreach (var block in blocks)
        {
            if (OnBattlefield(block.Blocker) is { } creature) result.Add((block, creature));
        }
        return result;
    }

    private object? Resolve(AttackTarget target)
    {
        if (target.Permanent is not { } reference) return PlayerOf(target.DefendingPlayer);
        if (OnBattlefield(reference) is not { } permanent) return null;
        if (!target.IsBattle) return permanent;
        // CR 506.4e. A battle that is still a planeswalker can stay under attack
        // if the planeswalker's controller is the seat defending it.
        return permanent.IsBattle || (permanent.IsEffectivePlaneswalker()
            && permanent.Controller?.Id == target.DefendingPlayer) ? permanent : null;
    }

    private Permanent? OnBattlefield(ObjectRef reference)
    {
        foreach (var player in _game.Players)
        {
            var cards = player.Zones.Battlefield.CardsView;
            for (var i = 0; i < cards.Count; i++)
            {
                if (cards[i] is Permanent permanent && permanent.Ref == reference) return permanent;
            }
        }
        return null;
    }

    private Player? PlayerOf(Guid id)
    {
        foreach (var player in _game.Players)
        {
            if (player.Id == id) return player;
        }
        return null;
    }

    /// <summary>The players after the attacking player in turn order (CR 101.4:
    /// APNAP order without its first, the active player).</summary>
    private IEnumerable<Player> PlayersAfterTheAttackingPlayer()
    {
        return Services.ApnapOrdering.Players(_game.Players, PlayerOf(AttackingPlayerId)).Skip(1);
    }
}
