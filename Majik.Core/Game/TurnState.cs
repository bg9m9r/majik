using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using System.Collections.Generic;

namespace Majik.Core.Game;

/// <summary>
/// Per-turn event tally. Reset at the start of each turn (Rule 800 series).
/// Cards and abilities consult this to enable conditional triggers and costs
/// (revolt — Rule 702.104, connive X, opponent-draw watchers, etc.).
///
/// Owned by <see cref="TurnDriver"/>; counters are incremented by subscribing
/// to <see cref="Majik.Core.Events.CardMovedEvent"/> and
/// <see cref="Majik.Core.Events.CardDrawnEvent"/> on the game's event bus.
/// </summary>
public sealed class TurnState
{
    /// <summary>Total number of creatures that died this turn (Rule 702.104b).</summary>
    public int CreaturesDiedThisTurn { get; private set; }

    /// <summary>
    /// Total number of attacking creatures declared this turn (CR 508.1),
    /// CUMULATIVE across every combat phase the turn contained. Reset each turn.
    /// Incremented by the attacker-declaration subscriber in
    /// <see cref="TurnDriver"/> (mirrors how <see cref="CreaturesDiedThisTurn"/>
    /// is event-driven).
    ///
    /// <para>This is the turn SUM — NOT the right value for "number of attacking
    /// creatures" effects (Raffine, Scheming Seer), which CR 508.1 scopes to the
    /// CURRENT combat. On an extra-combat turn (Aggravated Assault, Relentless
    /// Assault, Combat Celebrant) this tally over-counts the current combat.
    /// Use <see cref="AttackersDeclaredThisCombat"/> for current-combat X.</para>
    /// </summary>
    public int AttackersDeclaredThisTurn { get; private set; }

    /// <summary>
    /// Number of attacking creatures declared in the CURRENT combat phase
    /// (CR 508.1). Reset at the beginning of each combat phase
    /// (<see cref="BeginCombat"/>, driven by <see cref="TurnDriver"/>) and
    /// accumulated by <see cref="RecordAttackersDeclared"/> as attackers are
    /// declared. This is the value "X = the number of attacking creatures"
    /// effects (Raffine, Scheming Seer; data-driven <c>attackers_this_turn</c>
    /// source) read, so extra-combat turns do not over-count X by summing both
    /// combats.
    /// </summary>
    public int AttackersDeclaredThisCombat { get; private set; }

    /// <summary>Total number of permanents that left the battlefield this turn.</summary>
    public int PermanentsLeftBattlefieldThisTurn { get; private set; }

    private readonly Dictionary<Guid, int> _creaturesDiedByController = new();
    private readonly Dictionary<Guid, int> _permanentsLeftByController = new();
    private readonly Dictionary<Guid, int> _cardsDrawnByPlayer = new();

    // Per-player set of colours of spells they have cast this turn (CR 105).
    // Veil of Summer + similar "opponent has cast a {colour} spell this turn"
    // riders read this. A colourless spell (no entry) contributes no colours.
    private readonly Dictionary<Guid, HashSet<ManaColor>> _spellColorsCastByPlayer = new();

    // Per-player count of spells cast this turn (any colour, including
    // colourless). Damping Sphere's cost rider ("Each spell a player casts
    // costs {1} more to cast for each other spell that player has cast this
    // turn") reads this.
    private readonly Dictionary<Guid, int> _spellsCastByPlayer = new();

    // Per-player count of NONCREATURE spells cast this turn (CR 205.3 /
    // 302.1 — a noncreature spell is any spell whose card is not a creature
    // spell). Read by Magebane Lizard ("Whenever a player casts a noncreature
    // spell, this creature deals damage to that player equal to the number of
    // noncreature spells they've cast this turn"). A strict subset of
    // _spellsCastByPlayer — incremented only when the cast spell is NOT a
    // creature spell.
    private readonly Dictionary<Guid, int> _noncreatureSpellsCastByPlayer = new();

    // Per-player count of lands that have entered the battlefield under
    // their control this turn. Read by landfall-conditional spells
    // (Searing Blaze — CR 702.142 / "Whenever a land you control enters")
    // that need to ask the question "did a land enter under this player's
    // control this turn?" at spell resolution rather than via a printed
    // landfall trigger.
    private readonly Dictionary<Guid, int> _landsEnteredByController = new();

    // Per-player count of cards cycled this turn (CR 702.32). Driven by
    // CardCycledEvent subscribers (TurnDriver). Read by Hollow One's
    // self-cost-reduction reducer ("This spell costs {2} less to cast for
    // each card you've cycled or discarded this turn").
    private readonly Dictionary<Guid, int> _cyclesByPlayer = new();

