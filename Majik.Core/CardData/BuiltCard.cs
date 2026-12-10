using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.CardData;

/// <summary>
/// Definition building: the class a card was built as (#4593).
///
/// <para>A factory or a binder works on a card that is not in a game yet: it
/// has no controller, no zone and no continuous effect applies to it (CR 613),
/// so its types are the ones it was built with. The builder picks one class per
/// card from its printed type line (<see cref="DeckCardShellBuilder"/>: a
/// Creature for "Land Creature", a Land for "Artifact Land"), and a binder that
/// wires class-specific behaviour (a land's mana abilities, a planeswalker's
/// loyalty abilities, a creature's keyword triggers) asks which one.</para>
///
/// <para>This is the only place that question is asked. It is not a rules
/// question: whether an object in a game is a creature or a land right now is
/// <see cref="CurrentTypes"/> or <see cref="Permanent.IsEffectivelyCreature"/>
/// (CR 205.1b, 613.1d), never the class. Do not call this from an effect, a
/// cost, a target filter or anything else that runs during a game.</para>
/// </summary>
internal static class BuiltCard
{
    /// <summary>The card as the <see cref="Creature"/> it was built as, or null.</summary>
    public static Creature? AsCreature(ICard? card) => card as Creature;

    /// <summary>The card as the <see cref="Land"/> it was built as, or null.</summary>
    public static Land? AsLand(ICard? card) => card as Land;

    /// <summary>The card as the <see cref="Planeswalker"/> it was built as, or null.</summary>
    public static Planeswalker? AsPlaneswalker(ICard? card) => card as Planeswalker;

    /// <summary>The card type the card's class stands for: the primary type
    /// the builder chose, which the printed characteristics never remove.</summary>
    public static CardType? ClassType(ICard card) => card switch
    {
        Creature => CardType.Creature,
        Land => CardType.Land,
        Planeswalker => CardType.Planeswalker,
        Instant => CardType.Instant,
        Sorcery => CardType.Sorcery,
        Artifact => CardType.Artifact,
        Enchantment => CardType.Enchantment,
        _ => null,
    };
}
