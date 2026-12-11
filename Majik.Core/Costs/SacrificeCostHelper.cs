using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// Shared sacrifice-as-cost rail (CR 601.2f / 701.16) used by the
/// <c>Sacrifice*Cost</c> additional-cost picker family
/// (<see cref="SacrificeCreatureCost"/>,
/// <see cref="SacrificeFilteredCost"/>, …). Performs the battlefield →
/// owner's-graveyard move every sacrifice cost shares; the zone service
/// announces it with the move (#5315), which publishes a
/// <see cref="PermanentSacrificedEvent"/> crediting the cost-payer as the
/// sacrificing player (CR 701.16a — "its controller") so "whenever a/an
/// [player/opponent] sacrifices …" aristocrat payoffs (It That Betrays,
/// Mayhem Devil, Writhing Chrysalis) fire on the cost-payment path — not just
/// on edict / named-factory sacrifices.
///
/// <para>This consolidates the previously-duplicated raw
/// <c>RemoveCard / AddCard / SetZone</c> triplet each sacrifice cost class
/// inlined. Outside a game, nothing is announced.</para>
/// </summary>
internal static class SacrificeCostHelper
{
    internal static (IReadOnlyList<Card> Cards, System.Collections.Immutable.ImmutableArray<PaidObject> Paid) PaySelection(
        ObjectCostSelection selection, Player payer, string description, bool allowDefault)
    {
        var result = selection.Take(payer, description, allowDefault);
        Sacrifice(selection.PaymentBy(payer), result.Cards);
        return result;
    }

    /// <summary>
    /// CR 601.2h, 701.21a — a cost that sacrifices several permanents sacrifices them at the
    /// same time: one event, with one batch of the returns it causes (CR 610.3d).
    /// </summary>
    public static void Sacrifice(Player payer, IReadOnlyList<ICard> permanents, ICard? source = null)
        => Sacrifice(new(payer, new(source, IsCost: true)), permanents);

    public static void Sacrifice(SacrificePayment payment, IReadOnlyList<ICard> permanents)
    {
        ArgumentNullException.ThrowIfNull(permanents);
        using var together = ZoneService.SimultaneouslyIn(payment.Payer);
        foreach (var permanent in permanents) Sacrifice(payment, permanent);
    }

    /// <summary>
    /// CR 701.16 — sacrifice <paramref name="permanent"/>: move it from the
    /// paying player's battlefield to its owner's graveyard. The game's zone
    /// service announces it (<see cref="PermanentSacrificedEvent"/>, crediting the
    /// permanent's controller as the sacrificing player, CR 701.16a).
    /// </summary>
    /// <param name="payer">The player paying the cost — the sacrificing player
    /// (CR 601.2f — the cost is paid by the spell/ability's controller, who is
    /// the permanent's controller at sacrifice time, CR 701.16a).</param>
    /// <param name="permanent">The permanent being sacrificed.</param>
    public static void Sacrifice(Player payer, ICard permanent, ICard? source = null)
        => Sacrifice(new(payer, new(source, IsCost: true)), permanent);

    public static void Sacrifice(SacrificePayment payment, ICard permanent)
    {
        var (payer, cause) = payment;
        if (payer is null) throw new ArgumentNullException(nameof(payer));
        if (permanent is null) throw new ArgumentNullException(nameof(permanent));

        // CR 701.16a — only a permanent on the battlefield can be sacrificed.
        // Moving anything else would leave it in its real zone AND add it to
        // the graveyard (one card in two zones, CR 400.1).
        if (!SacrificeChoice.CanSacrifice(payment, permanent))
            throw new InvalidOperationException(
                $"Cannot sacrifice {permanent.Name}: {payer.Name} cannot sacrifice it for this cost (CR 701.21a).");

        // CR 400.3 / 701.21a — the card goes to its OWNER's graveyard, from
        // the battlefield, whoever owns it.
        var owner = permanent.Owner ?? payer;

        // The zone service makes the move and announces the sacrifice with it
        // (#5315), inside the event of what is sacrificed together (#5344). With
        // no game there is no zone service and nothing announces a sacrifice.
        if (ZoneServiceRegistry.Get(owner) is { } zones)
        {
            zones.Sacrifice(permanent, payer, cause);
            return;
        }

        payer.Zones.Battlefield.RemoveCard(permanent);
        owner.Zones.Graveyard.AddCard(permanent);
        permanent.SetZone(ZoneType.Graveyard);
    }
}
