using Majik.Core.Cards;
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
///   loyalty, life loss or poison (infect), with deathtouch and lifelink
///   (CR 120.3, 702.2b, 702.15b, 702.80a, 702.90b-c).</item>
/// </list>
/// Returns the damage dealt (0 when it was prevented).
/// </summary>
public static class DamageFunnel
{
    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>True while the funnel is dealing damage on this flow. Damage
    /// marked on a creature outside it went around the funnel.</summary>
    public static bool Dealing => Depth.Value > 0;

    /// <summary>Deal <paramref name="amount"/> damage to
    /// <paramref name="target"/> (a creature, planeswalker, other permanent or
    /// player).</summary>
    public static int Deal(
        object target,
        int amount,
        object? source = null,
        bool combat = false,
        ReplacementBus? bus = null,
        bool alreadyFiltered = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (amount <= 0) return 0;
        if (target is Player { HasLost: true }) return 0; // CR 800.4a — left the game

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
                    if (replaced is null || replaced.Amount <= 0) return 0;
                    amount = replaced.Amount;
                    // A replacement may redirect the damage (CR 615.8, 616).
                    target = (object?)replaced.TargetCreature ?? (object?)replaced.TargetPlaneswalker ?? (object?)replaced.TargetPlayer ?? target;
                }
            }
        }

        Depth.Value++;
        try
        {
            return Apply(target, amount, info);
        }
        finally
        {
            Depth.Value--;
        }
    }

    /// <summary>The intent for a target, or null for a shape the bus does not
    /// key on (an animated land that is not a creature object).</summary>
    public static DamageIntent? IntentFor(object target, int amount, object source, bool combat, DamageSourceInfo? info = null)
    {
        info ??= DamageSourceInfo.Of(source);
        DamageIntent? intent = target switch
        {
            Creature c => new DamageIntent(source, amount, TargetCreature: c),
            Planeswalker pw => new DamageIntent(source, amount, TargetPlaneswalker: pw),
            Permanent p when p.IsEffectivePlaneswalker() => new DamageIntent(source, amount, TargetPlaneswalker: p),
            Player pl => new DamageIntent(source, amount, TargetPlayer: pl),
            _ => null,
        };
        return intent is null ? null : intent with { IsCombatDamage = combat, SourceInfo = info };
    }

    private static int Apply(object target, int amount, DamageSourceInfo? info)
    {
        switch (target)
        {
            case Player p:
                if (p.HasLost) return 0;
                // CR 120.3 — record damage (Bloodthirst etc.) before applying.
                p.RecordDamageDealt(amount);
                // CR 702.90c — infect: poison counters instead of life loss.
                if (info?.PoisonToPlayers == true) p.AddPoisonCounters(amount);
                else p.LoseLife(amount);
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
            case Permanent p:
                // CR 702.80a / 702.90b — wither and infect deal damage to a
                // creature as -1/-1 counters; it was still dealt damage (120.3).
                if (info?.MinusCountersToCreatures == true)
                {
                    p.RecordDamageDealt(amount);
                    p.Counters.Add(Counters.CounterType.MinusOneMinusOne, amount);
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
        // controller to gain that much life, combat or not.
        if (info is { Lifelink: true, Controller: { } controller } && !controller.HasLost)
            controller.GainLife(amount);
        return amount;
    }

    // CR 702.2b / 704.5h — any nonzero damage from a deathtouch source.
    private static void MarkDeathtouch(Permanent p, DamageSourceInfo? info)
    {
        if (info?.Deathtouch == true) p.MarkedForDestructionByDeathtouch = true;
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
