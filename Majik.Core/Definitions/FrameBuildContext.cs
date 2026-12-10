using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Definitions;

/// <summary>What a frame is materialized onto: the card being built and the
/// build context (the owner, and the game's services when a game builds it).</summary>
public sealed class FrameBuildContext
{
    internal FrameBuildContext(ICard card, CardBuildContext build)
    {
        Card = card;
        Build = build;
    }

    public ICard Card { get; }

    public CardBuildContext Build { get; }

    public Player Owner => Build.Owner;
}
