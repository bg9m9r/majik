using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Rules;

/// <summary>
/// CR 601.3 — process-level registry for casting restrictions imposed by
/// other game objects (e.g. Teferi, Time Raveler's "Each opponent can cast
/// spells only any time they could cast a sorcery").
///
/// Restrictions are tracked per (player, source-token) so multiple sources
/// can stack without trampling each other; a player is restricted iff at
/// least one entry targeting them is currently registered.
///
/// The registry is a singleton-style static service keyed by reference
/// equality on the source token. <see cref="SorcerySpeedRestrictionEffect"/>
/// is the canonical caller — it registers/unregisters as its source
/// permanent enters/leaves the battlefield via
/// <see cref="Majik.Core.Events.CardMovedEvent"/>.
///
/// <see cref="ActionValidator"/> consults
/// <see cref="MustCastAtSorcerySpeed(Player)"/> during cast validation:
/// when the casting player is restricted and the action's
/// <c>SorcerySpeedAvailable</c> flag is false and the card cannot otherwise
/// be cast at instant speed (e.g. via Flash), the cast is rejected.
///
/// <para>
/// The backing state is <b>not</b> a single process-global static. It lives
/// in an <see cref="AmbientRegistryStore{TStore}"/> scoped per-game via
/// <see cref="Majik.Core.Game.Game.EnterScope"/> (installed at game start in
/// <c>GameDriver.RunGameAsync</c> / <c>GameFacade</c>, mirroring the four
/// player-keyed registries and the logical clock). Concurrent matches in one
/// process see independent restriction state — token-/turn-scoped rails no
/// longer leak across games — and a finished match's entries are reclaimed
/// with its game. Outside any game scope (direct-construction unit
/// tests) the static API resolves a process-wide fallback store, so the
/// existing call sites keep working unchanged.
/// </para>
///
/// Tests that mutate the registry should call <see cref="Clear"/> in a
/// fixture/dispose path to avoid leakage across cases.
/// </summary>
public static class CastingRestrictions
{
    /// <summary>
    /// Per-game store: every restriction rail plus the lock that guards
    /// them. Replaces the former bag of process-global statics; one instance
    /// is minted per game scope (and one process-wide fallback backs
    /// direct-construction call sites).
    /// </summary>
    public sealed class Store
    {
        // Each entry: (token, player). A player is restricted while at least
        // one entry targeting them exists.
        internal readonly List<(object Token, Player Player)> SorcerySpeed = new();
        // "Spells <player> controls can't be countered" turn-scoped rider
        // (Veil of Summer). Stored as a flat set of player IDs; cleared at
        // end of turn by the caller (or via Clear in tests).
        internal readonly HashSet<Guid> UncounterableControllers = new();
        // CR 113.6 — "<player> can't cast spells from anywhere other than
        // their hand" (Drannith Magistrate, Aven Mindcensor, Ethersworn
        // Canonist's cousin). Same (token, player) shape as the sorcery-
        // speed list so multiple sources can stack without trampling.
        internal readonly List<(object Token, Player Player)> CastFromHandOnly = new();
        // CR 601.3 — "<named card> can't be cast" (Meddling Mage). Stored as
        // (token, cardName) entries; a name is blocked while at least one entry
        // targeting it exists.
        internal readonly List<(object Token, string Name)> NamedCardBlocks = new();
        // CR 601.3 — per-player named-card block (Reflector Mage: "That player
        // can't cast spells with the same name as that creature until your
        // next turn"). Stored as (token, playerId, cardName); a name is
        // blocked for a player while at least one entry matching their id +
        // that name exists. Distinct from the global NamedCardBlocks rail
        // above (which gates the name for every player — Meddling Mage's
        // shape) so the two surfaces compose without trampling each other.
        internal readonly List<(object Token, Guid PlayerId, string Name)> NamedCardBlocksByPlayer = new();
        // CR 601.3 — turn-scoped "<player> can't cast noncreature spells this
        // turn" rider (Ranger-Captain of Eos's sacrifice ability). Stored as a
        // flat set of player IDs; cleared by the caller (or via Clear in
        // tests). Same lifecycle posture as the turn-scoped uncounterable
        // rider.
        // One entry per restriction, not per player: two sources with different
        // durations (Ranger-Captain's "this turn", Hope of Ghirapur's "until
        // your next turn", CR 611.2b) each lift only their own entry.
        internal readonly List<Guid> NoncreatureRestrictedPlayers = new();
        internal readonly List<Guid> NoncreatureRestrictedThisTurn = new();
        // CR 601.3 — "noncreature spells with mana value N can't be cast" rail
        // (Sanctum Prelate: "Noncreature spells with mana value equal to the
        // chosen number can't be cast."). Stored as (token, manaValue) entries;
        // a mana value is blocked for noncreature spells while at least one entry
        // targeting it exists. Symmetric — applies to every player's noncreature
        // spells (same global posture as NamedCardBlocks, but keyed on mana
        // value and gated to noncreature spells by ActionValidator). Distinct
        // from the per-player turn-scoped NoncreatureRestrictedPlayers rail
        // above (Ranger-Captain), which blocks ALL noncreature spells for a
        // specific player; this rail blocks a SINGLE mana value for everyone.
        internal readonly List<(object Token, int ManaValue)> NoncreatureManaValueBlocks = new();
        // CR 601.3 — global "no player may cast spells from this zone" rail
        // (Grafdigger's Cage: "Players can't cast spells from graveyards or
        // libraries."). Stored as (token, zone); a zone is blocked for every
        // player while at least one entry targeting it exists. Distinct from
        // CastFromHandOnly, which is per-player and inverts the gate (allow
        // Hand only); this rail blocklists specific zones for everyone.
        internal readonly List<(object Token, ZoneType Zone)> GlobalCastZoneBlocks = new();
        // CR 601.3 — "<player> can't cast spells" total cast block, keyed by
        // source token. DuringTurnOf limits it to that player's turns (Voice
        // of Victory: "Your opponents can't cast spells during your turn."),
        // read against ActivePlayerId when asked.
        internal readonly List<(object Token, Player Player, Player? DuringTurnOf)> CannotCastAnySpellEntries = new();
        // CR 514.2 — "<player> can't cast spells this turn" (Orim's Chant,
        // Render Silent). Ends with the turn (EndTurn).
        internal readonly List<Guid> CannotCastThisTurn = new();
        // Whose turn it is, set by the turn driver (BeginTurn).
        internal Guid? ActivePlayerId;
        // CR 601.3 — "<player> can't cast spells with even mana values"
        // (Void Winnower: "Your opponents can't cast spells with even mana
        // values. (Zero is even.)"). Same (token, player) shape as the
        // sorcery-speed list so multiple sources stack without trampling. The
        // even-parity check on the spell's mana value (CR 202.3 — zero is even)
        // is ActionValidator's responsibility; a registered entry means the
        // player is barred from casting ANY spell (creature or noncreature
        // alike) whose mana value is even. Distinct from the noncreature-only,
        // single-fixed-value NoncreatureManaValueBlocks rail (Sanctum Prelate)
        // and from the total CannotCastAnySpellEntries rail (Grand Abolisher):
        // this rail gates on even parity across every spell type.
        internal readonly List<(object Token, Player Player)> EvenManaValueCastBlocks = new();
        // CR 601.3 — "noncreature spells with mana value N or greater can't be
        // cast" rail (Gaddock Teeg: "Noncreature spells with mana value 4 or
        // greater can't be cast."). Stored as (token, threshold) entries; a
        // noncreature spell is blocked while its mana value is >= at least one
        // registered threshold. Global / symmetric — applies to every player's
        // noncreature spells (gating to noncreature is ActionValidator's
        // responsibility). Distinct from the exact-single-value
        // NoncreatureManaValueBlocks rail (Sanctum Prelate): this rail blocks an
        // open-ended "N or greater" band rather than one fixed value.
        internal readonly List<(object Token, int Threshold)> NoncreatureManaValueAtLeastBlocks = new();
        // CR 601.3 — "noncreature spells with {X} in their mana costs can't be
        // cast" rail (Gaddock Teeg: "Noncreature spells with {X} in their mana
        // costs can't be cast."). Stored as a flat list of source tokens; a
        // noncreature spell whose printed mana cost contains the {X} symbol
        // (CR 107.3) is blocked while at least one entry is registered. Global /
        // symmetric; gating to noncreature spells and the {X}-in-cost test are
        // ActionValidator's responsibility.
        internal readonly List<object> NoncreatureXCostBlocks = new();
        // CR 701.5b — "The next spell you cast this turn can't be countered."
        // One-shot per-player flag: consumed (cleared) on the first spell the
        // registered player casts. Distinct from the all-turn uncounterable rail
        // (UncounterableControllers) used by Veil of Summer — Mistrise Village's
        // oracle is explicitly "the next spell", not "spells you control this
        // turn". SpellCastFlow consumes this flag at cast-time via
        // ConsumeNextSpellUncounterableForTurn and stamps
        // Spell.CannotBeCountered when it fires.
        internal readonly HashSet<Guid> NextSpellUncounterable = new();
        // CR 601.3 — "You can cast only N more spell(s) this turn" cap (Irencrag
        // Feat: "You can cast only one more spell this turn."). Stored as a per-
        // player remaining-spells counter; a player with a registered entry of 0
        // is blocked from casting further spells this turn. SpellCastFlow
        // decrements the counter after each successful cast via
        // ConsumeAdditionalSpellAllowance. Cleared by the caller at end of turn
        // or via Clear in tests.
        internal readonly Dictionary<Guid, int> MaxAdditionalSpells = new();
        // CR 605/616 — per-player count of NONARTIFACT spells each player has
        // cast this turn. Always tracked (independent of any source being on
        // the battlefield) so a source that enters mid-turn can still look back
        // at "who has cast a nonartifact spell this turn" (CR 608.2 — a static
        // gate reads the current game state, which includes earlier casts).
        // SpellCastFlow increments the caster's bucket on every nonartifact
        // cast via RecordNonartifactSpellCast; cleared at turn start by the
        // caller (or via Clear in tests).
        internal readonly Dictionary<Guid, int> NonartifactSpellsCastThisTurn = new();
        // CR 601.3 — "Each player who has cast a nonartifact spell this turn
        // can't cast additional nonartifact spells" (Ethersworn Canonist).
        // Battlefield-gated SYMMETRIC active flag, keyed per (token, player) so
        // multiple Canonists stack without trampling. A player is gated by this
        // rail iff at least one entry targeting them exists AND they have
        // already cast a nonartifact spell this turn (see
        // IsRestrictedByCanonistNonartifact). The lifecycle binder registers an
        // entry for every player while the source is on the battlefield and
        // tears them down when it leaves; the per-turn nonartifact-cast counter
        // above is the looked-back state that flips the gate on.
        internal readonly List<(object Token, Player Player)> CanonistNonartifactEntries = new();
        // CR 601.3 / 611 — "Each player can't cast more than N spells each turn"
        // TRUE STATIC cap (Eidolon of Rhetoric / Archon of Emeria). Two pieces,
        // mirroring the Canonist nonartifact rail above:
        //   (1) SpellsCastThisTurn — an always-on per-player counter of how many
        //       spells each player has cast this turn (the looked-back state, CR
        //       608.2). Reseeded at the CR 514/500 turn boundary by the caller.
        //   (2) SpellsPerTurnCapEntries — battlefield-gated token-keyed per-player
        //       cap entries; a player is gated iff their SpellsCastThisTurn count
        //       has reached the TIGHTEST (minimum) registered cap targeting them.
        //
        // This is deliberately a SEPARATE ledger from MaxAdditionalSpells above
        // (the consumable one-shot Irencrag Feat allowance): the static cap reads
        // the explicit per-turn counter and is never consumed (CR 611 — a static
        // recomputes from game state), whereas Irencrag Feat's allowance is a
        // mutable counter decremented per cast. Keeping them apart removes the
        // shared-field race where the static-cap turn-start reseed could clobber
        // (or be clobbered by) the Feat's same-turn allowance.
        internal readonly Dictionary<Guid, int> SpellsCastThisTurn = new();
        internal readonly List<(object Token, Player Player, int Cap)> SpellsPerTurnCapEntries = new();
        internal readonly object Gate = new();

