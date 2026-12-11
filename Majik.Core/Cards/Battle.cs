using Majik.Core.Cards.Types;

namespace Majik.Core.Cards;

/// <summary>CR 310. A printed Battle has a permanent body.</summary>
public sealed class Battle : Permanent
{
    public Battle(string name, string manaCost, int printedDefense,
        IEnumerable<CardSupertype>? supertypes = null, IEnumerable<CardSubtype>? subtypes = null)
        : base(name, manaCost, [CardType.Battle], supertypes, subtypes)
    {
        StartingDefense = printedDefense;
    }

    private Battle(Battle source) : base(source) => StartingDefense = source.StartingDefense;

    internal int StartingDefense { get; }

    internal override Card CloneForSim() => new Battle(this);
}
