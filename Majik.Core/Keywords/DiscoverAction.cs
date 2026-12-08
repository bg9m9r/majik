using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.57 — discover N, the one entry point of the action.
/// <para>
/// CR 701.57a — "Exile cards from the top of your library until you exile a
/// nonland card with mana value N or less. You may cast that card without
/// paying its mana cost if the resulting spell's mana value is less than or
/// equal to N. If you don't cast it, put that card into your hand. Put the
/// remaining exiled cards on the bottom of your library in a random order."
/// </para>
/// <list type="bullet">
/// <item>The exiling and the bottoming are cascade's (CR 702.85a), through
/// <see cref="CascadeAction"/>'s two steps; what differs is the test ("N or
/// less", not "less than") and that a card not cast goes to its owner's hand.</item>
/// <item>The cast is the game's cast without paying a mana cost (CR 601.2,
/// 118.9): modes and targets are chosen, {X} is 0, a cost increase is paid.
/// A card that can't be cast (no legal target, a timing rule of its own, a
/// card the engine refuses) is put into the hand.</item>
/// <item>CR 701.57b — the player discovered once this is done, "even if some
/// or all of those actions were impossible": the event is published also
/// when the library held no such card.</item>
/// <item>CR 701.57c — the last card exiled, when it has mana value N or less,
/// is the discovered card, cast or not; it is the event's object.</item>
/// </list>
/// </summary>
public static class DiscoverAction
{
    /// <summary>What a discover did.</summary>
    /// <param name="Exiled">Every card exiled, top of the library first.</param>
    /// <param name="Discovered">The discovered card (CR 701.57c), or null
    /// when the library ran out first.</param>
    /// <param name="WasCast">Whether the discovered card was cast; else it
    /// was put into its owner's hand.</param>
    public sealed record DiscoverResult(IReadOnlyList<ICard> Exiled, ICard? Discovered, bool WasCast);

    /// <summary>
    /// <paramref name="player"/> discovers <paramref name="count"/>
    /// (CR 701.57a) as the spell or ability of <paramref name="rc"/> resolves.
    /// </summary>
    public static async ValueTask<DiscoverResult> DiscoverAsync(
        ResolutionContext rc, Player player, int count, GameRandom? random = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(player);
        if (count < 0) count = 0;

        // "Exile cards from the top of your library until you exile a nonland
        // card with mana value N or less."
        var exiled = CascadeAction.ExileFromTheTopUntil(
            player, card => !CurrentTypes.HasType(card, CardType.Land) && CascadeAction.ManaValueOf(card) <= count,
            out var discovered);

        var wasCast = false;
        if (discovered is not null)
        {
            // "You may cast that card without paying its mana cost if the
            // resulting spell's mana value is less than or equal to N." The
            // cast path casts the card's front face, whose mana value chose it.
            var agent = rc.AgentFor(player);
            var castPath = rc.Game?.CastWithoutPayingManaCost;
            var wants = castPath is not null && (agent is null
                || await agent.ChooseYesNoAsync(
                    rc.Game,
                    $"Discover: cast {discovered.Name} without paying its mana cost? Otherwise it is put into your hand.",
                    discovered.Name,
                    rc.Ct).ConfigureAwait(false));
            if (wants) wasCast = await castPath!(player, discovered, rc.Ct).ConfigureAwait(false);

            // "If you don't cast it, put that card into your hand."
            if (!wasCast && discovered.Zone == ZoneType.Exile)
            {
                var owner = discovered.Owner ?? player;
                var zones = player.Game?.Services.Zones ?? ZoneServiceRegistry.Get(player);
                if (zones is not null) zones.MoveCard(discovered, ZoneType.Exile, ZoneType.Hand, owner);
                else owner.Zones.MoveCard(discovered, ZoneType.Exile, ZoneType.Hand);
            }
        }

        // "Put the remaining exiled cards on the bottom of your library in a
        // random order."
        CascadeAction.BottomInRandomOrder(player, exiled, keep: discovered, random);

        // CR 701.57b — discovered, whatever could be done.
        player.Bus?.Publish(new KeywordActionEvent(
            KeywordActionFamilies.Discover, player, count, discovered is null ? [] : [discovered]));
        return new DiscoverResult(exiled, discovered, wasCast);
    }
}
