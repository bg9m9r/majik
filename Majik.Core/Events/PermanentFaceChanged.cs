using Majik.Core.Cards;
using Majik.Core.Primitives;

namespace Majik.Core.Events;

/// <summary>A host's immutable observations at one instant of a move or transition.</summary>
public interface ICardObservation { }

/// <summary>Rules 701.27, 701.28. The same permanent has turned over in place.</summary>
public sealed class PermanentFaceChanged(Permanent permanent, FaceChangeKind kind,
    ICardObservation? before, ICardObservation? after) : GameEvent
{
    public Permanent Permanent { get; } = permanent;
    public FaceChangeKind Kind { get; } = kind;
    public ICardObservation? Before { get; } = before;
    public ICardObservation? After { get; } = after;
}
