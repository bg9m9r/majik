using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.Core.Services;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Steel Hellkite (Scars of Mirrodin, {6}).
///
/// Artifact Creature — Dragon 5/5. Oracle text (Scryfall):
///   "Flying.
///    {2}: This creature gets +1/+0 until end of turn.
///    {X}: Destroy each nonland permanent with mana value X whose
///    controller was dealt combat damage by this creature this turn.
///    Activate only once each turn."
///
/// ## Implemented (v1)
/// - 5/5 Artifact Creature — Dragon at {6} (multi-type via
///   <see cref="Card.AddCardType"/>, mirroring Esika's Chariot / Walking
///   Ballista).
/// - <b>Flying</b> (CR 702.9) wired as a <see cref="KeywordAbility"/>
///   marker; combat code reads it directly.
/// - <b>{2}: +1/+0 EOT</b>: vanilla <see cref="ActivatedAbility"/> with a
///   <see cref="ManaCostCost"/> of <c>{2}</c>; effect registers a
///   <see cref="PumpUntilEndOfTurnEffect"/> on Steel Hellkite for +1/+0
///   via <see cref="Creature.ActiveEffects"/>. No sorcery-speed gate
///   (printed as instant-speed pump).
/// - <b>{X}: Destroy each nonland permanent with mv = X whose
///   controller was dealt combat damage by this creature this turn.
///   Activate only once each turn.</b>
///   <list type="bullet">
///     <item>Mana cost <c>{X}</c> via <see cref="ManaCostCost"/>; X reads the
///     per-activation ledger (<see cref="ResolutionContext.ChosenX"/>).</item>
///     <item><b>Combat-damage-victim tracking (RE-SOURCE-SAFE)</b>: an
///     event-bus subscriber on <see cref="CombatDamageDealtEvent"/>
///     accumulates the players dealt combat damage this turn, keyed by the
///     damage-source permanent
///     (<c>Dictionary&lt;Permanent, HashSet&lt;Player&gt;&gt;</c>). Only damage
///     to a player counts: damage to a creature or planeswalker is not damage
///     dealt to its controller.
///     Keying by source — rather than gating
///     on a captured Steel Hellkite reference — is what makes the "damaged by
///     this creature this turn" linkage RE-SOURCEABLE: the {X} sweep is marked
///     <see cref="ActivatedAbility.RebindSafe"/> and reads its victim set off
///     its LIVE source (<see cref="ResolutionContext.Source"/>), so when
///     Agatha's Soul Cauldron re-homes it to a BEARER via
///     <see cref="ActivatedAbility.RebindTo"/> the sweep destroys permanents
///     whose controller the BEARER damaged (CR 707.2 / 613.1f), never the
///     exiled Steel Hellkite's stale linkage. The map is reset on
///     <see cref="TurnStartedEvent"/> (CR 700.5 — "this turn" memory ends at
///     the cleanup step; resetting on the next turn-start is observationally
///     identical and discards stale state across turn boundaries).</item>
///     <item><b>"Activate only once each turn" (CR 602.5b)</b>, and no timing
///     restriction beyond that: the ability is usable whenever its controller
///     has priority, in the combat damage step included. The limit follows this
///     card; a copy of the ability on another permanent (Agatha's Soul
///     Cauldron) is not limited.</item>
///     <item>Sweep iterates every battlefield read from the live
///     <c>ctx.Game.AllPlayers</c> (falls back to controller-only when no live
///     game context) and destroys every <b>nonland</b> permanent (Scryfall
///     oracle "each nonland permanent" — land detection via
///     <see cref="Card.HasType"/>(<see cref="CardType.Land"/>)) whose
///     <see cref="Card.ManaCostValue"/>'s total equals X AND whose controller
///     is in the tracked victim set for the sweep's live source.</item>
///   </list>
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the shape; with no game no combat damage is
///   seen, so the sweep destroys nothing.
/// </summary>
[CardName("Steel Hellkite")]
public static class SteelHellkiteFactory
{
    public const string CardName = "Steel Hellkite";
    public const string PrintedManaCost = "{6}";
    public const int Power = 5;
    public const int Toughness = 5;

