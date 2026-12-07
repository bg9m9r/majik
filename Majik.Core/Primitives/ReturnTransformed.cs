using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Services;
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
    /// <summary>
    /// Do it for the source of the resolving triggered ability. False when it
    /// did not come back: the source is no longer the object the ability
    /// triggered for, or it could not be returned. A card that is not a
    /// transforming double-faced card (a copy of one) stays in exile
    /// (CR 712.14a); so does a token (CR 111.8).
    /// </summary>
    public static async ValueTask<bool> ExileThenReturnAsync(ResolutionContext rc, Permanent card, ZoneService? built = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(card);
        if (!rc.SourceIsTheObjectThatTriggered(card)) return false;
        var zones = ResolvingGame.Zones(rc, built);
        if (zones is null || card.Owner is not { } owner) return false;

        await zones.MoveCardToAsync(card, ZoneType.Exile, rc, owner).ConfigureAwait(false);
        if (card.Zone != ZoneType.Exile || card.IsToken) return false;
        if (card.MdfcState is not { BackFaceCharacteristics: not null } faces) return false;

        faces.TurnBackFaceUpToEnter();
        await zones.MoveCardToAsync(card, ZoneType.Battlefield, rc, owner).ConfigureAwait(false);
        if (card.Zone == ZoneType.Battlefield) return true;
        // CR 712.8a — it did not enter, so it is its front face where it is.
        faces.ReturnToFrontFace();
        return false;
    }
}
