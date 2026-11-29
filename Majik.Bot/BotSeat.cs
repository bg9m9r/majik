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
    public static BotConfig ConfigFor(string deck, int seed, string strategy = DefaultStrategy, int? simCombatBudgetMs = null) =>
        new(deck, RandomSeed: seed, Strategy: strategy, SimCombatBudgetMs: simCombatBudgetMs);

    /// <summary>The bot for <paramref name="player"/>'s seat.</summary>
    public static BotPlayerAgent Create(Player player, BotConfig config, Action<bool>? onThinking = null) =>
        new(player, config, onThinking);

    /// <summary>The bot for <paramref name="player"/>'s seat, playing <paramref name="deck"/>.</summary>
    public static BotPlayerAgent Create(Player player, string deck, int seed, string strategy = DefaultStrategy,
        int? simCombatBudgetMs = null, Action<bool>? onThinking = null) =>
        Create(player, ConfigFor(deck, seed, strategy, simCombatBudgetMs), onThinking);
}
