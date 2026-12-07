namespace Majik.Core.Abilities;

/// <summary>The object a trigger event named: the card and the object of it that
/// was meant. Moved since, it is a new object (CR 400.7), and what was meant is
/// read from its last known information (CR 608.2h).</summary>
public sealed record TriggeringObject(Cards.Card Card, Cards.ObjectRef Object);
