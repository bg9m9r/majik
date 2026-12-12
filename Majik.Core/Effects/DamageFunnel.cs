using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// #3991 — the one damage funnel (CR 120). Every damage event, combat and
/// noncombat, comes here once:
/// <list type="number">
///   <item>the source is the explicit one when the caller has it, otherwise
///   the source of the spell or ability resolving on this flow
///   (<see cref="DamageSourceScope"/>, CR 609.7 / 120.1). Damage with no
///   determinable source is reported (<see cref="DamageWithoutSourceEvent"/>)
///   and dealt unreplaced, never silently given a null source;</item>
///   <item>a <see cref="DamageIntent"/> carrying combat or noncombat and what
///   the rules read from the source (<see cref="DamageSourceInfo"/>) goes
///   through the game's <see cref="ReplacementBus"/> once (CR 614, 615). An
///   intent the caller already filtered is marked and not filtered again;</item>
///   <item>the result is dealt: marked damage, -1/-1 counters (wither, infect),
///   loyalty, life loss or poison (infect, toxic), with deathtouch and lifelink
///   (CR 120.3, 702.2b, 702.15b, 702.80a, 702.90b-c, 702.164c).</item>
/// </list>
/// Returns the damage dealt (0 when it was prevented).
/// </summary>
public static class DamageFunnel
{
    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>True while the funnel is dealing damage on this flow. Damage
    /// marked on a creature outside it went around the funnel.</summary>
    public static bool Dealing => Depth.Value > 0;

    private static readonly AsyncLocal<SimultaneousDamage?> Open = new();

    /// <summary>
    /// CR 510.2, 119.9, 702.15b — damage dealt at the same time (combat
    /// damage). While the returned scope is open, the life a lifelink source's
    /// damage gives is one life-gaining event per source however many
    /// creatures, planeswalkers and players it damaged; it is gained (as
    /// replaced) and announced when the scope closes, after the damage events.
    /// A scope opened inside another one does nothing.
    /// </summary>
    public static IDisposable Simultaneously()
    {
        if (Open.Value is not null) return SimultaneousDamage.Nested;
        var scope = new SimultaneousDamage();
        Open.Value = scope;
        return scope;
    }

    private sealed class SimultaneousDamage : IDisposable
    {
        public static readonly IDisposable Nested = new NestedScope();
        private readonly List<(Player Controller, object Source, int Amount)> _gains = new();
        private readonly HashSet<(IEventBus Bus, Player Controller, Player Damaged)> _combatHits = [];
        private bool _closed;
        private ContinuousEffectsService.SimultaneousChange? _change;

        public void Include(object target) => _change ??= Primitives.Fx.ChangeTogether(target);

        public void RecordHit(IEventBus bus, Player controller, Player damaged) =>
            _combatHits.Add((bus, controller, damaged));

        public void Add(Player controller, object source, int amount)
        {
            for (var i = 0; i < _gains.Count; i++)
            {
                var (c, s, a) = _gains[i];
                if (ReferenceEquals(c, controller) && ReferenceEquals(s, source))
                {
                    _gains[i] = (c, s, a + amount);
                    return;
                }
            }
            _gains.Add((controller, source, amount));
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            Open.Value = null;
            using var change = _change;
            foreach (var hit in _combatHits)
                hit.Bus.Publish(new CreaturesHitPlayer(hit.Controller, hit.Damaged));
            foreach (var (controller, _, amount) in _gains)
                controller.AnnounceLifeChange(controller.ApplyLifeGain(amount));
        }

        private sealed class NestedScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    /// <summary>Deal <paramref name="amount"/> damage to
    /// <paramref name="target"/> (a creature, planeswalker, other permanent or
    /// player).</summary>
    public static int Deal(
        object target,
        int amount,
        object? source = null,
        bool combat = false,
        ReplacementBus? bus = null,
        bool alreadyFiltered = false,
        IEventBus? events = null,
        bool spell = false,
        bool firstStrike = false) =>
        DealWithResult(target, amount, source, combat, bus, alreadyFiltered, events, spell, firstStrike).Amount;

