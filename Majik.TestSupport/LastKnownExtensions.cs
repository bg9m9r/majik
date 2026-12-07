using Majik.Core.Cards;

namespace Majik.TestSupport;

public static class LastKnownExtensions
{
    /// <summary>CR 603.10a — the permanent as it last existed on the
    /// battlefield, the last time it left; null until it has. For an assertion
    /// about "what died": code that holds an <see cref="ObjectRef"/> asks
    /// <see cref="Majik.Core.Game.Game.LastKnown"/> for that object.</summary>
    public static PermanentState? AsItLeft(this Permanent permanent) =>
        permanent.Memory?.LatestPermanent(permanent.InstanceId)?.Status;
}
