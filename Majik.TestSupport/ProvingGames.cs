using Majik.Core.CardData;

namespace Majik.TestSupport;

/// <summary>
/// #4884 — a card with a definition is refused in a player's game until its
/// done record proves every printed line. A test project's games are where
/// cards are developed and proved, so a test project calls
/// <see cref="ByDefault"/> once as it loads (a module initializer): every game
/// it builds then plays unproved cards, the facade's as well as
/// <see cref="TestGame"/>'s. A test of the refusal itself builds a player's
/// game: <c>new GameOptions { UnprovedCardsArePlayable = false }</c>.
/// </summary>
public static class ProvingGames
{
    /// <summary>Makes the games this process builds play unproved cards unless their options say otherwise.</summary>
    public static void ByDefault() => CardRecords.ProvingGamesByDefault = true;
}