    /// <summary>Deals damage and returns the recipient and amount after replacements (CR 120.4).</summary>
    internal static (int Amount, object? Recipient) DealWithResult(
        object target,
        int amount,
        object? source = null,
        bool combat = false,
        ReplacementBus? bus = null,
        bool alreadyFiltered = false,
        IEventBus? events = null,
        bool spell = false,
        bool firstStrike = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (amount <= 0) return default;
        if (target is Player { HasLost: true }) return default; // CR 800.4a — left the game
        // CR 120.1 / 400.7 — damage is dealt to permanents. A reference to one
        // that has left (Walking Ballista pinging itself, dead from paying the
        // cost) is to an object that no longer exists.
        if (target is Permanent { HasLeftTheBattlefield: true }) return default;

        // CR 120.3. The counters, life loss and lifelink of this damage share
        // one duration checkpoint, including the gains deferred by a group.
        var group = Open.Value;
        group?.Include(target);
        using var changeTogether = group is null ? Primitives.Fx.ChangeTogether(target) : null;
        source ??= DamageSourceScope.SourceOf(DamageSourceScope.Current);
        var info = source is null ? null : DamageSourceInfo.Of(source);
        if (source is null)
        {
            ReportWithoutSource(target, amount);
        }
        else if (!alreadyFiltered)
        {
            bus ??= BusFor(target);
            if (bus is not null)
            {
                var intent = IntentFor(target, amount, source, combat, info!);
                if (intent is not null)
                {
                    var replaced = bus.Apply(intent);
                    if (replaced is null || replaced.Amount <= 0) return default;
                    amount = replaced.Amount;
                    // A replacement may redirect the damage (CR 615.8, 616).
                    target = replaced.Target ?? target;
                }
            }
        }

        int dealt;
        var lifeChanges = new List<LifeChangedEvent>(2);
        Depth.Value++;
        try
        {
            dealt = Apply(target, amount, source, combat, info, lifeChanges);
        }
        finally
        {
            Depth.Value--;
        }

        // CR 903.10a — before the damage is announced, so whatever reads the
        // event sees the total that includes it.
        if (combat && dealt > 0 && target is Player hit) CountCommanderDamage(source, hit, dealt);
        // CR 120.3 — one damage event per funnel call, published here, so a
        // "deals damage" / "is dealt damage" trigger does not depend on which
        // code dealt the damage.
        if (dealt > 0) Publish(source, target, dealt, combat, spell, events, firstStrike);
        // CR 120.3a, 702.15b — then the life the damage took and gave, each its
        // own event (CR 119.9): what a reader of the log sees caused first.
        foreach (var change in lifeChanges) change.Player.AnnounceLifeChange(change);
        return dealt > 0 ? (dealt, target) : default;
    }

    /// <summary>
    /// CR 903.10a — the game counts the combat damage each commander deals to
    /// each player. Counted here, where the damage is dealt, so it is the
    /// amount and the player left after prevention, replacement and
    /// redirection (CR 614, 615). Being a commander is the card's (CR 903.3).
    /// The loss is a state-based action (CR 704.6c).
    /// </summary>
    private static void CountCommanderDamage(object? source, Player player, int dealt)
    {
        if (source is ICard card && player.Game?.Commanders is { } commanders && commanders.IsCommander(card))
            commanders.NoteCombatDamage(card, player, dealt);
    }

    /// <summary>The <see cref="DamageDealtEvent"/> for damage the funnel dealt
    /// (a <see cref="CombatDamageDealtEvent"/> for combat damage).</summary>
    private static void Publish(
        object? source, object target, int dealt, bool combat, bool spell, IEventBus? events, bool firstStrike)
    {
        var targetPlayer = target as Player;
        var targetCard = target as ICard;
        var player = targetPlayer ?? targetCard?.Controller ?? targetCard?.Owner;
        events ??= EventBusRegistry.Get(player) ?? EventBusRegistry.Default;
        if (events is null) return;

        var sourceCard = source as ICard;
        // The source is the card; a player is named only when no card is.
        var sourcePlayer = sourceCard is null ? source as Player : null;
        if (sourceCard is null && sourcePlayer is null) return; // no source: reported as DamageWithoutSourceEvent

