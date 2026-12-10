using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Abilities;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// CR 116.2a / 305 — playing a land, a special action: the one judge of it and
/// the one commit. The priority offer is the dry run of
/// <see cref="WhyNot"/> (<see cref="Offering.OfferDryRun"/>), and every
/// dispatch asks it again before anything moves, whoever proposed the play
/// (#4867). A rule that can refuse a land play goes here and nowhere else.
/// Putting a land onto the battlefield with an effect is not playing it
/// (CR 305.4) and does not come here.
/// </summary>
internal static class LandPlay
{
    /// <summary>
    /// Why <paramref name="game"/>'s own player may not play
    /// <paramref name="card"/> now, or null. That they have priority is the
    /// caller's: only the priority loop dispatches, for the player it asked.
    /// </summary>
    /// <param name="card">The card as it is where it is played from.</param>
    /// <param name="game">The player's context at this priority window.</param>
    /// <param name="backFace">The back face of a modal double-faced card
    /// (CR 712.3).</param>
    public static string? WhyNot(ICard card, GameContext game, bool backFace = false)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(game);
        var player = game.Self;

        // CR 305.1 — only a land is played, a double-faced card by the face
        // chosen.
        var isLand = backFace
            ? card is Card { MdfcState: { CanCastEitherFace: true, CastableBackFace.IsLand: true } }
            : CurrentTypes.HasType(card, CardType.Land);
        if (!isLand) return $"Cannot play {card.Name}: it is not a land (CR 305.1).";

        // CR 305.1 / 305.2 / 305.3 — their own main phase with an empty stack,
        // and a land play left this turn.
        if (!ActivationLegality.SorceryWindow(game, player) || !game.LandPlayAvailable)
        {
            return "No land can be played now (CR 305.2).";
        }

        // CR 305.1 / 116.2a — from their hand, unless an effect lets them play
        // it from where it is. A back land face is played from the hand only:
        // no permission offers it from anywhere else yet.
        if (!Holds(player.Zones.Hand.GetCards(), card)
            && (backFace || !Holds(PlayPermissions.Lands(player, game.AllPlayers, game.ActivePlayer), card)))
        {
            return $"Cannot play {card.Name}: it is not in your hand and no effect lets you play it from where it is (CR 305.1).";
        }

        // #4156 — a land the engine does not implement is not played.
        return CardImplementation.IsFacePlayable(card, backFace, out var notImplemented) ? null : notImplemented;
    }

    /// <summary>
    /// Put a land <see cref="WhyNot"/> allowed onto the battlefield and use up
    /// the land play (CR 305.2). The asynchronous move lets an entry
    /// replacement ask the player ("you may pay 2 life").
    /// </summary>
    public static async ValueTask CommitAsync(
        ICard land, Player player, ZoneService zones, LandDropTracker landDrops, ResolutionContext resolution)
    {
        await zones.MoveCardToAsync(land, ZoneType.Battlefield, resolution, controller: player)
            .ConfigureAwait(false);
        landDrops.RecordLandPlayed(player);
    }

    // The object itself, not one that answers to the same id.
    private static bool Holds(IEnumerable<ICard> cards, ICard card) =>
        cards.Any(c => ReferenceEquals(c, card));
}
