using Majik.Core.Api;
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
    /// ("heuristic", "mcts"). "mcts" is for two seats: at a table of more the
    /// seat plays "heuristic" and <see cref="BotPlayerAgent.StrategyRefusal"/>
    /// says so.
    /// </summary>
    public static BotConfig ConfigFor(string deck, int seed, string strategy = DefaultStrategy) =>
        new(deck, RandomSeed: seed, Strategy: strategy);

    /// <summary>
    /// The seat of a two-player game that plays first (0 = Alice, 1 = Bob)
    /// when no one chose: the seed's coin flip (CR 103.1), which is
    /// <see cref="GameFacade.FirstPlayerSlot"/> at two seats. A table of more
    /// asks the facade.
    /// </summary>
    public static int FirstPlayerSlot(int seed) => GameFacade.FirstPlayerSlot(seed, GameFacade.MinSeats);

    /// <summary>The bot for <paramref name="player"/>'s seat.</summary>
    public static BotPlayerAgent Create(Player player, BotConfig config, Action<bool>? onThinking = null) =>
        new(player, config, onThinking);

    /// <summary>The bot for <paramref name="player"/>'s seat, playing <paramref name="deck"/>.</summary>
    public static BotPlayerAgent Create(Player player, string deck, int seed, string strategy = DefaultStrategy,
        Action<bool>? onThinking = null) =>
        Create(player, ConfigFor(deck, seed, strategy), onThinking);
}
