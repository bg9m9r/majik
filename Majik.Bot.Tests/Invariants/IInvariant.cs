using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Bot.Tests.Invariants;

/// <summary>Where in a game the invariants are checked.</summary>
[Flags]
public enum CheckPoint
{
    /// <summary>A player has priority (CR 117.1): after the state-based action
    /// pass and the waiting triggers (CR 117.5), so after every action and every
    /// resolution.</summary>
    Priority = 1,

    /// <summary>A step or phase has just ended (CR 500.2).</summary>
    StepEnd = 2,

    /// <summary>The game task has finished.</summary>
    GameEnd = 4,

    All = Priority | StepEnd | GameEnd,
}

/// <summary>
/// One rule that holds in every legal game state (#4465, structural review G7).
/// An invariant only reads the game: it never changes it. One instance serves
/// one game, so it may keep per-game state.
/// </summary>
public interface IInvariant
{
    /// <summary>The Comprehensive Rules number it checks.</summary>
    string Rule { get; }

    string Description { get; }

    CheckPoint When { get; }

    IEnumerable<Finding> Check(InvariantContext game);
}

/// <summary>A broken invariant, as the invariant sees it.</summary>
/// <param name="Kind">Stable across games: with the rule it is the allow-list key.</param>
/// <param name="Subject">The instance that broke it (a card id, a turn and
/// step): the same subject is counted once per game.</param>
/// <param name="Detail">What happened, for a person.</param>
public sealed record Finding(string Kind, string Subject, string Detail);

/// <summary>A finding in a game: where it first happened.</summary>
public sealed record InvariantViolation(string Rule, string Kind, int Turn, string Step, string Detail)
{
    public string Key => $"{Rule}|{Kind}";

    public override string ToString() => $"turn {Turn} {Step}: {Key} ({Detail})";
}

/// <summary>
/// A priority action a seat chose, with what the game did about it until the
/// next check point.
/// </summary>
public sealed class TakenAction
{
    public required Player Actor { get; init; }
    public required PriorityAction Action { get; init; }
    public required bool ByChaos { get; init; }

    /// <summary>The card cast or played, or the ability's source.</summary>
    public required ICard? Card { get; init; }

    public required ZoneType? ZoneBefore { get; init; }
    public required int Turn { get; init; }
    public required StepStateType? Step { get; init; }
    public required bool OwnTurn { get; init; }
    public required bool StackWasEmpty { get; init; }

    /// <summary>CR 305.2 — the land plays the actor was allowed this turn, and
    /// had used (the engine's counter), when it chose.</summary>
    public required int LandPlaysAllowed { get; init; }
    public required int LandPlaysCounted { get; init; }

    /// <summary>Why the engine said it reversed the action (CR 732.1).</summary>
    public List<string> Reversals { get; } = new();

    /// <summary>For a cast or activation: the state when it was chosen
    /// (<see cref="Majik.TestSupport.StateFingerprint"/>).</summary>
    public string? StateBefore { get; init; }

    /// <summary>What the engine said it could not take back (CR 732.1).</summary>
    public List<string> Kept { get; } = new();

    /// <summary>The engine announced the cast or activation.</summary>
    public bool Announced { get; set; }

    /// <summary>The card (or a face standing for it) moved to the battlefield.</summary>
    public bool EnteredBattlefield { get; set; }

    /// <summary>A spell was cast (not a land play or a special action).</summary>
    public bool SpellWasCast { get; set; }

    /// <summary>The action happened: announced, or its card is no longer where
    /// it was (a land play, suspend).</summary>
    public bool Happened => Action switch
    {
        PriorityAction.PlayLand => EnteredBattlefield,
        PriorityAction.CastSpell => Announced || (Card is not null && Card.Zone != ZoneBefore),
        _ => Announced,
    };

