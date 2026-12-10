using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.CardData;

/// <summary>The build that supplied an object's intrinsic rules text (Rule 707.2).
/// Its inputs are printed data. Each invocation binds fresh objects to the receiving game.</summary>
internal interface IPrintedCardBuild
{
    ICard Build(Player owner, GameServices services);
}