    // Per-player count of cards discarded this turn (CR 701.16). Driven by
    // CardMovedEvent(Hand → Graveyard) subscribers (TurnDriver) — the
    // discarder is the moved card's owner. Read by Hollow One's
    // self-cost-reduction reducer alongside _cyclesByPlayer. Counts every
    // hand → graveyard move, regardless of source (player discard, opponent-
    // forced discard, "discard a card" cost payments — all qualify per CR
    // 701.16a).
    private readonly Dictionary<Guid, int> _discardsByPlayer = new();

    // Per-permanent set of references that entered the battlefield this turn.
    // Read by "creatures that entered the battlefield this turn" effects
    // (Force of Despair — CR 109.5 / CR 700.6) at spell resolution. Reference
    // equality (HashSet default) is the right comparer because the rule
    // text targets the SPECIFIC permanent that ETB'd this turn — a creature
    // that left + re-entered counts only for its newest ETB (cleared via
    // re-ETB; see RecordPermanentEnteredBattlefield).
    private readonly HashSet<Permanent> _permanentsEnteredThisTurn = new();

    // Per-controller set of permanent CARDS that moved Battlefield → Graveyard
    // this turn. Read by Faith's Reward (CR 121 — "return all permanent cards
    // in your graveyard that were put there from the battlefield this turn")
    // at spell resolution. Reference equality keyed on the card object so a
    // creature that died, was reanimated, and died again is tracked correctly
    // (HashSet semantics — the second death replaces the first entry but the
    // identity stays the same; both deaths satisfy the rule). Tokens that
    // ceased to exist via SBA 704.5d are recorded too — but the printed
    // "permanent CARDS" filter excludes tokens at resolution (tokens are not
    // cards in zones after SBA), so callers should re-check zone membership
    // when returning.
    private readonly Dictionary<Guid, HashSet<ICard>> _permanentsToGraveyardByController = new();

    /// <summary>
    /// How many creatures controlled by <paramref name="player"/> died this turn.
    /// </summary>
    public int CreaturesDiedByController(Player player) =>
        _creaturesDiedByController.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// How many permanents controlled by <paramref name="player"/> left the
    /// battlefield this turn (all permanent types, not just creatures).
    /// </summary>
    public int PermanentsLeftByController(Player player) =>
        _permanentsLeftByController.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// How many cards <paramref name="player"/> has drawn this turn.
    /// </summary>
    public int CardsDrawnByPlayer(Player player) =>
        _cardsDrawnByPlayer.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// Whether revolt is active for <paramref name="player"/> — i.e. at least one
    /// permanent they controlled left the battlefield this turn (Rule 702.104a).
    /// </summary>
    public bool RevoltActive(Player player) => PermanentsLeftByController(player) > 0;

    /// <summary>
    /// Called when a creature dies (moves to any zone from the battlefield
    /// while it has the Creature card type). Increments both the global
    /// counter and the per-controller bucket.
    /// </summary>
    public void RecordCreatureDied(Player? formerController)
    {
        CreaturesDiedThisTurn++;
        if (formerController != null)
        {
            _creaturesDiedByController[formerController.Id] =
                _creaturesDiedByController.GetValueOrDefault(formerController.Id) + 1;
        }
    }

    /// <summary>
    /// Called at the start of each combat phase (CR 506.1), before any attacker
    /// is declared, to reset the per-combat attacker tally
    /// (<see cref="AttackersDeclaredThisCombat"/>). Driven by
    /// <see cref="TurnDriver"/> at the beginning-of-combat step so an
    /// extra-combat turn (Aggravated Assault etc.) counts each combat's
    /// attackers independently for current-combat X effects (CR 508.1). The
    /// turn-cumulative <see cref="AttackersDeclaredThisTurn"/> is left untouched.
    /// </summary>
    public void BeginCombat()
    {
        AttackersDeclaredThisCombat = 0;
    }

    /// <summary>
    /// Called when attackers are declared (CR 508.1). Adds the number of
    /// declared attacking creatures to BOTH the turn-cumulative tally
    /// (<see cref="AttackersDeclaredThisTurn"/>) and the current-combat tally
    /// (<see cref="AttackersDeclaredThisCombat"/>, reset at each combat begin via
    /// <see cref="BeginCombat"/>). Dynamic-X "number of attacking creatures"
    /// effects (Raffine, Scheming Seer) read the per-combat value so extra-combat
    /// turns do not over-count. Negative / zero counts are ignored.
    /// </summary>
    public void RecordAttackersDeclared(int count)
    {
        if (count > 0)
        {
            AttackersDeclaredThisTurn += count;
            AttackersDeclaredThisCombat += count;
        }
    }

