using Majik.Core.Players;

namespace Majik.Bot;

/// <summary>
/// The one construction of the bot that plays a seat: the desktop client's
/// opponent, the full-game gate's two seats, and the server's bot seat all
/// build their bot here, so the gate plays the bot a player meets (#3849).
/// </summary>
public static class BotSeat
{
    /// <summary>The strategy a bot seat plays when none is chosen.</summary>
    public const string DefaultStrategy = "heuristic";

    /// <summary>
    /// The configuration of a bot seat playing <paramref name="deck"/>.
    /// <paramref name="strategy"/> is a <see cref="BotConfig.Strategy"/> name
    /// ("heuristic", "mcts").
    /// </summary>
    public static BotConfig ConfigFor(string deck, int seed, string strategy = DefaultStrategy) =>
        new(deck, RandomSeed: seed, Strategy: strategy);

    /// <summary>
    /// The seat that plays first (0 = Alice, 1 = Bob) when no one chose:
    /// the seed's coin flip (CR 103.1). The desktop client and the full-game
    /// gate both start a game with it, so a seed starts the same game in both.
    /// </summary>
    public static int FirstPlayerSlot(int seed) => new System.Random(seed).Next(2);

    /// <summary>The bot for <paramref name="player"/>'s seat.</summary>
    public static BotPlayerAgent Create(Player player, BotConfig config, Action<bool>? onThinking = null) =>
        new(player, config, onThinking);

    /// <summary>The bot for <paramref name="player"/>'s seat, playing <paramref name="deck"/>.</summary>
    public static BotPlayerAgent Create(Player player, string deck, int seed, string strategy = DefaultStrategy,
        Action<bool>? onThinking = null) =>
        Create(player, ConfigFor(deck, seed, strategy), onThinking);
}