        // The bus dispatches on the published type: publish the concrete one.
        if (combat && source is Permanent attacker)
        {
            events.Publish(targetPlayer is not null
                ? new CombatDamageDealtEvent(attacker, targetPlayer, dealt, firstStrike)
                : new CombatDamageDealtEvent(attacker, targetCard, dealt, firstStrike));
            if (targetPlayer is not null && attacker.IsEffectivelyCreature() && attacker.Controller is { } controller)
            {
                if (Open.Value is { } group) group.RecordHit(events, controller, targetPlayer);
                else events.Publish(new CreaturesHitPlayer(controller, targetPlayer));
            }
        }
        else
            events.Publish(new DamageDealtEvent(sourceCard, sourcePlayer, targetCard, targetPlayer, dealt,
                spell || IsSpell(sourceCard) ? DamageType.Spell : DamageType.Ability));
    }

    // A spell's damage: an instant or sorcery card (its source while it
    // resolves, CR 608.2h); any other card's damage is from it or its ability.
    private static bool IsSpell(ICard? card) =>
        card is not null && (CurrentTypes.HasType(card, Cards.Types.CardType.Instant) || CurrentTypes.HasType(card, Cards.Types.CardType.Sorcery));

    /// <summary>The intent for a target, or null for a shape the bus does not
    /// key on (a permanent that is neither a creature nor a planeswalker).</summary>
    public static DamageIntent? IntentFor(object target, int amount, object source, bool combat, DamageSourceInfo? info = null)
    {
        info ??= DamageSourceInfo.Of(source);
        DamageIntent? intent = target switch
        {
            // CR 120.3c — a planeswalker, a planeswalker card that is also a
            // creature included (Apply marks the damage on it as well).
            Planeswalker pw => new DamageIntent(source, amount, TargetPlaneswalker: pw),
            // CR 712.8e — a card with its planeswalker back face up, which is
            // not a creature while that face is up.
            Permanent p when p.IsEffectivePlaneswalker() && !p.IsEffectivelyCreature()
                => new DamageIntent(source, amount, TargetPlaneswalker: p),
            // CR 120.3e — whatever is a creature now (CR 613.1d): a creature
            // card, or a land animated into one (#4352).
            Permanent p when p.IsEffectivelyCreature() => new DamageIntent(source, amount, TargetCreature: p),
            Permanent { IsBattle: true } => new DamageIntent(source, amount),
            Player pl => new DamageIntent(source, amount, TargetPlayer: pl),
            _ => null,
        };
        return intent is null ? null : intent with
        {
            IsCombatDamage = combat,
            SourceInfo = info,
            TargetBattle = target is Permanent { IsBattle: true } battle ? battle : null,
        };
    }

