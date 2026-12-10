using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2 / 732.1 — where a card was before an attempt to cast (or play) it
/// began, so a cancelled or illegal attempt is reversed: the same card object,
/// at the same position of the same zone. The one reversal every cast uses,
/// whatever face it is cast as: <see cref="SpellCastFlow"/> for its own steps,
/// and a dispatcher that asks questions before calling it.
/// <para>
/// A split half or an adventure is the card itself read as that face
/// (<see cref="Card.CastFace"/>, cleared as the cast ends). A modal
/// double-faced card's back face is a separate object that stands in for it
/// (<see cref="StandIn"/>), which <see cref="Reverse"/> removes.
/// </para>
/// </summary>
internal sealed class CastCheckpoint
{
    private readonly Card? _card;
    private readonly Zone? _zone;
    private readonly int _index;
    private readonly Card.BeforeCast? _before;
    private Card? _face;

    private CastCheckpoint(ICard card)
    {
        _card = card as Card;
        // No cast starts on the stack or the battlefield: a command naming a
        // card there has nothing to reverse.
        _zone = _card?.HeldBy as Zone is { Type: not (ZoneType.Stack or ZoneType.Battlefield) } held ? held : null;
        _index = _zone?.CardsView.TakeWhile(c => !ReferenceEquals(c, card)).Count() ?? 0;
        _before = _card is { Zone: not (ZoneType.Stack or ZoneType.Battlefield) } ? _card.RememberBeforeCast() : null;
    }

    public static CastCheckpoint Of(ICard card) => new(card);

    /// <summary>CR 712.3 — the attempt is made with <paramref name="face"/>, an
    /// object built for the card's back face, in the card's place.</summary>
    public void StandIn(Card face)
    {
        _face = face;
        ZoneService.StandInFace(_card!, face);
    }

    /// <summary>
    /// The attempt is over without the spell on the stack. A card that was
    /// moved to the stack has already been moved back by the cast flow; this
    /// puts it back at its position and gives back what the back face stood in
    /// for. Does nothing to a card that has since gone elsewhere.
    /// </summary>
    public void Reverse()
    {
        if (_card is null || _before is not { } before) return;
        if (_zone is null)
        {
            // Held by no zone list (a card set up by a test): nothing to put back.
            if (_card.Zone is not (ZoneType.Stack or ZoneType.Battlefield)) _card.ForgetReversedCast(before);
            return;
        }
        if (_face is { } face && ReferenceEquals(face.HeldBy, _zone))
        {
            ZoneService.RemoveStandInFace(face, _zone, _index);
        }
        // A cast from a back-face object itself: the move back made it the
        // card it stood for (CR 712.8a).
        var card = ReferenceEquals(_card.HeldBy, _zone) ? _card : ZoneService.StandsFor(_card);
        if (card is null || !ReferenceEquals(card.HeldBy, _zone)) return;
        _zone.RemoveCard(card);
        card.ReturnFromAside(_zone, _index);
        card.ForgetReversedCast(before);
    }
}