    /// <summary>
    /// Called when any permanent leaves the battlefield (to any zone).
    /// Increments both the global counter and the per-controller bucket.
    /// </summary>
    public void RecordPermanentLeftBattlefield(Player? formerController)
    {
        PermanentsLeftBattlefieldThisTurn++;
        if (formerController != null)
        {
            _permanentsLeftByController[formerController.Id] =
                _permanentsLeftByController.GetValueOrDefault(formerController.Id) + 1;
        }
    }

    /// <summary>
    /// Called when a permanent card moves from the battlefield to a
    /// graveyard. Records the card reference in the per-controller
    /// "permanents moved to graveyard from battlefield this turn" set
    /// (CR 121 — read by Faith's Reward at resolution). The recorded
    /// controller is the card's former controller (the player whose
    /// battlefield it left); their graveyard is where the card now sits
    /// (CR 404.1 — graveyard ownership follows the owner, but Faith's
    /// Reward's printed wording is "permanent cards in your graveyard
    /// that were put there from the battlefield this turn", and a card
    /// only ends up in the controller's graveyard when the controller
    /// is also the owner — opponent-controlled cards return to their
    /// owners' graveyards on death). v1 keys on the former controller
    /// for the common single-deck case; cross-control transfers (e.g.
    /// stolen creatures dying) end up in the OWNER's graveyard but the
    /// owner is who casts Faith's Reward to retrieve them.
    /// </summary>
    public void RecordPermanentMovedToGraveyard(Player? formerController, ICard card)
    {
        if (formerController == null || card == null) return;
        // Use OWNER (not former controller) so a stolen creature that
        // dies back into its owner's graveyard is retrieved by the owner
        // (CR 404.1 — graveyards are owner-scoped). Falls back to the
        // former controller when Owner is null (shape tests).
        var ownerId = card.Owner?.Id ?? formerController.Id;
        if (!_permanentsToGraveyardByController.TryGetValue(ownerId, out var set))
        {
            set = new HashSet<ICard>();
            _permanentsToGraveyardByController[ownerId] = set;
        }
        set.Add(card);
    }

    /// <summary>
    /// Snapshot of permanent cards that moved from the battlefield to
    /// <paramref name="player"/>'s graveyard this turn. Read by Faith's
    /// Reward (CR 121.1) at resolution to identify return candidates.
    /// Callers must re-check current zone (CR 608.2b — illegal targets
    /// / state-changed objects) before moving.
    /// </summary>
    public IReadOnlyCollection<ICard> PermanentsMovedToGraveyardThisTurn(Player player) =>
        player != null && _permanentsToGraveyardByController.TryGetValue(player.Id, out var set)
            ? set
            : Array.Empty<ICard>();

    /// <summary>
    /// Called when a player draws a card.
    /// </summary>
    public void RecordCardDrawn(Player player)
    {
        player.RecordCardDrawn();
        _cardsDrawnByPlayer[player.Id] =
            _cardsDrawnByPlayer.GetValueOrDefault(player.Id) + 1;
    }

    /// <summary>
    /// Called when <paramref name="caster"/> casts a spell with the given
    /// <paramref name="colors"/> (CR 105). Read by "opponent cast a [colour]
    /// spell this turn" riders such as Veil of Summer.
    ///
    /// <para><paramref name="isNoncreatureSpell"/> additionally feeds the
    /// per-player noncreature tally (CR 205.3 / 302.1) read by Magebane Lizard.
    /// Defaults to <c>false</c> so existing colour-only call sites (and tests
    /// that don't care about the noncreature count) are source-compatible.</para>
    /// </summary>
    public void RecordSpellCast(
        Player caster,
        IReadOnlySet<ManaColor> colors,
        bool isNoncreatureSpell = false,
        bool isInstantOrSorcery = false)
    {
        if (caster == null) return;
        caster.RecordSpellCast();
        if (isInstantOrSorcery) caster.RecordInstantOrSorceryCast();
        // "As long as you haven't cast a spell this turn" is a continuous effect's condition.
        caster.Game?.Services.Effects.BumpGeneration();
        _spellsCastByPlayer[caster.Id] =
            _spellsCastByPlayer.GetValueOrDefault(caster.Id) + 1;
        if (isNoncreatureSpell)
        {
            _noncreatureSpellsCastByPlayer[caster.Id] =
                _noncreatureSpellsCastByPlayer.GetValueOrDefault(caster.Id) + 1;
        }
        if (colors == null || colors.Count == 0) return;
        if (!_spellColorsCastByPlayer.TryGetValue(caster.Id, out var set))
        {
            set = new HashSet<ManaColor>();
            _spellColorsCastByPlayer[caster.Id] = set;
        }
        foreach (var c in colors) set.Add(c);
    }

