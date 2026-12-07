using Majik.Core.Cards;

namespace Majik.Core.Costs;

/// <summary>CR 608.2h — the permanent a cost sacrificed: the card and the object
/// of it that was sacrificed, so "the sacrificed creature's power" is that
/// object's however often the card has moved since.</summary>
public sealed record SacrificeRecord(Permanent Card, ObjectRef Object)
{
    /// <summary>The sacrificed object as it last existed.</summary>
    public IObjectView View => ObjectViews.Of(Card, Object);
}

/// <summary>A cost that sacrifices a permanent and says which.</summary>
public interface IRecordsSacrifice
{
    /// <summary>What the cost sacrificed the last time it was paid; null before
    /// that. An activation keeps its own copy
    /// (<see cref="Majik.Core.Abilities.ResolutionContext.CostSacrifice"/>).</summary>
    SacrificeRecord? Record { get; }
}
