using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Primitives;

/// <summary>CR 712.20. The destination face's as-this-transforms effects apply to the turn in progress.</summary>
internal sealed record FaceTurnIntent(Permanent Permanent, FaceChangeKind Kind, bool ToBackFace) : IReplaceableEvent
{
    Player? IReplaceableEvent.AffectedPlayer => Permanent.Controller;
    string IReplaceableEvent.Outcome => $"{Permanent.Name} {Kind.ToString().ToLowerInvariant()}s";
    string IReplaceableEvent.CancelledOutcome => $"{Permanent.Name} stays as it is";
    int IReplaceableEvent.Preference => 0;
}