    /// <summary>
    /// Called when a land enters the battlefield under
    /// <paramref name="controller"/>'s control. Increments the per-controller
    /// landfall tally. Read by Searing Blaze and other "if you had a land
    /// enter the battlefield under your control this turn" gates.
    /// </summary>
    public void RecordLandEnteredBattlefield(Player? controller)
    {
        if (controller == null) return;
        _landsEnteredByController[controller.Id] =
            _landsEnteredByController.GetValueOrDefault(controller.Id) + 1;
    }

    /// <summary>
    /// How many lands have entered under <paramref name="player"/>'s control
    /// this turn. Returns 0 if <paramref name="player"/> is null or has not
    /// had any lands enter this turn.
    /// </summary>
    public int LandsEnteredByController(Player player) =>
        player == null
            ? 0
            : _landsEnteredByController.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// Convenience predicate: "did <paramref name="player"/> have a land
    /// enter the battlefield under their control this turn?" Read by
    /// Searing Blaze's landfall gate at resolution.
    /// </summary>
    public bool LandEnteredThisTurn(Player player) =>
        LandsEnteredByController(player) > 0;

    /// <summary>
    /// Called when a permanent enters the battlefield. Records the specific
    /// <see cref="Permanent"/> reference in the per-turn ETB set so
    /// resolution-time scans ("creatures that entered the battlefield this
    /// turn" — Force of Despair) can filter precisely. Idempotent: adding
    /// the same reference twice is a no-op (HashSet semantics).
    /// </summary>
    public void RecordPermanentEnteredBattlefield(Permanent permanent)
    {
        if (permanent == null) return;
        _permanentsEnteredThisTurn.Add(permanent);
    }

    /// <summary>
    /// Snapshot of all permanents that entered the battlefield this turn,
    /// regardless of controller / current zone. Callers filter further
    /// (e.g. Force of Despair — still on battlefield + Creature card type).
    /// Returned as a read-only view; mutating the underlying set requires
    /// going through <see cref="RecordPermanentEnteredBattlefield"/> /
    /// <see cref="Reset"/>.
    /// </summary>
    public IReadOnlyCollection<Permanent> PermanentsEnteredThisTurn =>
        _permanentsEnteredThisTurn;

    /// <summary>
    /// Convenience predicate: did <paramref name="permanent"/> enter the
    /// battlefield this turn? Reference-equality check against the per-turn
    /// ETB set.
    /// </summary>
    public bool DidEnterThisTurn(Permanent permanent) =>
        permanent != null && _permanentsEnteredThisTurn.Contains(permanent);

    /// <summary>
    /// Called when <paramref name="player"/> cycles a card (CR 702.32).
    /// Fed by <see cref="Majik.Core.Events.CardCycledEvent"/> subscribers
    /// in <see cref="TurnDriver"/>. Read by Hollow One's self-cost-
    /// reduction reducer ("for each card you've cycled or discarded this
    /// turn").
    /// </summary>
    public void RecordCardCycled(Player? player)
    {
        if (player == null) return;
        _cyclesByPlayer[player.Id] =
            _cyclesByPlayer.GetValueOrDefault(player.Id) + 1;
    }

    /// <summary>
    /// How many cards <paramref name="player"/> has cycled this turn.
    /// </summary>
    public int CyclesByPlayer(Player player) =>
        player == null
            ? 0
            : _cyclesByPlayer.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// Called when <paramref name="player"/> discards a card (CR 701.16).
    /// Fed by <see cref="Majik.Core.Events.CardMovedEvent"/> Hand →
    /// Graveyard subscribers in <see cref="TurnDriver"/> — discarder is
    /// the moved card's owner. Read by Hollow One's self-cost-reduction
    /// reducer alongside <see cref="RecordCardCycled"/>.
    /// </summary>
    public void RecordCardDiscarded(Player? player)
    {
        if (player == null) return;
        _discardsByPlayer[player.Id] =
            _discardsByPlayer.GetValueOrDefault(player.Id) + 1;
    }