        /// <summary>Restrictions a source or an effect put here (the per-turn
        /// spell counts are not included). Hold <see cref="Gate"/>.</summary>
        internal int Registrations =>
            SorcerySpeed.Count + CastFromHandOnly.Count
            + NamedCardBlocks.Count + NamedCardBlocksByPlayer.Count
            + NoncreatureRestrictedPlayers.Count + NoncreatureRestrictedThisTurn.Count
            + NoncreatureManaValueBlocks.Count + GlobalCastZoneBlocks.Count
            + CannotCastAnySpellEntries.Count + CannotCastThisTurn.Count
            + EvenManaValueCastBlocks.Count + NoncreatureManaValueAtLeastBlocks.Count
            + NoncreatureXCostBlocks.Count + CanonistNonartifactEntries.Count
            + SpellsPerTurnCapEntries.Count + UncounterableControllers.Count
            + NextSpellUncounterable.Count + MaxAdditionalSpells.Count;
    }

    private static readonly AmbientRegistryStore<Store> _ambient = new();

    private static Store Current => _ambient.Current;

    /// <summary>The store of the game running on the current async flow: what
    /// a copy of that game made here starts from (<see cref="CopyForSimulation"/>).</summary>
    internal static Store Running => _ambient.Current;

    /// <summary>
    /// #4415 — a turn begins: the per-turn spell counts start again (CR 500.1),
    /// whether or not anything that reads them is on the battlefield, and
    /// "during your turn" restrictions read <paramref name="activePlayer"/>.
    /// Called by the turn driver.
    /// </summary>
    public static void BeginTurn(Player activePlayer)
    {
        SetActivePlayer(activePlayer);
        ClearSpellsCastThisTurn();
        ClearNonartifactSpellsCastThisTurn();
    }

