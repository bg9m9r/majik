namespace Majik.Core.Abilities;

/// <summary>The object a trigger event named, with its zone-change count at
/// that moment: moved since, it is a new object (CR 400.7).</summary>
public sealed record TriggeringObject(Cards.Card Card, int ZoneChanges);
