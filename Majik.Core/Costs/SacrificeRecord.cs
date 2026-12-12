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
