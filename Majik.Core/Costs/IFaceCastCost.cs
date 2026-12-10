using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;

namespace Majik.Core.Costs;

/// <summary>
/// A way to cast a card as a spell other than its printed one: the right
/// half of a split card or both halves fused (CR 709.3, 702.102), or an
/// adventurer card's adventure (CR 715.3). The chosen spell travels with the
/// cast: <see cref="SpellCastFlow"/> casts <see cref="Definition"/> in place of
/// the card's own definition, so no second prompt asks which spell it is.
/// </summary>
public interface IFaceCastCost : IAlternativeCost
{
    /// <summary>The name of the spell being cast ("Ice", "Petty Theft").</summary>
    string FaceName { get; }

    /// <summary>The spell's definition for <paramref name="caster"/>, or null
    /// when the engine has none (the cast is then refused).</summary>
    SpellDefinition? Definition(ICard card, Player caster, GameContext ctx);

    /// <summary>CR 709.3a / 709.4d / 715.3b — the characteristics the spell
    /// has on the stack, or null when unknown (it then keeps the card's).</summary>
    SpellFace? Face(ICard card);

    /// <summary>CR 117.1 / 307.1 — the spell's own timing: a sorcery is cast
    /// only in its caster's main phase with an empty stack.</summary>
    bool IsSorcerySpeed { get; }

    /// <summary>CR 117.1 — the timing check for <see cref="IsSorcerySpeed"/>.</summary>
    bool IsLegalInContext(Player activePlayer, StepStateType? currentPhase, bool stackIsEmpty, Player caster)
    {
        if (!IsSorcerySpeed) return true;
        if (!ReferenceEquals(caster, activePlayer)) return false;
        if (currentPhase is { } phase && !phase.IsMain()) return false;
        return stackIsEmpty;
    }

    /// <summary>An effect casts the face without paying its mana cost
    /// (CR 118.9a): the total starts from nothing, not the face's cost.</summary>
    bool WithoutPayingManaCost { get; }
}