    /// <summary>
    /// How many cards <paramref name="player"/> has discarded this turn.
    /// </summary>
    public int DiscardsByPlayer(Player player) =>
        player == null
            ? 0
            : _discardsByPlayer.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// Number of spells <paramref name="player"/> has cast this turn (CR 700.6
    /// per-turn tally). Read by Damping Sphere's "+{1} per other spell cast
    /// this turn" rider — cost calculation runs before the rider increments
    /// the count for the announcing spell, so the value naturally reports
    /// the count of OTHER spells already cast earlier this turn.
    /// </summary>
    public int SpellsCastByPlayer(Player player) =>
        player == null
            ? 0
            : _spellsCastByPlayer.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// Number of NONCREATURE spells <paramref name="player"/> has cast this
    /// turn (CR 205.3 / 302.1). Read by Magebane Lizard's trigger — "deals
    /// damage to that player equal to the number of noncreature spells they've
    /// cast this turn". Because the per-turn tally is incremented at cast time
    /// (TurnDriver's SpellCastEvent subscriber) and the trigger resolves later
    /// off the stack, the just-cast spell is already counted, so the value is
    /// >= 1 at the trigger's resolution.
    /// </summary>
    public int NoncreatureSpellsCastByPlayer(Player player) =>
        player == null
            ? 0
            : _noncreatureSpellsCastByPlayer.TryGetValue(player.Id, out var v) ? v : 0;

