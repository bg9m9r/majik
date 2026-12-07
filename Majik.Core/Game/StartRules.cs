namespace Majik.Core.Game;

/// <summary>
/// The rules of the start of a game that the Comprehensive Rules key on how
/// many players began it (CR 800.1): not on the format, and not on how many
/// are still in it. A game holds one (<see cref="Game.Start"/>), fixed when it
/// is built; the engine reads it there and nowhere counts players for these
/// rules.
/// </summary>
/// <param name="StartingPlayerSkipsFirstDraw">CR 103.8a — the player who plays
/// first skips the draw step of their first turn. CR 103.8c — in a multiplayer
/// game nobody does.</param>
/// <param name="FreeMulligans">CR 103.5c — how many of a player's first
/// mulligans put no card on the bottom of the library: one in a multiplayer
/// game, none with two players.</param>
public sealed record StartRules(bool StartingPlayerSkipsFirstDraw, int FreeMulligans)
{
    /// <summary>CR 103.8a, 103.5 — a game two players began.</summary>
    public static StartRules TwoPlayer { get; } = new(StartingPlayerSkipsFirstDraw: true, FreeMulligans: 0);

    /// <summary>CR 103.8c, 103.5c — a game more than two players began.</summary>
    public static StartRules Multiplayer { get; } = new(StartingPlayerSkipsFirstDraw: false, FreeMulligans: 1);

    /// <summary>The rules for a game <paramref name="playersAtStart"/> players
    /// begin (CR 800.1: a multiplayer game begins with more than two).</summary>
    public static StartRules For(int playersAtStart) => playersAtStart > 2 ? Multiplayer : TwoPlayer;
}
