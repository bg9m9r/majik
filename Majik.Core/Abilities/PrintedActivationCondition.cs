using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;

namespace Majik.Core.Abilities;

/// <summary>
/// The printed "Activate only …" clauses of an activated ability (CR 602.5b,
/// 602.5d) other than "as a sorcery", read into one test of the game. "You" is
/// the card's owner: a card outside the battlefield is activated by its owner
/// (CR 602.2).
/// </summary>
public sealed class PrintedActivationCondition
{
    private readonly ICard _card;
    private readonly IReadOnlyList<Func<GameContext, Player, bool>> _tests;

    private PrintedActivationCondition(ICard card, IReadOnlyList<Func<GameContext, Player, bool>> tests)
    {
        _card = card;
        _tests = tests;
    }

    public bool IsMet(GameContext game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (_card.Owner is not { } owner) return false;
        var you = game.AllPlayers.FirstOrDefault(p => p.Id == owner.Id) ?? owner;
        return _tests.All(test => test(game, you));
    }

    /// <summary>
    /// Read the clauses of "Activate only <paramref name="rider"/>.": false when
    /// a clause is not read. <paramref name="condition"/> is null when the only
    /// clauses are "as a sorcery" and "once each turn".
    /// </summary>
    public static bool TryRead(
        ICard card, string rider, out bool sorcerySpeed, out bool onceEachTurn, out PrintedActivationCondition? condition)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(rider);
        sorcerySpeed = false;
        onceEachTurn = false;
        condition = null;
        var tests = new List<Func<GameContext, Player, bool>>();
        foreach (var clause in rider.Split(" and only ", StringSplitOptions.TrimEntries))
        {
            if (clause == "as a sorcery") sorcerySpeed = true;
            else if (clause == "once each turn") onceEachTurn = true;
            else if (Clause(clause) is { } test) tests.Add(test);
            else return false;
        }
        if (tests.Count > 0) condition = new PrintedActivationCondition(card, tests);
        return true;
    }

    private static readonly Regex Controls = new(@"^if you control an? (?<noun>.+)$", RegexOptions.Compiled);
    private static readonly Regex ControlsMany = new(@"^if you control (?<n>\w+) or more (?<noun>.+)$", RegexOptions.Compiled);
    private static readonly Regex HandSize = new(@"^if you have (?<n>\w+) or fewer cards in hand$", RegexOptions.Compiled);
    private static readonly Regex Poisoned = new(@"^if an opponent has (?<n>\w+) or more poison counters$", RegexOptions.Compiled);
    private static readonly Regex CardTypes = new(@"^if there are (?<n>\w+) or more card types among cards in your graveyard$", RegexOptions.Compiled);
    private static readonly Regex PermanentCards = new(@"^if there are (?<n>\w+) or more permanent cards in your graveyard$", RegexOptions.Compiled);

    private static Func<GameContext, Player, bool>? Clause(string clause)
    {
        switch (clause)
        {
            case "during your turn":
                return static (game, you) => ReferenceEquals(game.ActivePlayer, you);
            case "during your upkeep":
                return static (game, you) => ReferenceEquals(game.ActivePlayer, you) && game.CurrentPhase == StepStateType.Upkeep;
            case "if an opponent lost life this turn":
                return static (game, you) => Opponents(game, you).Any(p => p.LifeLostThisTurn > 0);
            case "if an opponent was dealt damage this turn":
                return static (game, you) => Opponents(game, you).Any(p => p.WasDealtDamageThisTurn);
        }

        if (ControlsMany.Match(clause) is { Success: true } many
            && Number(many.Groups["n"].Value) is { } least && PermanentNoun.Parse(many.Groups["noun"].Value) is { } counted)
            return (_, you) => you.Zones.Battlefield.GetCards().Count(counted.Matches) >= least;
        // "a Vivien planeswalker": a planeswalker type is a subtype (CR 205.3j).
        if (Controls.Match(clause) is { Success: true } one && PermanentNoun.Parse(one.Groups["noun"].Value) is { } noun)
            return (_, you) => you.Zones.Battlefield.GetCards().Any(noun.Matches);
        if (HandSize.Match(clause) is { Success: true } hand && Number(hand.Groups["n"].Value) is { } most)
            return (_, you) => you.Zones.Hand.GetCards().Count() <= most;
        if (Poisoned.Match(clause) is { Success: true } poison && Number(poison.Groups["n"].Value) is { } counters)
            return (game, you) => Opponents(game, you).Any(p => p.PoisonCounters >= counters);
        if (CardTypes.Match(clause) is { Success: true } types && Number(types.Groups["n"].Value) is { } kinds)
            return (_, you) => TypesIn(you) >= kinds;
        if (PermanentCards.Match(clause) is { Success: true } cards && Number(cards.Groups["n"].Value) is { } permanents)
            return (_, you) => you.Zones.Graveyard.GetCards().Count(c => c is Permanent) >= permanents;
        return null;
    }

    private static IEnumerable<Player> Opponents(GameContext game, Player you) =>
        game.AllPlayers.Where(p => !ReferenceEquals(p, you) && !p.HasLost);

    // CR 205.2a — the card types among the cards in the graveyard.
    private static int TypesIn(Player you)
    {
        var cards = you.Zones.Graveyard.GetCards().ToList();
        return Enum.GetValues<CardType>().Count(type => cards.Any(c => CurrentTypes.HasType(c, type)));
    }

    private static int? Number(string word) => word switch
    {
        "one" => 1,
        "two" => 2,
        "three" => 3,
        "four" => 4,
        "five" => 5,
        "six" => 6,
        "seven" => 7,
        "eight" => 8,
        _ => int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null,
    };
}