    /// <summary>Whose turn it is, as the turn driver last said; null before
    /// the first turn.</summary>
    internal static Guid? ActivePlayerId
    {
        get
        {
            var store = Current;
            lock (store.Gate) return store.ActivePlayerId;
        }
    }

    /// <summary>Whose turn it is, without resetting any count (a turn resumed
    /// part-way).</summary>
    public static void SetActivePlayer(Player activePlayer)
    {
        ArgumentNullException.ThrowIfNull(activePlayer);
        var store = Current;
        lock (store.Gate) store.ActivePlayerId = activePlayer.Id;
    }

    /// <summary>
    /// #4415 — CR 514.2: every "this turn" restriction and rider ends. Called
    /// by the turn driver in the cleanup step. Restrictions held by a source
    /// (a permanent on the battlefield, or "until your next turn") stay.
    /// </summary>
    public static void EndTurn()
    {
        var store = Current;
        lock (store.Gate)
        {
            store.CannotCastThisTurn.Clear();
            store.NoncreatureRestrictedThisTurn.Clear();
            store.UncounterableControllers.Clear();
            store.NextSpellUncounterable.Clear();
            store.MaxAdditionalSpells.Clear();
        }
    }

    /// <summary>Restrictions registered in this game that a source or an effect
    /// put there (guard tests; the per-turn spell counts are not included).</summary>
    internal static int RegistrationCount
    {
        get
        {
            var store = Current;
            lock (store.Gate) return store.Registrations;
        }
    }

    /// <summary>
    /// #4437 — the highest mana value any registered restriction names (0 when
    /// none does). Above it a spell's mana value is judged only by its parity
    /// or by a threshold it has already passed, so it bounds the search for a
    /// legal X (CostReduction.LeastAllowedX). Every rail keyed by
    /// a mana value is listed here (guard: CastProposalXGuardTests).
    /// </summary>
    internal static int HighestRestrictedManaValue
    {
        get
        {
            var store = Current;
            lock (store.Gate)
            {
                return store.NoncreatureManaValueBlocks.Select(e => e.ManaValue)
                    .Concat(store.NoncreatureManaValueAtLeastBlocks.Select(e => e.Threshold))
                    .DefaultIfEmpty(0)
                    .Max();
            }
        }
    }

    /// <summary>
    /// Install a fresh per-game store as the ambient store for the current
    /// async flow until the returned scope is disposed. Used at game start so
    /// concurrent matches are isolated. See <see cref="Majik.Core.Game.GameRegistries"/>.
    /// </summary>
    public static IDisposable PushScope() => _ambient.Push(new Store());

    /// <summary>Install a simulated copy's store (<see cref="CopyForSimulation"/>)
    /// for the current async flow.</summary>
    internal static IDisposable PushScope(Store store) => _ambient.Push(store);

    /// <summary>
    /// #4441 — the restrictions a simulated copy of a game starts with: those of
    /// the game being copied (<paramref name="source"/>; null: the running
    /// game's), with its players and source tokens replaced by the copy's as
    /// <paramref name="rebinder"/> replaces them in the copy's cards, so a
    /// source that leaves the battlefield in the copy lifts its own entry there.
    /// Only a game's own store is copied: outside a game scope the process-wide
    /// fallback holds whatever any direct construction left in it.
    /// </summary>
    internal static Store CopyForSimulation(Store? source, Majik.Core.Simulation.SimRebinder rebinder)
    {
        source ??= Current;
        if (ReferenceEquals(source, _ambient.Fallback)) return new Store();
        lock (source.Gate)
        {
            // Most positions hold none: nothing to walk (the search copies the
            // game thousands of times a decision).
            if (source.Registrations == 0 && source.SpellsCastThisTurn.Count == 0
                && source.NonartifactSpellsCastThisTurn.Count == 0)
            {
                return new Store { ActivePlayerId = source.ActivePlayerId };
            }
            return (Store)rebinder.Rebind(source)!;
        }
    }

