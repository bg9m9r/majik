using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Simulation;

/// <summary>
/// Deep-clones live game runtime state for sandbox simulation. Static card
/// DEFINITION data (oracle text, abilities, base mana cost, types) is shared
/// by reference — only per-game runtime state is copied. Two passes:
///   1. value-clone players + every card they own (no cross-references yet);
///   2. re-link reference fields (controller, attachments, stack targets)
///      through the InstanceId / player remap tables.
/// </summary>
public static class GameStateCloner
{
    /// <summary>All ZoneType values — used to walk every zone on each player.</summary>
    // ZoneType.None is no zone (#3933): a player has no list for it.
    private static readonly ZoneType[] AllZoneTypes = Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None).ToArray();

    /// <summary>
    /// A copy of the players only: <see cref="Clone(IReadOnlyList{Player}, Majik.Core.Stack.Stack?, TurnState?)"/>
    /// with no stack and no turn-state.
    /// </summary>
    public static ClonedGame Clone(IReadOnlyList<Player> players)
        => Clone(players, liveStack: null, liveTurnState: null);

    /// <summary>
    /// Clone players, optionally the live stack, and optionally the live
    /// per-turn tally, into a simulated copy of their game
    /// (<see cref="GameBuilder.BuildCopy"/>): the copied players are seated in
    /// it and their behaviour reaches its services only.
    ///
    /// <para><b>Stack cloning scope:</b> spells keep their targets and announced X
    /// and carry no effects. Inherent rules triggers carry their firing. Card abilities
    /// already on the stack need reconstruction (#5533).</para>
    ///
    /// <para><b>TurnState Guid keys:</b> <see cref="Player.Id"/> is NOT preserved
    /// by <see cref="Player.CloneEmpty"/> (the clone gets a fresh Guid); therefore
    /// all Guid-keyed dictionaries in TurnState are remapped via playerMap so the
    /// cloned TurnState is keyed on the clone players' Ids.</para>
    /// </summary>
    public static ClonedGame Clone(
        IReadOnlyList<Player> players,
        Majik.Core.Stack.Stack? liveStack = null,
        TurnState? liveTurnState = null)
        => GameBuilder.BuildCopy(players, liveStack, liveTurnState).State;

    /// <summary>
    /// The copying itself, for <see cref="GameBuilder.BuildCopy"/>: every
    /// service the copied behaviour reaches becomes the one of
    /// <paramref name="services"/>, the copy's own (#4148).
    /// </summary>
    internal static ClonedGame Clone(
        IReadOnlyList<Player> players,
        Majik.Core.Stack.Stack? liveStack,
        TurnState? liveTurnState,
        SimServices services,
        Majik.Core.Rules.CastingRestrictions.Store? running = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Pre-size the remap tables to the exact card count — this method runs
        // up to 3× per MCTS iteration, and growing the dictionaries from the
        // default capacity re-allocates the entry/bucket arrays ~7 times each
        // (measured ~4% of all per-iteration allocations).
        var totalCards = 0;
        foreach (var p in players)
        {
            foreach (var zoneType in AllZoneTypes)
            {
                totalCards += p.Zones.GetZone(zoneType).Count;
            }
        }

        var playerMap = new Dictionary<Player, Player>(players.Count);
        var cardMap = new Dictionary<Guid, ICard>(totalCards);
        var originalById = new Dictionary<Guid, Card>(totalCards);   // InstanceId → original Card (for Pass 2c)

        // Pass 1: empty player shells (life/name copied; zones empty).
        foreach (var p in players)
        {
            var clone = p.CloneEmpty();
            playerMap[p] = clone;
        }

        // Pass 2a: clone cards into zones, preserving InstanceId and order.
        // Build originalById in parallel so Pass 2c can look up originals cheaply.
        // CardsView (no-copy) instead of GetCards (defensive copy per zone per
        // clone): safe here — nothing mutates the SOURCE zones during the walk
        // (clones are added to the CLONE player's zones).
        foreach (var p in players)
        {
            var clonePlayer = playerMap[p];
            foreach (var zoneType in AllZoneTypes)
            {
                var zoneCards = p.Zones.GetZone(zoneType).CardsView;
                for (var i = 0; i < zoneCards.Count; i++)
                {
                    var src = (Card)zoneCards[i];
                    // A copy's library card that was never needed is bound
                    // before it is copied again, so the new copy is made from
                    // the copy's objects, not the live ones (#4148).
                    src.MaterializeBehaviour();
                    originalById[src.InstanceId] = src;
                    var cc = src.CloneForSim();
                    cardMap[cc.InstanceId] = cc;
                    clonePlayer.Zones.GetZone(zoneType).AddCard(cc);
                    // CR 708.9 / 712.8a — the card a face-down or back-face
                    // object stands for is in no zone list; it is copied too,
                    // so a move in the copy moves the copy's card.
                    if (Services.ZoneService.StandsFor(src) is { } real)
                    {
                        real.MaterializeBehaviour();
                        originalById[real.InstanceId] = real;
                        cardMap[real.InstanceId] = real.CloneForSim();
                    }
                }
            }
        }

        // Pass 2c: re-link reference fields (Owner, Controller, AttachedTo,
        // _attachments) through the remap tables — so every reference on a
        // cloned object points at the CLONE, never the original.
        List<(Card Card, Cards.BattlefieldRegistrations.Entry Entry)>? staticCombatRegistrations = null;
        foreach (var (instanceId, clonedCard) in cardMap)
        {
            var src = originalById[instanceId];
            var card = (Card)clonedCard;
            card.RelinkReferences(src, cardMap, playerMap);
            // #4441 — its casting restrictions, rebound by Pass 2d.
            card.CarryCastingRestrictionsFrom(src);
            var entries = src.BattlefieldRegistrationsMade;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.CarriesStaticCombatRule || entry.FromCopy is not null) continue;
                // The library card's deferred binding owns its inactive registrations.
                if (card.Zone == ZoneType.Library) card.ImportBattlefieldRegistration(entry);
                else (staticCombatRegistrations ??= []).Add((card, entry));
            }
        }

        // Pass 2d (#4148): every copied card and player gets its own
        // behaviour — abilities, costs, effects and the closures inside them —
        // bound to the copy's cards and players. One rebinder for the whole
        // copy so objects shared between cards stay shared within the copy.
        // Services reached become the copy's own.
        var rebinder = new SimRebinder(cardMap, playerMap, services);
        // A card in a library is bound when first needed (see
        // Card.RebindBehaviourWhenNeeded): most of a copy's cards are in
        // libraries, and a simulation draws few of them.
        foreach (var clonedCard in cardMap.Values)
        {
            var card = (Card)clonedCard;
            if (card.Zone == ZoneType.Library) card.RebindBehaviourWhenNeeded(rebinder);
            else card.RebindBehaviour(rebinder);
        }
        foreach (var p in players)
            playerMap[p].RebindBehaviour(rebinder);
        // #4441 — casting restrictions travel with the copy (CR 601.3), bound
        // by the same rebinder as the cards whose registrations made them. A
        // copy of a copy starts from the copy's own.
        var restrictions = Majik.Core.Rules.CastingRestrictions.CopyForSimulation(
            (players.Count > 0 ? players[0].SimCastingRestrictions : null) ?? running, rebinder);
        foreach (var p in players)
            playerMap[p].SimCastingRestrictions = restrictions;
        services.Services.Registries.Casting = restrictions;

        // Pass 3 (optional): clone the stack objects supported by the simulation.
        Majik.Core.Stack.Stack? clonedStack = null;
        if (liveStack != null)
            clonedStack = Majik.Core.Stack.Stack.CloneFrom(liveStack, cardMap, playerMap, live => rebinder.Rebind(live)!);

        // Pass 4 (optional): clone the per-turn tally, remapping Guid keys.
        TurnState? clonedTurnState = null;
        if (liveTurnState != null)
        {
            // Into the copy's own service: its driver and the behaviour that
            // captured the live tally read this one (one tally per game).
            clonedTurnState = services.Services.TurnState;
            clonedTurnState.CopyFrom(liveTurnState, cardMap, playerMap);
        }

        // Pass 5: re-register sim-cloneable continuous effects on the clone.
        // Anthems / lords (LordStaticEffect) must re-apply on the cloned battlefield
        // so P/T reads in the search sandbox are correct (CR 613).
        //
        // Algorithm:
        //   a) Find the live ContinuousEffectsService by scanning the original
        //      players' battlefields for any permanent with ActiveEffects != null.
        //      All battlefield permanents share one CES in production, so the
        //      first hit gives us the shared instance. If no permanent supplies it,
        //      the seated game's service can still have effects in other zones.
        //   b) If none found (no live CES), skip — every cloned permanent stays
        //      with ActiveEffects == null and returns base P/T, which is correct
        //      for boards that never had a CES wired.
        //   c) Use the copy's own ContinuousEffectsService.
        //   d) For each live effect whose Source is a battlefield permanent that
        //      was cloned (InstanceId is in cardMap) AND IsActive() (gates out
        //      inactive manland / transient effects), call effect.CloneForSim(...)
        //      and register the non-null result on the fresh CES.
        //      Effects whose CloneForSim returns null (bespoke long-tail not yet
        //      ported) are silently skipped — eval loses those effects temporarily.
        //   e) Assign the fresh CES to EVERY cloned battlefield permanent so
        //      non-source permanents also consult it for incoming buffs.
        //      Register() already wires the source permanent's ActiveEffects;
        //      the explicit assignment below covers the rest.
        var clonedPlayers = players.Select(p => playerMap[p]).ToList();
        ContinuousEffectsService? freshCes = null;

        ContinuousEffectsService? FindLiveCes()
        {
            foreach (var p in players)
            {
                var bf = p.Zones.GetZone(ZoneType.Battlefield).CardsView;
                for (var i = 0; i < bf.Count; i++)
                {
                    if (bf[i] is Permanent perm && perm.ActiveEffects != null)
                        return perm.ActiveEffects;
                }
            }
            // A seated game can have a graveyard grant even with an empty battlefield.
            return players.FirstOrDefault()?.Game?.Services.Effects is { EffectCount: > 0 } effects ? effects : null;
        }

        var liveCes = FindLiveCes();
        if (liveCes != null)
        {
            // A copy has one continuous-effects service: its own (#4148),
            // where its cards' layered effects and its resolving effects both
            // register.
            freshCes = services.Services.Effects;
            freshCes.RestoringSimulationEffects = true;

            // clonedPlayersProvider lazy lambda — available to CloneForSim overrides
            // that need a whole-roster resolver (e.g. future allPlayers-variant lords).
            IReadOnlyList<Player> ClonedPlayersProvider() => clonedPlayers;

            // Rule 613.2a: a copy effect carries its whole materialized set, including suspended
            // registrations. Rebinding a child a second time here would leave an unowned duplicate.
            List<(DefinedEffect Effect, CopyGifts Gifts)>? copiesToBind = null;
            var ownedByCopies = liveCes.RegisteredEffects.OfType<DefinedEffect>()
                .Where(e => e.Copy is not null).SelectMany(e => e.Copy!.Effects).ToHashSet();
            foreach (var liveEffect in liveCes.RegisteredEffects)
            {
                if (ownedByCopies.Contains(liveEffect)) continue;
                // Gate 1: effect must have a sim-anchor permanent that was cloned
                // (i.e. existed on the original battlefield).
                // SimAnchorPermanent is the cloner's routing key — it is the
                // permanent the cloned effect should be bound to. For source-carries-
                // effect cases (lords/anthems) this equals Source. For target-capturing
                // effects (BecomesPTEffect, PumpUntilEndOfTurnEffect, etc.) Source is null
                // or a non-battlefield permanent, so those classes override SimAnchorPermanent
                // to return _target instead — without touching Source (which carries live
                // CR 613.6 ability-suppression semantics). See ContinuousEffect.SimAnchorPermanent.
                if (liveEffect.SimAnchorPermanent is not Permanent liveSrc)
                {
                    // #4588 — an effect of a player (an emblem's) is data: the
                    // copy gets it for its own player.
                    if (liveEffect is DefinedEffect { Anchor: null, NamedPlayer: { } named }
                        && playerMap.TryGetValue(named, out var copied))
                    {
                        freshCes.Register(((DefinedEffect)liveEffect).ForCopy(anchor: null, copied));
                    }
                    continue;
                }
                if (!cardMap.TryGetValue(liveSrc.InstanceId, out var clonedCard)) continue;
                if (clonedCard is not Permanent clonedSrc) continue;

                // Gate 2: the effect must not have ended — the same test the live
                // game's Prune uses (#3805). An ended effect (a manland animation
                // whose land left, a lapsed duration) is skipped; a static
                // ability whose condition is false now (Dragon's Rage Channeler
                // without delirium) is cloned so the look-ahead sees it apply
                // when the condition comes true, as the live game does.
                if (liveEffect.HasEnded()) continue;

                // Delegate reconstruction to the effect itself.  Returns null for
                // bespoke effect classes not yet ported (acceptable — they return the
                // base-class default null and are silently skipped).
                var cloned2 = liveEffect.CloneForSim(clonedSrc, ClonedPlayersProvider);
                if (cloned2 != null)
                {
                    // #4757 — what the effect's own copy still shares with the
                    // live effect (a power function, a keyword list) is the
                    // copy's own.
                    rebinder.RebindInPlace(liveEffect, cloned2);
                    if (liveEffect is DefinedEffect { Copy: { } gifts } && cloned2 is DefinedEffect copy)
                        (copiesToBind ??= []).Add((copy, gifts));
                    cloned2.CopyCreationTimeFrom(liveEffect);
                    cloned2.CopyNextTurnDurationFrom(liveEffect, live => playerMap.TryGetValue(live, out var c) ? c : null);
                    freshCes.Register(cloned2);
                    if (liveEffect is DefinedStaticEffect { Rule.UsesSelector: true } staticRule)
                        ((DefinedStaticEffect)cloned2).CopyRegistrationLifetimeFrom(staticRule);
                }
            }

            // A battlefield registration can hold the undo for one of the other effects just cloned.
            // Bind the receipts after those effects have identities in the shared rebinder.
            if (copiesToBind is not null)
                foreach (var (effect, gifts) in copiesToBind) effect.Copy = (CopyGifts)rebinder.Rebind(gifts)!;

            // Assign the fresh CES to every cloned battlefield permanent (including
            // non-source permanents that receive incoming buffs from the lord).
            // Register() already wired ActiveEffects on each source permanent
            // (via the "if null" branch in Register); the loop below covers the
            // remaining permanents that are targets-only (no registered effect of
            // their own).
            foreach (var cp in clonedPlayers)
            {
                var bf = cp.Zones.GetZone(ZoneType.Battlefield).CardsView;
                for (var i = 0; i < bf.Count; i++)
                {
                    if (bf[i] is Permanent cperm)
                        cperm.ActiveEffects = freshCes;
                }
            }

            freshCes.RestoringSimulationEffects = false;
        }

        // The undo must reach the exact effect rebound in Pass 5. Installing
        // the entry normally would create a second effect.
        if (staticCombatRegistrations is not null)
            foreach (var (card, entry) in staticCombatRegistrations)
                card.ImportBattlefieldRegistration((Cards.BattlefieldRegistrations.Entry)rebinder.Rebind(entry)!);

        return new ClonedGame
        {
            Players = clonedPlayers,
            PlayerMap = playerMap,
            CardMap = cardMap,
            Rebinder = rebinder,
            Stack = clonedStack,
            TurnState = clonedTurnState,
            Effects = freshCes,
        };
    }
}
