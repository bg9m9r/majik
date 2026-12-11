using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Events;

/// <summary>
/// CR 701.25a–d. Published once after a positive surveil commits its partition,
/// including when the library is empty. Triggers can inspect the cards seen and
/// their destinations after zone-change replacements.
/// </summary>
public class SurveilEvent : GameEvent
{
    /// <summary>The player who surveiled.</summary>
    public Player Player { get; }

    /// <summary>The instructed amount. A short library can yield fewer cards,
    /// and Enhanced Surveillance can let the player look at additional cards.</summary>
    public int N { get; }

    /// <summary>The cards seen, in their original top-first library order.</summary>
    public IReadOnlyList<ICard> Cards { get; }

    public SurveilEvent(Player player, int n, IReadOnlyList<ICard> cards)
        : base()
    {
        Player = player ?? throw new ArgumentNullException(nameof(player));
        N = n;
        Cards = cards ?? throw new ArgumentNullException(nameof(cards));
    }
}