    /// <summary>
    /// Register a sorcery-speed restriction on <paramref name="player"/>,
    /// keyed by <paramref name="token"/>. Idempotent for the same (token,
    /// player) pair — re-registering does not add a second entry.
    /// </summary>
    public static void AddSorcerySpeedRestriction(object token, Player player)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.SorcerySpeed)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Player, player))
                {
                    return;
                }
            }
            store.SorcerySpeed.Add((token, player));
        }
    }

    /// <summary>
    /// Remove every sorcery-speed restriction registered under
    /// <paramref name="token"/> (across all players). Used when a source
    /// permanent leaves the battlefield.
    /// </summary>
    public static void RemoveSorcerySpeedRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.SorcerySpeed.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered restriction currently requires
    /// <paramref name="player"/> to cast spells only at sorcery speed.
    /// </summary>
    public static bool MustCastAtSorcerySpeed(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.SorcerySpeed)
            {
                if (ReferenceEquals(entry.Player, player)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a turn-scoped "spells <paramref name="player"/> controls
    /// can't be countered" rider (Veil of Summer, Vexing Shusher, etc.).
    /// Structural for v1 — sets a flag that counter-effect resolvers can
    /// consult via <see cref="SpellsCannotBeCountered"/>. Wiring the flag
    /// into every counter primitive is a follow-up. Cleared by
    /// <see cref="ClearUncounterableForTurn"/> at end of turn.
    /// </summary>
    public static void AddUncounterableForTurn(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate) store.UncounterableControllers.Add(player.Id);
    }

    /// <summary>
    /// True if a turn-scoped "spells this player controls can't be
    /// countered" rider is active for <paramref name="player"/>.
    /// </summary>
    public static bool SpellsCannotBeCountered(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate) return store.UncounterableControllers.Contains(player.Id);
    }

    /// <summary>
    /// Clear the turn-scoped uncounterable set. Called at end of turn /
    /// cleanup; tests may also call this directly via <see cref="Clear"/>.
    /// </summary>
    public static void ClearUncounterableForTurn()
    {
        var store = Current;
        lock (store.Gate) store.UncounterableControllers.Clear();
    }

    /// <summary>
    /// Register a one-shot "the next spell <paramref name="player"/> casts
    /// this turn can't be countered" rider (CR 701.5b — Mistrise Village,
    /// Vexing Shusher per-activation shape). Idempotent. Consumed by
    /// <see cref="ConsumeNextSpellUncounterableForTurn"/>: the first call
    /// after this registration returns true and clears the entry; subsequent
    /// casts by the same player are unaffected. Cleared by <see cref="Clear"/>
    /// in tests.
    /// </summary>
    public static void AddNextSpellUncounterableForTurn(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate) store.NextSpellUncounterable.Add(player.Id);
    }

    /// <summary>
    /// Consume the one-shot next-spell-uncounterable rider for
    /// <paramref name="player"/>. Returns true (and clears the entry) if the
    /// rider was registered, false otherwise. Called by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> at cast-time to stamp
    /// <see cref="Majik.Core.Spells.Spell.CannotBeCountered"/> on the newly
    /// created spell — the one-shot is consumed on the first cast so only
    /// that spell benefits. CR 514.2 — "this turn" effects expire at
    /// cleanup; the one-shot is structurally limited to a single spell
    /// anyway so no explicit end-of-turn clear is required beyond the
    /// general <see cref="Clear"/> call in tests.
    /// </summary>
    public static bool ConsumeNextSpellUncounterableForTurn(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            if (!store.NextSpellUncounterable.Contains(player.Id)) return false;
            store.NextSpellUncounterable.Remove(player.Id);
            return true;
        }
    }

    /// <summary>
    /// Register a "<paramref name="player"/> can't cast spells from
    /// anywhere other than their hand" restriction (CR 113.6 — Drannith
    /// Magistrate et al.), keyed by <paramref name="token"/>. Idempotent
    /// for the same (token, player) pair.
    /// </summary>
    public static void AddCastFromHandOnlyRestriction(object token, Player player)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.CastFromHandOnly)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Player, player))
                {
                    return;
                }
            }
            store.CastFromHandOnly.Add((token, player));
        }
    }

    /// <summary>
    /// Remove every cast-from-hand-only restriction registered under
    /// <paramref name="token"/>. Used when a source permanent leaves the
    /// battlefield.
    /// </summary>
    public static void RemoveCastFromHandOnlyRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.CastFromHandOnly.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered restriction currently confines
    /// <paramref name="player"/> to casting spells only from their hand
    /// (CR 113.6).
    /// </summary>
    public static bool MustCastFromHand(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.CastFromHandOnly)
            {
                if (ReferenceEquals(entry.Player, player)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a "spells with the named card's name can't be cast"
    /// restriction (CR 601.3 — Meddling Mage), keyed by
    /// <paramref name="token"/>. Idempotent for the same (token, name)
    /// pair. The name comparison is ordinal-case-insensitive to match
    /// Scryfall oracle naming conventions.
    /// </summary>
    public static void AddNamedCardBlock(object token, string cardName)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (string.IsNullOrEmpty(cardName)) return;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NamedCardBlocks)
            {
                if (ReferenceEquals(entry.Token, token)
                    && string.Equals(entry.Name, cardName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            store.NamedCardBlocks.Add((token, cardName));
        }
    }

    /// <summary>
    /// Remove every named-card block registered under
    /// <paramref name="token"/>. Used when the Meddling Mage (or similar
    /// source) leaves the battlefield. Clears entries on both the global
    /// rail (<see cref="AddNamedCardBlock"/>) and the per-player rail
    /// (<see cref="AddNamedCardBlockForPlayer"/>) keyed by the same token,
    /// so a single source-token cleanup tears down both shapes.
    /// </summary>
    public static void RemoveNamedCardBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.NamedCardBlocks.RemoveAll(e => ReferenceEquals(e.Token, token));
            store.NamedCardBlocksByPlayer.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered block currently prevents casting a
    /// spell named <paramref name="cardName"/> (CR 601.3).
    /// </summary>
    public static bool IsCardNameBlocked(string cardName) => IsCardNameBlocked(new ObjectNames(cardName));

    internal static bool IsCardNameBlocked(ObjectNames names)
    {
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NamedCardBlocks)
            {
                if (names.Has(entry.Name))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Register a per-player "spells with name <paramref name="cardName"/>
    /// can't be cast" restriction (CR 601.3 — Reflector Mage shape),
    /// keyed by <paramref name="token"/>. Idempotent for the same
    /// (token, player, name) triple. Distinct from
    /// <see cref="AddNamedCardBlock"/>, which blocks the name globally
    /// (Meddling Mage's shape) — Reflector Mage's restriction only binds
    /// the bounced creature's owner. The name comparison is
    /// ordinal-case-insensitive.
    /// </summary>
    public static void AddNamedCardBlockForPlayer(object token, Player player, string cardName)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        if (string.IsNullOrEmpty(cardName)) return;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NamedCardBlocksByPlayer)
            {
                if (ReferenceEquals(entry.Token, token)
                    && entry.PlayerId == player.Id
                    && string.Equals(entry.Name, cardName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            store.NamedCardBlocksByPlayer.Add((token, player.Id, cardName));
        }
    }

    /// <summary>
    /// True if at least one registered per-player block currently prevents
    /// <paramref name="player"/> from casting a spell named
    /// <paramref name="cardName"/> (CR 601.3 — Reflector Mage shape).
    /// </summary>
    public static bool IsCardNameBlockedForPlayer(Player player, string cardName) =>
        IsCardNameBlockedForPlayer(player, new ObjectNames(cardName));

    internal static bool IsCardNameBlockedForPlayer(Player player, ObjectNames names)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NamedCardBlocksByPlayer)
            {
                if (entry.PlayerId == player.Id
                    && names.Has(entry.Name))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// <paramref name="player"/> can't cast noncreature spells this turn
    /// (CR 601.3 — Ranger-Captain of Eos). Ends in the cleanup step
    /// (<see cref="EndTurn"/>, CR 514.2).
    /// </summary>
    public static void AddNoncreatureSpellRestrictionForTurn(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate) store.NoncreatureRestrictedThisTurn.Add(player.Id);
    }

    /// <summary>
    /// <paramref name="player"/> can't cast noncreature spells until the caller
    /// lifts it with <see cref="RemoveNoncreatureSpellRestriction"/> (Hope of
    /// Ghirapur: until your next turn, CR 611.2b). Each call adds one.
    /// </summary>
    public static void AddNoncreatureSpellRestriction(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate) store.NoncreatureRestrictedPlayers.Add(player.Id);
    }

    /// <summary>
    /// True if a noncreature-spell restriction is active against
    /// <paramref name="player"/>. Consulted by
    /// <see cref="ActionValidator.ValidateCastSpell"/>.
    /// </summary>
    public static bool CannotCastNoncreatureSpell(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            return store.NoncreatureRestrictedPlayers.Contains(player.Id)
                || store.NoncreatureRestrictedThisTurn.Contains(player.Id);
        }
    }

    /// <summary>Lift one restriction made by <see cref="AddNoncreatureSpellRestriction"/>.
    /// Another source's restriction on the same player stays.</summary>
    public static void RemoveNoncreatureSpellRestriction(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate) store.NoncreatureRestrictedPlayers.Remove(player.Id);
    }

    /// <summary>Clear every noncreature-spell restriction (wiring with no turn
    /// driver and tests).</summary>
    public static void ClearNoncreatureRestrictionForTurn()
    {
        var store = Current;
        lock (store.Gate)
        {
            store.NoncreatureRestrictedPlayers.Clear();
            store.NoncreatureRestrictedThisTurn.Clear();
        }
    }

    /// <summary>
    /// Register a "noncreature spells with mana value
    /// <paramref name="manaValue"/> can't be cast" restriction (CR 601.3 —
    /// Sanctum Prelate: "Noncreature spells with mana value equal to the
    /// chosen number can't be cast."), keyed by <paramref name="token"/>.
    /// Idempotent for the same (token, manaValue) pair. Global / symmetric:
    /// applies to every player's noncreature spells (gating to noncreature
    /// is <see cref="ActionValidator"/>'s responsibility — it only consults
    /// <see cref="IsNoncreatureManaValueBlocked"/> for non-creature cards).
    /// Removed when the source permanent leaves the battlefield via
    /// <see cref="RemoveNoncreatureManaValueBlock"/>.
    /// </summary>
    public static void AddNoncreatureManaValueBlock(object token, int manaValue)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (manaValue < 0) return;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NoncreatureManaValueBlocks)
            {
                if (ReferenceEquals(entry.Token, token) && entry.ManaValue == manaValue)
                {
                    return;
                }
            }
            store.NoncreatureManaValueBlocks.Add((token, manaValue));
        }
    }

    /// <summary>
    /// Remove every noncreature-mana-value block registered under
    /// <paramref name="token"/>. Used when the Sanctum Prelate (or similar
    /// source) leaves the battlefield. Scoped by token, so removing one
    /// source does not tear down blocks contributed by other sources.
    /// </summary>
    public static void RemoveNoncreatureManaValueBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.NoncreatureManaValueBlocks.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered block currently prevents casting a
    /// noncreature spell with mana value <paramref name="manaValue"/>
    /// (CR 601.3 — Sanctum Prelate). The caller (<see cref="ActionValidator"/>)
    /// is responsible for gating this check to noncreature spells.
    /// </summary>
    public static bool IsNoncreatureManaValueBlocked(int manaValue)
    {
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NoncreatureManaValueBlocks)
            {
                if (entry.ManaValue == manaValue) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a global "no player may cast spells from
    /// <paramref name="zone"/>" restriction (CR 601.3 — Grafdigger's Cage:
    /// "Players can't cast spells from graveyards or libraries."), keyed
    /// by <paramref name="token"/>. Idempotent for the same (token, zone)
    /// pair — re-registering does not add a second entry. Multiple zones
    /// per source register as separate entries under the same token.
    /// </summary>
    public static void AddGlobalCastZoneBlock(object token, ZoneType zone)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.GlobalCastZoneBlocks)
            {
                if (ReferenceEquals(entry.Token, token) && entry.Zone == zone)
                {
                    return;
                }
            }
            store.GlobalCastZoneBlocks.Add((token, zone));
        }
    }

    /// <summary>
    /// Remove every global cast-zone block registered under
    /// <paramref name="token"/>. Used when the source permanent leaves the
    /// battlefield. Scoped by token, so removing one source does not tear
    /// down blocks contributed by other sources.
    /// </summary>
    public static void RemoveGlobalCastZoneBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.GlobalCastZoneBlocks.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered global block currently prevents
    /// every player from casting spells from <paramref name="zone"/>
    /// (CR 601.3 — Grafdigger's Cage shape). Consulted by
    /// <see cref="ActionValidator.ValidateCastSpell"/>.
    /// </summary>
    public static bool IsCastFromZoneGloballyBlocked(ZoneType zone)
    {
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.GlobalCastZoneBlocks)
            {
                if (entry.Zone == zone) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a "<paramref name="player"/> can't cast spells" restriction
    /// (CR 601.3), keyed by <paramref name="token"/> and lifted with
    /// <see cref="RemoveCannotCastAnySpell"/>. With
    /// <paramref name="duringTurnOf"/> it applies only during that player's
    /// turns (Voice of Victory). Idempotent for the same (token, player) pair.
    /// </summary>
    public static void AddCannotCastAnySpell(object token, Player player, Player? duringTurnOf = null)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.CannotCastAnySpellEntries)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Player, player))
                {
                    return;
                }
            }
            store.CannotCastAnySpellEntries.Add((token, player, duringTurnOf));
        }
    }

    /// <summary>
    /// <paramref name="player"/> can't cast spells this turn (Orim's Chant,
    /// Render Silent). Ends in the cleanup step (<see cref="EndTurn"/>,
    /// CR 514.2).
    /// </summary>
    public static void AddCannotCastAnySpellThisTurn(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate) store.CannotCastThisTurn.Add(player.Id);
    }

    /// <summary>
    /// Remove every total cast block registered under
    /// <paramref name="token"/> (across all players), as the source leaves the
    /// battlefield.
    /// </summary>
    public static void RemoveCannotCastAnySpell(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.CannotCastAnySpellEntries.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered total cast block currently prevents
    /// <paramref name="player"/> from casting any spell (CR 601.3 — Voice of
    /// Victory / Grand Abolisher shape). Consulted by
    /// <see cref="ActionValidator.ValidateCastSpell"/>.
    /// </summary>
    public static bool CannotCastAnySpell(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            if (store.CannotCastThisTurn.Contains(player.Id)) return true;
            foreach (var entry in store.CannotCastAnySpellEntries)
            {
                if (ReferenceEquals(entry.Player, player)
                    && (entry.DuringTurnOf is null || entry.DuringTurnOf.Id == store.ActivePlayerId))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Register a turn-scoped "you can cast only N more spell(s) this turn"
    /// cap (CR 601.3 — Irencrag Feat: "You can cast only one more spell this
    /// turn."). The <paramref name="remaining"/> value is the number of
    /// ADDITIONAL spells the player may still cast after this registration
    /// (Irencrag Feat passes 1). If an entry for <paramref name="player"/>
    /// already exists, the LOWER of the existing and incoming values is kept
    /// so multiple caps compose correctly (the tighter restriction wins).
    /// <see cref="ConsumeAdditionalSpellAllowance"/> is called by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> after each successful cast
    /// to decrement the counter. <see cref="ActionValidator"/> rejects the
    /// cast when the counter reaches zero.
    /// </summary>
    public static void SetMaxAdditionalSpellsThisTurn(Player player, int remaining)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (remaining < 0) remaining = 0;
        var store = Current;
        lock (store.Gate)
        {
            if (store.MaxAdditionalSpells.TryGetValue(player.Id, out var existing))
            {
                store.MaxAdditionalSpells[player.Id] = Math.Min(existing, remaining);
            }
            else
            {
                store.MaxAdditionalSpells[player.Id] = remaining;
            }
        }
    }

    /// <summary>
    /// True if <paramref name="player"/> is currently barred from casting
    /// another spell because their turn-scoped spell-count cap has been
    /// exhausted (counter == 0). Returns false (no restriction) when no cap
    /// is registered for this player. Consulted by
    /// <see cref="ActionValidator.ValidateCastSpell"/>.
    /// </summary>
    public static bool HasExhaustedAdditionalSpellAllowance(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            return store.MaxAdditionalSpells.TryGetValue(player.Id, out var v) && v <= 0;
        }
    }

    /// <summary>
    /// Decrement the per-player additional-spell counter by one (floor 0).
    /// Called by <see cref="Majik.Core.Game.SpellCastFlow"/> immediately after
    /// a successful cast to track progress toward the cap. No-op when no cap
    /// is registered for <paramref name="player"/>.
    /// </summary>
    public static void ConsumeAdditionalSpellAllowance(Player player)
    {
        if (player == null) return;
        var store = Current;
        lock (store.Gate)
        {
            if (store.MaxAdditionalSpells.TryGetValue(player.Id, out var v))
            {
                store.MaxAdditionalSpells[player.Id] = Math.Max(0, v - 1);
            }
        }
    }

    /// <summary>
    /// Clear the turn-scoped additional-spell cap for all players. Called at
    /// end of turn / cleanup; tests may also call this directly via
    /// <see cref="Clear"/>.
    /// </summary>
    public static void ClearMaxAdditionalSpellsThisTurn()
    {
        var store = Current;
        lock (store.Gate) store.MaxAdditionalSpells.Clear();
    }

    /// <summary>
    /// Register a "<paramref name="player"/> can't cast spells with even mana
    /// values" restriction (CR 601.3 — Void Winnower: "Your opponents can't
    /// cast spells with even mana values. (Zero is even.)"), keyed by
    /// <paramref name="token"/>. Idempotent for the same (token, player) pair.
    /// The even-parity test on the candidate spell's mana value (CR 202.3 —
    /// zero is even) is performed by
    /// <see cref="ActionValidator.ValidateCastSpell"/>; this rail only records
    /// which players are subject to the restriction. The source registers each
    /// opponent while it is on the battlefield and tears the entries down via
    /// <see cref="RemoveEvenManaValueCastBlock"/> when it leaves.
    /// </summary>
    public static void AddEvenManaValueCastBlock(object token, Player player)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.EvenManaValueCastBlocks)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Player, player))
                {
                    return;
                }
            }
            store.EvenManaValueCastBlocks.Add((token, player));
        }
    }

    /// <summary>
    /// Remove every even-mana-value cast block registered under
    /// <paramref name="token"/> (across all players). Used when the source
    /// permanent (Void Winnower) leaves the battlefield. Scoped by token, so
    /// removing one source does not tear down blocks from other sources.
    /// </summary>
    public static void RemoveEvenManaValueCastBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.EvenManaValueCastBlocks.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered restriction currently prevents
    /// <paramref name="player"/> from casting spells with even mana values
    /// (CR 601.3 — Void Winnower). The caller
    /// (<see cref="ActionValidator.ValidateCastSpell"/>) is responsible for
    /// computing the candidate spell's mana value and testing its parity.
    /// </summary>
    public static bool CannotCastEvenManaValueSpell(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.EvenManaValueCastBlocks)
            {
                if (ReferenceEquals(entry.Player, player)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a "noncreature spells with mana value
    /// <paramref name="threshold"/> or greater can't be cast" restriction
    /// (CR 601.3 — Gaddock Teeg: "Noncreature spells with mana value 4 or
    /// greater can't be cast."), keyed by <paramref name="token"/>. Idempotent
    /// for the same (token, threshold) pair. Global / symmetric: applies to
    /// every player's noncreature spells (gating to noncreature is
    /// <see cref="ActionValidator"/>'s responsibility — it only consults
    /// <see cref="IsNoncreatureManaValueAtLeastBlocked"/> for non-creature
    /// cards). Removed when the source permanent leaves the battlefield via
    /// <see cref="RemoveNoncreatureManaValueAtLeastBlock"/>.
    /// </summary>
    public static void AddNoncreatureManaValueAtLeastBlock(object token, int threshold)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (threshold < 0) return;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NoncreatureManaValueAtLeastBlocks)
            {
                if (ReferenceEquals(entry.Token, token) && entry.Threshold == threshold)
                {
                    return;
                }
            }
            store.NoncreatureManaValueAtLeastBlocks.Add((token, threshold));
        }
    }

    /// <summary>
    /// Remove every noncreature-mana-value-at-least block registered under
    /// <paramref name="token"/>. Used when the source permanent (Gaddock Teeg)
    /// leaves the battlefield. Scoped by token, so removing one source does not
    /// tear down blocks contributed by other sources.
    /// </summary>
    public static void RemoveNoncreatureManaValueAtLeastBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.NoncreatureManaValueAtLeastBlocks.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if at least one registered block currently prevents casting a
    /// noncreature spell with mana value <paramref name="manaValue"/> by virtue
    /// of an "N or greater" threshold (CR 601.3 — Gaddock Teeg). The caller
    /// (<see cref="ActionValidator"/>) is responsible for gating this check to
    /// noncreature spells.
    /// </summary>
    public static bool IsNoncreatureManaValueAtLeastBlocked(int manaValue)
    {
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NoncreatureManaValueAtLeastBlocks)
            {
                if (manaValue >= entry.Threshold) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Register a "noncreature spells with {X} in their mana costs can't be
    /// cast" restriction (CR 601.3 — Gaddock Teeg: "Noncreature spells with
    /// {X} in their mana costs can't be cast."), keyed by
    /// <paramref name="token"/>. Idempotent for the same token. Global /
    /// symmetric: applies to every player's noncreature spells (gating to
    /// noncreature spells and the {X}-in-cost test are
    /// <see cref="ActionValidator"/>'s responsibility). Removed when the source
    /// permanent leaves the battlefield via
    /// <see cref="RemoveNoncreatureXCostBlock"/>.
    /// </summary>
    public static void AddNoncreatureXCostBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.NoncreatureXCostBlocks)
            {
                if (ReferenceEquals(entry, token)) return;
            }
            store.NoncreatureXCostBlocks.Add(token);
        }
    }

    /// <summary>
    /// Remove the noncreature-{X}-cost block registered under
    /// <paramref name="token"/>. Used when the source permanent (Gaddock Teeg)
    /// leaves the battlefield. Scoped by token, so removing one source does not
    /// tear down blocks contributed by other sources.
    /// </summary>
    public static void RemoveNoncreatureXCostBlock(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.NoncreatureXCostBlocks.RemoveAll(e => ReferenceEquals(e, token));
        }
    }

    /// <summary>
    /// True if at least one registered block currently prevents casting any
    /// noncreature spell that has {X} in its mana cost (CR 601.3 — Gaddock
    /// Teeg). The caller (<see cref="ActionValidator"/>) is responsible for
    /// gating this check to noncreature spells and for testing whether the
    /// candidate spell's cost contains {X}.
    /// </summary>
    public static bool IsNoncreatureXCostBlocked()
    {
        var store = Current;
        lock (store.Gate) return store.NoncreatureXCostBlocks.Count > 0;
    }

    // ---------------------------------------------------------------------
    // CR 605/616 / 601.3 — Ethersworn Canonist nonartifact-spell-per-turn
    // rail. Two pieces: (1) an always-on per-player counter of nonartifact
    // spells cast this turn (the "has cast a nonartifact spell this turn"
    // looked-back state), and (2) a battlefield-gated symmetric active flag
    // (the Canonist itself). The validator combines them.
    // ---------------------------------------------------------------------

    /// <summary>
    /// Record that <paramref name="player"/> has cast a NONARTIFACT spell this
    /// turn (CR 605/616). Called by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> after each successful
    /// nonartifact cast. Tracked unconditionally (independent of any Canonist
    /// being on the battlefield) so a Canonist entering mid-turn correctly sees
    /// "this player has already cast a nonartifact spell this turn". Cleared at
    /// turn start by the caller (or via <see cref="Clear"/> in tests).
    /// </summary>
    public static void RecordNonartifactSpellCast(Player player)
    {
        if (player == null) return;
        var store = Current;
        lock (store.Gate)
        {
            store.NonartifactSpellsCastThisTurn[player.Id] =
                store.NonartifactSpellsCastThisTurn.GetValueOrDefault(player.Id) + 1;
        }
    }

    /// <summary>
    /// True if <paramref name="player"/> has cast at least one nonartifact
    /// spell this turn (CR 605/616). Read by
    /// <see cref="IsRestrictedByCanonistNonartifact"/>.
    /// </summary>
    public static bool HasCastNonartifactSpellThisTurn(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            return store.NonartifactSpellsCastThisTurn.TryGetValue(player.Id, out var v)
                && v > 0;
        }
    }

    /// <summary>
    /// Clear the per-player nonartifact-spell-cast counter for all players.
    /// Called at turn start (CR 514.2 — the "this turn" tally refreshes); tests
    /// may also call this directly via <see cref="Clear"/>.
    /// </summary>
    public static void ClearNonartifactSpellsCastThisTurn()
    {
        var store = Current;
        lock (store.Gate) store.NonartifactSpellsCastThisTurn.Clear();
    }

    /// <summary>
    /// Register the Ethersworn Canonist nonartifact-restriction for
    /// <paramref name="player"/>, keyed by <paramref name="token"/> (CR 601.3 —
    /// "Each player who has cast a nonartifact spell this turn can't cast
    /// additional nonartifact spells."). Idempotent for the same (token,
    /// player) pair. The restriction is SYMMETRIC — the lifecycle binder
    /// registers an entry for every player while the source is on the
    /// battlefield. A registered entry alone does NOT block a cast; the player
    /// must also have already cast a nonartifact spell this turn
    /// (<see cref="IsRestrictedByCanonistNonartifact"/>). Removed when the
    /// source leaves the battlefield via
    /// <see cref="RemoveCanonistNonartifactRestriction"/>.
    /// </summary>
    public static void AddCanonistNonartifactRestriction(object token, Player player)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.CanonistNonartifactEntries)
            {
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Player, player))
                {
                    return;
                }
            }
            store.CanonistNonartifactEntries.Add((token, player));
        }
    }

    /// <summary>
    /// Remove every Canonist nonartifact-restriction entry registered under
    /// <paramref name="token"/> (across all players). Used when the source
    /// permanent (Ethersworn Canonist) leaves the battlefield. Scoped by token,
    /// so removing one Canonist does not tear down a second Canonist's entries.
    /// </summary>
    public static void RemoveCanonistNonartifactRestriction(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.CanonistNonartifactEntries.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if a Canonist-style nonartifact restriction is currently
    /// registered against <paramref name="player"/> (CR 601.3 — Ethersworn
    /// Canonist). Distinct from <see cref="IsRestrictedByCanonistNonartifact"/>:
    /// this reports only that the source is on the battlefield and targeting
    /// the player; it does NOT consult the per-turn nonartifact-cast counter.
    /// </summary>
    public static bool HasCanonistNonartifactRestriction(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            foreach (var entry in store.CanonistNonartifactEntries)
            {
                if (ReferenceEquals(entry.Player, player)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// True if <paramref name="player"/> is currently barred from casting an
    /// ADDITIONAL nonartifact spell (CR 601.3 — Ethersworn Canonist). The gate
    /// fires iff BOTH (a) a Canonist restriction is registered against the
    /// player (the source is on the battlefield, symmetric) AND (b) the player
    /// has already cast at least one nonartifact spell this turn. The caller
    /// (<see cref="ActionValidator.ValidateCastSpell"/>) is responsible for
    /// gating this check to NONARTIFACT candidate spells — an artifact spell is
    /// never restricted by this rail (CR 605/616).
    /// </summary>
    public static bool IsRestrictedByCanonistNonartifact(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            var hasRestriction = false;
            foreach (var entry in store.CanonistNonartifactEntries)
            {
                if (ReferenceEquals(entry.Player, player)) { hasRestriction = true; break; }
            }
            if (!hasRestriction) return false;
            return store.NonartifactSpellsCastThisTurn.TryGetValue(player.Id, out var v)
                && v > 0;
        }
    }

    // ---------------------------------------------------------------------
    // CR 601.3 / 611 — "Each player can't cast more than N spells each turn"
    // TRUE STATIC cap rail (Eidolon of Rhetoric / Archon of Emeria). Two
    // pieces: (1) an always-on per-player spells-cast-this-turn counter (the
    // looked-back state), and (2) a battlefield-gated token-keyed per-player
    // cap entry. The validator combines them via IsAtSpellsPerTurnCap. This is
    // a SEPARATE ledger from the consumable MaxAdditionalSpells allowance used
    // by Irencrag Feat — see the Store field comments.
    // ---------------------------------------------------------------------

    /// <summary>
    /// Record that <paramref name="player"/> has cast a spell this turn
    /// (CR 608.2 looked-back state for the spells-per-turn cap). Called by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> after every successful cast.
    /// Tracked unconditionally (independent of any cap source being on the
    /// battlefield) so a cap source entering mid-turn correctly sees how many
    /// spells a player has already cast. Reseeded at the turn boundary via
    /// <see cref="ClearSpellsCastThisTurn"/> (CR 514/500).
    /// </summary>
    public static void RecordSpellCast(Player player)
    {
        if (player == null) return;
        var store = Current;
        lock (store.Gate)
        {
            store.SpellsCastThisTurn[player.Id] =
                store.SpellsCastThisTurn.GetValueOrDefault(player.Id) + 1;
        }
    }

    /// <summary>
    /// The number of spells <paramref name="player"/> has cast this turn
    /// (CR 608.2). Read by <see cref="IsAtSpellsPerTurnCap"/>.
    /// </summary>
    public static int SpellsCastThisTurn(Player player)
    {
        if (player == null) return 0;
        var store = Current;
        lock (store.Gate)
        {
            return store.SpellsCastThisTurn.GetValueOrDefault(player.Id);
        }
    }

    /// <summary>
    /// Clear the per-player spells-cast-this-turn counter for all players.
    /// Called at the CR 514/500 turn boundary (the "each turn" tally refreshes);
    /// tests may also call this directly via <see cref="Clear"/>. Because the
    /// cap is a TRUE static (CR 611) that reads this counter, clearing it is the
    /// ONLY turn-boundary action the static cap needs — the cap entries
    /// themselves persist while their source stays on the battlefield.
    /// </summary>
    public static void ClearSpellsCastThisTurn()
    {
        var store = Current;
        lock (store.Gate) store.SpellsCastThisTurn.Clear();
    }

    /// <summary>
    /// Register a "<paramref name="player"/> can't cast more than
    /// <paramref name="cap"/> spell(s) each turn" static cap (CR 601.3 — Eidolon
    /// of Rhetoric / Archon of Emeria), keyed by <paramref name="token"/>.
    /// Idempotent for the same (token, player) pair — re-registering refreshes
    /// the cap value rather than adding a second entry. The cap is SYMMETRIC for
    /// these cards ("Each player"); the lifecycle binder registers an entry for
    /// every player while the source is on the battlefield. A registered entry
    /// alone does NOT block — the player must also have cast at least
    /// <paramref name="cap"/> spells this turn
    /// (<see cref="IsAtSpellsPerTurnCap"/>). Removed when the source leaves the
    /// battlefield via <see cref="RemoveSpellsPerTurnCap"/>.
    /// </summary>
    public static void AddSpellsPerTurnCap(object token, Player player, int cap)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(player);
        if (cap < 0) cap = 0;
        var store = Current;
        lock (store.Gate)
        {
            for (var i = 0; i < store.SpellsPerTurnCapEntries.Count; i++)
            {
                var entry = store.SpellsPerTurnCapEntries[i];
                if (ReferenceEquals(entry.Token, token)
                    && ReferenceEquals(entry.Player, player))
                {
                    store.SpellsPerTurnCapEntries[i] = (token, player, cap);
                    return;
                }
            }
            store.SpellsPerTurnCapEntries.Add((token, player, cap));
        }
    }

    /// <summary>
    /// Remove every spells-per-turn cap entry registered under
    /// <paramref name="token"/> (across all players). Used when the source
    /// permanent leaves the battlefield (CR 611.2g — the static stops applying).
    /// Scoped by token, so removing one source (e.g. one Archon) does not tear
    /// down a second source's (e.g. an Eidolon's) entries.
    /// </summary>
    public static void RemoveSpellsPerTurnCap(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var store = Current;
        lock (store.Gate)
        {
            store.SpellsPerTurnCapEntries.RemoveAll(e => ReferenceEquals(e.Token, token));
        }
    }

    /// <summary>
    /// True if <paramref name="player"/> has reached their tightest registered
    /// spells-per-turn cap (CR 601.3 — Eidolon of Rhetoric / Archon of Emeria).
    /// The gate fires iff at least one cap entry targets the player AND the
    /// player's spells-cast-this-turn count is &gt;= the MINIMUM (tightest) such
    /// cap. Returns false when no cap entry targets the player. Consulted by
    /// <see cref="ActionValidator.ValidateCastSpell"/>. This is a true static
    /// (CR 611): it recomputes from the live counter every call and is never
    /// consumed.
    /// </summary>
    public static bool IsAtSpellsPerTurnCap(Player player)
    {
        if (player == null) return false;
        var store = Current;
        lock (store.Gate)
        {
            var tightest = int.MaxValue;
            foreach (var entry in store.SpellsPerTurnCapEntries)
            {
                if (ReferenceEquals(entry.Player, player) && entry.Cap < tightest)
                {
                    tightest = entry.Cap;
                }
            }
            if (tightest == int.MaxValue) return false; // no cap targets player
            var cast = store.SpellsCastThisTurn.GetValueOrDefault(player.Id);
            return cast >= tightest;
        }
    }

    /// <summary>Reset the active store. Test-only.</summary>
    public static void Clear()
    {
        var store = Current;
        lock (store.Gate)
        {
            store.SorcerySpeed.Clear();
            store.UncounterableControllers.Clear();
            store.CastFromHandOnly.Clear();
            store.NamedCardBlocks.Clear();
            store.NamedCardBlocksByPlayer.Clear();
            store.NoncreatureRestrictedPlayers.Clear();
            store.NoncreatureRestrictedThisTurn.Clear();
            store.CannotCastThisTurn.Clear();
            store.ActivePlayerId = null;
            store.NoncreatureManaValueBlocks.Clear();
            store.GlobalCastZoneBlocks.Clear();
            store.CannotCastAnySpellEntries.Clear();
            store.EvenManaValueCastBlocks.Clear();
            store.NoncreatureManaValueAtLeastBlocks.Clear();
            store.NoncreatureXCostBlocks.Clear();
            store.NextSpellUncounterable.Clear();
            store.MaxAdditionalSpells.Clear();
            store.NonartifactSpellsCastThisTurn.Clear();
            store.CanonistNonartifactEntries.Clear();
            store.SpellsCastThisTurn.Clear();
            store.SpellsPerTurnCapEntries.Clear();
        }
    }
}
