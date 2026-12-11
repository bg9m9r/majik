namespace Majik.Core.Definitions;

/// <summary>
/// Two meld cards and the card their backs make together (CR 712.4, 712.5). Three separate printed
/// cards: <paramref name="Result"/> is not a face of either front, has no mana cost, and is only what
/// the two become when they meld.
/// </summary>
/// <param name="Instructs">The front card whose ability melds the two.</param>
/// <param name="Partner">The front card that ability names.</param>
/// <param name="Result">The melded permanent's card.</param>
public sealed record MeldPair(string Instructs, string Partner, string Result) : IDefinitionData
{
    public bool Includes(string name) => name == Instructs || name == Partner || name == Result;
}
