using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// Shared sacrifice-as-cost rail (CR 601.2f / 701.16) used by the
/// <c>Sacrifice*Cost</c> additional-cost picker family
/// (<see cref="SacrificeCreatureCost"/>, <see cref="SacrificeAnArtifactCost"/>,
/// <see cref="SacrificeFilteredCost"/>, …). Performs the battlefield →
/// owner's-graveyard move every sacrifice cost shares AND, when an
/// <see cref="IEventBus"/> is supplied, publishes a
/// <see cref="PermanentSacrificedEvent"/> crediting the cost-payer as the
/// sacrificing player (CR 701.16a — "its controller") so "whenever a/an
/// [player/opponent] sacrifices …" aristocrat payoffs (It That Betrays,
/// Mayhem Devil, Writhing Chrysalis) fire on the cost-payment path — not just
/// on edict / named-factory sacrifices.
///
/// <para>This consolidates the previously-duplicated raw
/// <c>RemoveCard / AddCard / SetZone</c> triplet each sacrifice cost class
/// inlined (which published nothing). A null bus publishes on the game's bus
/// for the payer (<see cref="EventBusRegistry"/>); outside a game, nothing.</para>
/// </summary>
internal static class SacrificeCostHelper
{
    /// <summary>
    /// CR 701.16 — sacrifice <paramref name="permanent"/>: move it from the
    /// paying player's battlefield to its owner's graveyard, then publish a
    /// <see cref="PermanentSacrificedEvent"/> on <paramref name="eventBus"/>
    /// (when non-null) crediting <paramref name="payer"/> as the sacrificing
    /// player (CR 701.16a).
    /// </summary>
    /// <param name="payer">The player paying the cost — the sacrificing player
    /// (CR 601.2f — the cost is paid by the spell/ability's controller, who is
    /// the permanent's controller at sacrifice time, CR 701.16a).</param>
    /// <param name="permanent">The permanent being sacrificed.</param>
    /// <param name="eventBus">Optional event bus. Null preserves the legacy
    /// publish-nothing posture.</param>
    public static void Sacrifice(Player payer, ICard permanent, IEventBus? eventBus)
    {
        if (payer is null) throw new ArgumentNullException(nameof(payer));
        if (permanent is null) throw new ArgumentNullException(nameof(permanent));

        // CR 111.7 — snapshot token-ness BEFORE the move; a token ceases to
        // exist as an SBA the instant it reaches the graveyard, so the flag
        // must be read while it is still the live battlefield object.
        var wasToken = permanent is Permanent p && p.IsToken;

        // CR 701.16a — only a permanent on the battlefield can be sacrificed.
        // Moving anything else would leave it in its real zone AND add it to
        // the graveyard (one card in two zones, CR 400.1).
        if (permanent.Zone != ZoneType.Battlefield)
            throw new InvalidOperationException(
                $"Cannot sacrifice {permanent.Name}: it is in the {permanent.Zone}, not on the battlefield (CR 701.16a).");

        // CR 400.3 / 701.21a — the card goes to its OWNER's graveyard, from
        // the battlefield, whoever owns it.
        var owner = permanent.Owner ?? payer;

        // In a game the zone service makes the move and announces the sacrifice
        // with it (#5315), inside the event of what is sacrificed together (#5344).
        if (ZoneServiceRegistry.Get(owner) is { } zones)
        {
            zones.Sacrifice(permanent);
            return;
        }

        payer.Zones.Battlefield.RemoveCard(permanent);
        owner.Zones.Graveyard.AddCard(permanent);
        permanent.SetZone(ZoneType.Graveyard);

        // CR 701.16a — publish AFTER the zone move so a payoff that reads the
        // sacrificed card (It That Betrays) finds it in the graveyard.
        // A cost built without a bus (Claws of Gix's, Lava Dart's flashback)
        // publishes on the game's bus for the payer, so every sacrifice paid
        // as a cost is seen (Mayhem Devil). Outside a game there is none.
        (eventBus ?? EventBusRegistry.Get(payer))?.Publish(new PermanentSacrificedEvent(permanent, payer, wasToken));
    }
}