    private static int Apply(object target, int amount, object? source, bool combat, DamageSourceInfo? info, List<LifeChangedEvent> lifeChanges)
    {
        // CR 120.3h also applies when the Battle has another card type.
        if (target is Permanent { IsBattle: true } battle)
            Services.CountersService.Remove(battle, Counters.CounterType.Defense, amount);

        switch (target)
        {
            case Player p:
                if (p.HasLost) return 0;
                // CR 120.3 — record damage (Bloodthirst etc.) before applying.
                p.RecordDamageDealt(amount);
                // CR 702.90b — infect: poison counters instead of life loss.
                var poison = 0;
                if (info?.PoisonToPlayers == true) poison = amount;
                else if (p.ApplyLifeLoss(amount) is { } lost) lifeChanges.Add(lost);
                // CR 120.3, 702.164c — toxic: combat damage also gives its
                // total toxic value, to the player dealt it (CR 614.9).
                if (combat) poison += info?.Toxic ?? 0;
                if (poison > 0) p.AddPoisonCounters(poison, putBy: info?.Controller, byEffect: false);
                break;
            // CR 120.3c / 120.3e — a planeswalker that is also a creature has
            // the damage marked as well (MarkDamage removes the loyalty too).
            case Planeswalker pw when pw.IsEffectivelyCreature():
                pw.MarkDamage(amount);
                MarkDeathtouch(pw, info);
                break;
            // CR 120.3c — damage to a planeswalker removes loyalty. Stamp "was
            // dealt damage this turn" here: RemoveLoyalty is also a cost.
            case Planeswalker pw:
                pw.RecordDamageDealt(amount);
                pw.RemoveLoyalty(amount);
                break;
            // CR 711 / 306.7 — a creature-front DFC flipped to its planeswalker
            // back carries a transient loyalty body.
            case Permanent p when p.IsEffectivePlaneswalker():
                p.RecordDamageDealt(amount);
                p.RemoveTransientLoyalty(amount);
                break;
            case Permanent { IsBattle: true } p when !p.IsEffectivelyCreature():
                p.RecordDamageDealt(amount);
                break;
            case Permanent p:
                // CR 702.80a / 702.90b — wither and infect deal damage to a
                // creature as -1/-1 counters; it was still dealt damage (120.3).
                if (info?.MinusCountersToCreatures == true)
                {
                    p.RecordDamageDealt(amount);
                    // The counters are put on it, so they can be replaced
                    // (CR 614.1a); the damage was dealt either way.
                    Services.CountersService.Add(
                        p, Counters.CounterType.MinusOneMinusOne, amount, replacements: null, byEffect: false,
                        putBy: info?.Controller);
                }
                else
                {
                    p.MarkDamage(amount);
                }
                MarkDeathtouch(p, info);
                break;
            default:
                return 0;
        }

        // CR 702.15b — damage dealt by a source with lifelink causes its
        // controller to gain that much life, combat or not. Damage dealt at
        // once by one source is one gain (CR 119.9; see Simultaneously).
        if (info is { Lifelink: true, Controller: { } controller })
        {
            if (Open.Value is { } simultaneous && source is not null)
                simultaneous.Add(controller, source, amount);
            else if (controller.ApplyLifeGain(amount) is { } gained)
                lifeChanges.Add(gained);
        }
        return amount;
    }

    // CR 702.2b / 704.5h — any nonzero damage from a deathtouch source.
    private static void MarkDeathtouch(Permanent p, DamageSourceInfo? info)
    {
        if (info?.Deathtouch == true) p.MarkedForDestructionByDeathtouch = true;
    }

    /// <summary>
    /// CR 615.12 — "Damage can't be prevented this turn" (Skullcrack, Stomp,
    /// Wild Slash with ferocious): registers the turn-long suppression on the
    /// game's replacement bus. The bus is <paramref name="bus"/>, else the one
    /// of <paramref name="controller"/>, else the one of the resolving spell's
    /// controller.
    /// </summary>
    public static void DamageCantBePreventedThisTurn(ReplacementBus? bus = null, Player? controller = null)
    {
        controller ??= (DamageSourceScope.SourceOf(DamageSourceScope.Current) as ICard) is { } card
            ? card.Controller ?? card.Owner
            : null;
        bus ??= controller is null ? null : Services.ZoneServiceRegistry.Get(controller)?.Replacements;
        bus?.RegisterSuppressor(new DamageCantBePreventedThisTurn());
    }

    private static ReplacementBus? BusFor(object target)
    {
        var player = target switch
        {
            Player pl => pl,
            ICard c => c.Controller ?? c.Owner,
            _ => null,
        };
        return Services.ZoneServiceRegistry.Get(player)?.Replacements;
    }

    private static void ReportWithoutSource(object target, int amount)
    {
        var player = target switch
        {
            Player pl => pl,
            ICard c => c.Controller ?? c.Owner,
            _ => null,
        };
        (EventBusRegistry.Get(player) ?? EventBusRegistry.Default)?.Publish(
            new DamageWithoutSourceEvent(target, amount, Environment.StackTrace));
    }
}

/// <summary>#3991 — damage was dealt with no determinable source: no spell or
/// ability was resolving and the caller named none. A guard failure, reported
/// so a real game can flag it; the damage is dealt unreplaced.</summary>
public sealed class DamageWithoutSourceEvent(object target, int amount, string where) : GameEvent
{
    public object Target { get; } = target;
    public int Amount { get; } = amount;
    public string Where { get; } = where;
}

/// <summary>#3991 — damage was marked on a permanent outside
/// <see cref="DamageFunnel"/>, so no replacement or source rule saw it.</summary>
public sealed class DamageOutsideFunnelEvent(object target, int amount, string where) : GameEvent
{
    public object Target { get; } = target;
    public int Amount { get; } = amount;
    public string Where { get; } = where;
}