    /// <summary>CR 305.1 / 712.3 — the action played a land (a PlayLand, or the
    /// land face of a modal double-faced card chosen as a cast).</summary>
    public bool PlayedALand => Action switch
    {
        PriorityAction.PlayLand => EnteredBattlefield,
        PriorityAction.CastSpell => !SpellWasCast && EnteredBattlefield,
        _ => false,
    };
}

/// <summary>What an invariant may read at a check point.</summary>
public sealed class InvariantContext
{
    /// <summary>The game's own services.</summary>
    public required GameServices Services { get; init; }
    public required IReadOnlyList<Player> Players { get; init; }

    /// <summary>CR 903 — the game's Commander state; null reads as a game
    /// without commanders.</summary>
    public CommanderState? Commanders { get; init; }

    /// <summary>The cards each game started with (deck and sideboard), by
    /// instance id: CR 400.1 conservation.</summary>
    public required IReadOnlyDictionary<Guid, (string Name, Player Owner)> StartingCards { get; init; }

    public CheckPoint Point { get; set; }
    public int Turn { get; set; }

    /// <summary>The step being checked; at <see cref="CheckPoint.StepEnd"/> the
    /// one that ended. Null before the first step.</summary>
    public StepStateType? Step { get; set; }

    /// <summary>The game's stack; null until a priority window showed it.</summary>
    public Majik.Core.Stack.Stack? Stack { get; set; }

    /// <summary>The action taken since the last check point, if any.</summary>
    public TakenAction? CompletedAction { get; set; }

    /// <summary>At <see cref="CheckPoint.Priority"/>: the player the game is
    /// asking for a priority action. Null at the other check points.</summary>
    public Player? AskedForPriority { get; set; }

    /// <summary>The turns that began for a player who had left the game
    /// (CR 800.4k says none does): the player and the turn number.</summary>
    public List<(Player Player, int Turn)> TurnsBegunForAPlayerWhoHadLeft { get; } = new();

    /// <summary>The declarations reversed since the last check point, with the
    /// state when the player was asked and after the reversal
    /// (<see cref="Majik.TestSupport.StateFingerprint"/>).</summary>
    public List<(Player By, string Before, string After)> ReversedDeclarations { get; } = new();

    /// <summary>
    /// CR 800.4a — <paramref name="player"/> left a game that went on without
    /// them: two or more players were still in it. Everything they owned left
    /// the game then. False for a player still in the game, and for the last
    /// to leave, whose leaving ended it (CR 104.2a: nothing more happens).
    /// </summary>
    public bool LeftAGameThatWentOn(Player player)
    {
        if (!player.HasLost) return false;
        var departures = player.Game?.Departures;
        if (departures?.FirstOrDefault(d => ReferenceEquals(d.Player, player)) is not { } departure) return false;
        return Players.Count - departures.Count(d => d.Order <= departure.Order) >= 2;
    }

    /// <summary>The state as it is now, for comparing across an action.</summary>
    public string Fingerprint(Majik.Core.Stack.Stack? stack) =>
        Majik.TestSupport.StateFingerprint.Of(Players, stack, Services.Triggers.PendingCount);

    /// <summary>The zones a player has a card list for.</summary>
    public static readonly IReadOnlyList<ZoneType> Zones = new[]
    {
        ZoneType.Library, ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard,
        ZoneType.Exile, ZoneType.Stack, ZoneType.Command, ZoneType.Sideboard,
    };

    /// <summary>Every card of every zone of every player, with the zone list holding it.</summary>
    public IEnumerable<(Player Holder, ZoneType Zone, ICard Card)> CardsInZones()
    {
        foreach (var player in Players)
            foreach (var zone in Zones)
                foreach (var card in player.Zones.GetZone(zone).GetCards())
                    yield return (player, zone, card);
    }

    public IEnumerable<Permanent> Battlefield() =>
        Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>();

    public string Where => $"turn {Turn} {Step?.ToString() ?? "pre-game"}";
}
