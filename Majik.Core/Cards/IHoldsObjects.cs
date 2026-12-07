namespace Majik.Core.Cards;

/// <summary>
/// Something that can still ask about an object that is gone (CR 608.2h): a
/// spell or ability on the stack, a trigger waiting for it, a delayed trigger,
/// a continuous effect. The last known information of what it refers to outlasts
/// the turn (<see cref="Majik.Core.Game.Game.ForgetUnreferencedObjects"/>).
/// </summary>
internal interface IHoldsObjects
{
    IEnumerable<ObjectRef> HeldObjects { get; }
}
