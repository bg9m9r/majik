using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Players;
using Majik.Core.Definitions;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// "Exile [this permanent], then return it to the battlefield transformed under
/// its owner's control" (CR 400.7, 712.14a). Two zone changes through the zone
/// service, so leaving and entering are seen and replaced, and the permanent
/// that comes back is a new object: no damage or counters, not yet activated,
/// summoning sick. It enters with its back face up, so a planeswalker back
/// enters with its loyalty (CR 306.5b, <see cref="EntryCounters"/>) plus any
/// "enters with" of that face.
/// <para>Not <see cref="Majik.Core.CardData.MDFCs.MdfcState.Transform"/>, which
/// turns the same permanent over (CR 701.27a) and gives no loyalty.</para>
/// </summary>
public static class ReturnTransformed
{
    /// <summary>CR 400.7e, 710.2. A dies trigger can find the object its source became in
    /// the graveyard. A copy returns as its own printing. CR 111.8 prevents a token's return.</summary>
    internal static async ValueTask FromGraveyardFlippedAsync(ResolutionContext rc, Permanent card)
    {
        if (!rc.SourceIsStillThatCard(card, ZoneType.Graveyard) || card.IsToken || card.Owner is not { } owner) return;
        var zones = ResolvingGame.Zones(rc, null) ?? Game.GameBuilder.BuildDetached().Services.Zones;
        await ReturnAsync(rc, card, owner, zones, flipped: true).ConfigureAwait(false);
    }

    private static async ValueTask<bool> ReturnAsync(ResolutionContext rc, Permanent card,
        Player controller, ZoneService zones, bool flipped = false)
    {
        await zones.MoveCardAsync(card, card.Zone, ZoneType.Battlefield, rc, controller, entersFlipped: flipped)
            .ConfigureAwait(false);
        return card.Zone == ZoneType.Battlefield;
    }

    /// <summary>
    /// Do it for the source of the resolving triggered ability. False when it
    /// did not come back: the source is no longer the object the ability
    /// triggered for, or it could not be returned. A card that is not a
    /// transforming double-faced card (a copy of one) stays in exile
    /// (CR 712.14a); so does a token (CR 111.8). A chapter that specifies
    /// "under your control" supplies its controller in <paramref name="returnController"/>.
    /// </summary>
    public static async ValueTask<bool> ExileThenReturnAsync(ResolutionContext rc, Permanent card,
        ZoneService? built = null, Player? returnController = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(card);
        if (!rc.SourceIsStillThatPermanent(card)) return false;
        if (card.Owner is not { } owner) return false;
        var zones = ResolvingGame.Zones(rc, built) ?? Game.GameBuilder.BuildDetached().Services.Zones;

        await zones.MoveCardToAsync(card, ZoneType.Exile, rc, owner).ConfigureAwait(false);
        if (card.Zone != ZoneType.Exile || card.IsToken) return false;
        if (card.MdfcState is not { } faces
            || (faces.BackFaceCharacteristics is null && card.PrintedDefinition?.Layout != Layout.Transform)) return false;

        faces.TurnBackFaceUpToEnter();
        try
        {
            return await ReturnAsync(rc, card, returnController ?? owner, zones).ConfigureAwait(false);
        }
        finally
        {
            // CR 712.8a - if it did not enter, it is front face up where it is.
            if (card.Zone != ZoneType.Battlefield) faces.ReturnToFrontFace();
        }
    }
}
