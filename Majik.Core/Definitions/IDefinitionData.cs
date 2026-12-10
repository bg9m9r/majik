namespace Majik.Core.Definitions;

/// <summary>
/// Marks the immutable data of a card definition: one instance for each card, shared by every
/// game and by every simulated copy of one (a copy of a game shares it; it is not copied).
/// Every instance member of such a type is init-only and holds no game object: no card, player,
/// zone, service or delegate (<c>DefinitionDataTests</c> checks every type that carries it).
/// </summary>
public interface IDefinitionData
{
}