    /// <summary>
    /// True if any player other than <paramref name="viewer"/> has cast a
    /// spell of at least one of the given <paramref name="colors"/> this
    /// turn. Used by Veil of Summer's conditional draw clause.
    /// </summary>
    public bool OpponentCastSpellOfColor(Player viewer, params ManaColor[] colors)
    {
        if (viewer == null || colors == null || colors.Length == 0) return false;
        foreach (var kvp in _spellColorsCastByPlayer)
        {
            if (kvp.Key == viewer.Id) continue;
            foreach (var c in colors)
            {
                if (kvp.Value.Contains(c)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Simulation-only: copy all per-turn tallies from <paramref name="src"/>
    /// into this (empty) TurnState, remapping player Guid keys and card/permanent
    /// references via the provided maps.
    ///
    /// <para>Player.Id is NOT preserved across <see cref="Majik.Core.Players.Player.CloneEmpty"/>;
    /// the clone gets a fresh Guid. Therefore every dictionary key that was an
    /// original player's Id must be translated to the clone's Id, using
    /// <paramref name="playerMap"/> (original Player → clone Player).</para>
    ///
    /// <para>Reference sets that hold <see cref="Permanent"/> / <see cref="ICard"/>
    /// are remapped through <paramref name="cardMap"/> (InstanceId → cloned ICard).</para>
    /// </summary>
    internal void CopyFrom(
        TurnState src,
        IReadOnlyDictionary<Guid, ICard> cardMap,
        IReadOnlyDictionary<Player, Player> playerMap)
    {
        // Build a fast original-Id → clone-Id lookup.
        var idRemap = new Dictionary<Guid, Guid>(playerMap.Count);
        foreach (var (orig, clone) in playerMap)
            idRemap[orig.Id] = clone.Id;

        // ── Scalar globals ───────────────────────────────────────────────────
        CreaturesDiedThisTurn = src.CreaturesDiedThisTurn;
        AttackersDeclaredThisTurn = src.AttackersDeclaredThisTurn;
        AttackersDeclaredThisCombat = src.AttackersDeclaredThisCombat;
        PermanentsLeftBattlefieldThisTurn = src.PermanentsLeftBattlefieldThisTurn;

        // ── Guid-keyed integer dictionaries — remap keys ─────────────────────
        CopyRemapIntDict(src._creaturesDiedByController,  _creaturesDiedByController,  idRemap);
        CopyRemapIntDict(src._permanentsLeftByController, _permanentsLeftByController, idRemap);
        CopyRemapIntDict(src._cardsDrawnByPlayer,         _cardsDrawnByPlayer,         idRemap);
        CopyRemapIntDict(src._spellsCastByPlayer,         _spellsCastByPlayer,         idRemap);
        CopyRemapIntDict(src._noncreatureSpellsCastByPlayer, _noncreatureSpellsCastByPlayer, idRemap);
        CopyRemapIntDict(src._landsEnteredByController,   _landsEnteredByController,   idRemap);
        CopyRemapIntDict(src._cyclesByPlayer,             _cyclesByPlayer,             idRemap);
        CopyRemapIntDict(src._discardsByPlayer,           _discardsByPlayer,           idRemap);

        // ── Spell colours (Guid → HashSet<ManaColor>) ────────────────────────
        foreach (var (origId, colors) in src._spellColorsCastByPlayer)
        {
            var mappedId = idRemap.TryGetValue(origId, out var cId) ? cId : origId;
            _spellColorsCastByPlayer[mappedId] = new HashSet<ManaColor>(colors);
        }

        // ── Permanents entered this turn — remap by InstanceId ───────────────
        foreach (var perm in src._permanentsEnteredThisTurn)
        {
            if (cardMap.TryGetValue(perm.InstanceId, out var clonedCard)
                && clonedCard is Permanent clonedPerm)
            {
                _permanentsEnteredThisTurn.Add(clonedPerm);
            }
            // If the permanent isn't in cardMap (e.g. token gone), skip.
        }

        // ── Permanents moved to graveyard (Guid → HashSet<ICard>) ────────────
        foreach (var (origOwnerId, cards) in src._permanentsToGraveyardByController)
        {
            var mappedOwnerId = idRemap.TryGetValue(origOwnerId, out var cId) ? cId : origOwnerId;
            var clonedSet = new HashSet<ICard>();
            foreach (var card in cards)
            {
                if (card is Card c && cardMap.TryGetValue(c.InstanceId, out var clonedCard2))
                    clonedSet.Add(clonedCard2);
                // else skip (card not tracked in cardMap)
            }
            if (clonedSet.Count > 0)
                _permanentsToGraveyardByController[mappedOwnerId] = clonedSet;
        }
    }

    private static void CopyRemapIntDict(
        Dictionary<Guid, int> src,
        Dictionary<Guid, int> dst,
        Dictionary<Guid, Guid> idRemap)
    {
        foreach (var (origId, count) in src)
        {
            var mappedId = idRemap.TryGetValue(origId, out var cId) ? cId : origId;
            dst[mappedId] = count;
        }
    }

    /// <summary>CR 732.1 — the action returned makes this turn's counts what they are now.</summary>
    internal Action RememberForReversal()
    {
        var (died, left) = (CreaturesDiedThisTurn, PermanentsLeftBattlefieldThisTurn);
        var restore = new List<Action>();
        Keep(_creaturesDiedByController);
        Keep(_permanentsLeftByController);
        Keep(_cardsDrawnByPlayer);
        Keep(_landsEnteredByController);
        Keep(_cyclesByPlayer);
        Keep(_discardsByPlayer);
        var entered = _permanentsEnteredThisTurn.ToArray();
        var buried = _permanentsToGraveyardByController.ToDictionary(seat => seat.Key, seat => new HashSet<ICard>(seat.Value));
        return () =>
        {
            (CreaturesDiedThisTurn, PermanentsLeftBattlefieldThisTurn) = (died, left);
            foreach (var each in restore) each();
            _permanentsEnteredThisTurn.Clear();
            _permanentsEnteredThisTurn.UnionWith(entered);
            _permanentsToGraveyardByController.Clear();
            foreach (var (seat, cards) in buried) _permanentsToGraveyardByController[seat] = cards;
        };

        void Keep(Dictionary<Guid, int> counts)
        {
            if (counts.Count == 0) { restore.Add(counts.Clear); return; }
            var was = counts.ToArray();
            restore.Add(() =>
            {
                counts.Clear();
                foreach (var (seat, count) in was) counts[seat] = count;
            });
        }
    }

    /// <summary>
    /// Reset all counters at the start of each turn (called by
    /// <see cref="TurnDriver"/> before the untap step).
    /// </summary>
    public void Reset()
    {
        CreaturesDiedThisTurn = 0;
        AttackersDeclaredThisTurn = 0;
        AttackersDeclaredThisCombat = 0;
        PermanentsLeftBattlefieldThisTurn = 0;
        _creaturesDiedByController.Clear();
        _permanentsLeftByController.Clear();
        _cardsDrawnByPlayer.Clear();
        _spellColorsCastByPlayer.Clear();
        _spellsCastByPlayer.Clear();
        _noncreatureSpellsCastByPlayer.Clear();
        _landsEnteredByController.Clear();
        _permanentsEnteredThisTurn.Clear();
        _cyclesByPlayer.Clear();
        _discardsByPlayer.Clear();
        _permanentsToGraveyardByController.Clear();
    }
}