    /// <summary>Steel Hellkite as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Build(ctx.Owner, ctx);
    }

    /// <summary>The printed shape, with no game to see combat damage.</summary>
    public static Creature Create(Player owner) => Build(owner, ctx: null);

    private static Creature Build(Player owner, CardBuildContext? ctx)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Dragon });

        // CR 301.1 / 302.1 — Artifact Creature: additively flag Artifact
        // so HasType lookups + colour identity see both types.
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // CR 702.9 Flying — keyword marker.
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Flying", card, owner));

        // ----------------------------------------------------------------
        // {2}: Steel Hellkite gets +1/+0 until end of turn.
        // CR 602.1 — plain activated ability, instant speed.
        //
        // RE-SOURCE-SAFE (agatha-stale-body-rewrite-then-migrate): the pump
        // reads the live ResolutionContext.Source (the ability's own Source at
        // resolution) and registers the PumpUntilEndOfTurnEffect on THAT
        // permanent, falling back to `card` only on the context-less legacy sync
        // path. Marked RebindSafe below so Agatha's Soul Cauldron re-homes the
        // REAL +1/+0 pump to a counter-bearing bearer via
        // ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — the pump bumps the
        // BEARER, never the exiled Steel Hellkite. The pump effect registers on
        // the subject's own ActiveEffects service (the bearer's, when re-homed),
        // so a re-home with no live effects service no-ops cleanly.
        // ----------------------------------------------------------------
        var pumpEffect = new Effect(
            $"{CardName}: +1/+0 EOT for {{2}}",
            ctx =>
            {
                var subject = (ctx.Source as Creature) ?? card;
                subject.ActiveEffects?.Register(new PumpUntilEndOfTurnEffect(subject, 1, 0));
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{2}") },
            effects: new IEffect[] { pumpEffect },
            rebindSafe: true));

        // ----------------------------------------------------------------
        // Combat-damage-victim tracker (RE-SOURCE-SAFE, agatha-rebind…sweep).
        //
        // The players dealt combat damage THIS turn, keyed BY THE DAMAGE-SOURCE
        // PERMANENT (CR 510.1c), so that when Agatha's Soul Cauldron re-homes
        // the {X} sweep to a BEARER (ActivatedAbility.RebindTo), the sweep reads
        // what the bearer damaged, never the exiled Steel Hellkite.
        //
        // Reset as each turn starts ("this turn").
        // ----------------------------------------------------------------
        var combatVictimsBySource = new Dictionary<Permanent, HashSet<Player>>();

        ctx?.Services.EventBus.Subscribe<CombatDamageDealtEvent>(e => TrackCombatVictim(e, combatVictimsBySource));
        ctx?.Services.EventBus.Subscribe<TurnStartedEvent>(_ => combatVictimsBySource.Clear());

        // ----------------------------------------------------------------
        // {X}: Destroy each nonland permanent with mana value X whose
        // controller was dealt combat damage by this creature this turn.
        // Activate only once each turn (CR 602.5b). Destroy: CR 701.7.
        // ----------------------------------------------------------------
        var used = ctx?.FlagForThisTurn(card) ?? new TurnFlag();

        var sweepEffect = new Effect(
            $"{CardName}: destroy each nonland permanent with mv = X whose controller took combat damage from this creature this turn",
            ctx =>
            {
                // CR 107.3 — the X chosen for this activation.
                var x = ctx.ChosenX ?? 0;

                // RE-SOURCE — "this creature" is the ability's LIVE source
                // (ResolutionContext.Source: the bearer when re-homed by Agatha,
                // Steel Hellkite itself otherwise). Fall back to `card` only on
                // the context-less legacy/shape path. The victim set is the one
                // tracked for THAT source.
                var sweepSource = ctx.Source ?? card;
                var victims = combatVictimsBySource.TryGetValue(sweepSource, out var v)
                    ? v
                    : EmptyVictims;

                ResolveDestroySweep(owner, x, ctx.Game?.AllPlayers, victims);
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{X}") },
            effects: new IEffect[] { sweepEffect },
            rebindSafe: true,
            canActivateCheck: () => !used.IsSet));

        // The limit counts activations, so it is spent while the ability is
        // still on the stack.
        ctx?.Services.EventBus.Subscribe<AbilityActivatedEvent>(e =>
        {
            if (e.Ability is ActivatedAbility a && a.Effects.Contains(sweepEffect) && ReferenceEquals(a.Source, card)) used.Set();
        });

        return card;
    }

    private static readonly HashSet<Player> EmptyVictims = new();

    // --- Combat-damage-victim tracker (CR 510.1c / 700.5) -----------------
    // RE-SOURCE-SAFE: keyed by the damage-SOURCE permanent (e.Source), not the
    // captured Steel Hellkite, so the "damaged by this creature this turn"
    // linkage is per-source and a re-homed (Agatha) ability reads the bearer's
    // own victim set off ResolutionContext.Source.
    private static void TrackCombatVictim(
        CombatDamageDealtEvent e,
        Dictionary<Permanent, HashSet<Player>> combatVictimsBySource)
    {
        if (e.Source is null) return;
        if (e.Amount <= 0) return;

        // CR 120 — only a player who was dealt damage; TargetPlayer is null
        // when a creature or planeswalker was.
        if (e.TargetPlayer is not { } victim) return;

        if (!combatVictimsBySource.TryGetValue(e.Source, out var set))
        {
            set = new HashSet<Player>();
            combatVictimsBySource[e.Source] = set;
        }
        set.Add(victim);
    }

    // --- {X}: destroy sweep (CR 701.7b) -----------------------------------
    private static void ResolveDestroySweep(
        Player owner,
        int x,
        IReadOnlyList<Player>? allPlayers,
        HashSet<Player> combatVictims)
    {
        if (combatVictims.Count == 0) return;

        var players = allPlayers ?? (IReadOnlyList<Player>)new[] { owner };

        foreach (var p in ApnapOrdering.PlayersThisTurn(players))
        {
            if (p == null) continue;
            DestroyMatchingPermanents(p, x, combatVictims);
        }
    }

    private static void DestroyMatchingPermanents(Player p, int x, HashSet<Player> combatVictims)
    {
        // Snapshot — destroying changes the battlefield list.
        // "each NONLAND permanent" — a land's mana value is 0, so without this
        // filter X=0 would sweep lands too.
        var victims = p.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Where(c => !c.HasType(CardType.Land))
            .Where(c => c.Controller != null && combatVictims.Contains(c.Controller))
            .Where(c => c.ManaCostValue.TotalValue == x)
            .ToList();

        foreach (var v in victims)
        {
            // CR 701.7, 702.12b — the destroy funnel: indestructible and
            // regeneration apply.
            Majik.Core.Primitives.Fx.MoveToGraveyard(v, ZoneMoveReason.Destroy);
        }
    }
}
