using System.Collections;
using System.Globalization;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Decisions;

/// <summary>
/// A game's decisions, each with its answer, in the order they were answered:
/// the log a replay is checked against. A watcher of one game
/// (<see cref="GameOptions.Observers"/>); a simulated copy of the game has no
/// watchers, so a bot's search writes nothing here.
/// </summary>
public sealed class DecisionLog : IGameObserver
{
    private readonly List<DecisionLogEntry> _entries = new();

    /// <summary>The entries so far.</summary>
    public IReadOnlyList<DecisionLogEntry> Entries
    {
        get
        {
            lock (_entries) return _entries.ToArray();
        }
    }

    /// <summary>Each entry as text (<see cref="DecisionLogEntry.Describe"/>): equal for two runs of the same game.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_entries) return _entries.Select(entry => entry.Describe()).ToArray();
        }
    }

    public void Attach(Game.Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        game.Services.Decisions.Decided += Record;
    }

    private void Record(DecisionLogEntry entry)
    {
        lock (_entries) _entries.Add(entry);
    }
}

/// <summary>
/// A decision or an answer as text, by what it is made of (a card, a player, a
/// list, a number), never by which question it belongs to: a new kind of
/// decision needs nothing added here.
/// </summary>
internal static class DecisionText
{
    public static string Of(Decision decision)
    {
        var cx = decision.Context;
        var name = decision.GetType().Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0) name = $"{name[..tick]}<{decision.GetType().GetGenericArguments()[0].Name}>";
        var prompt = string.IsNullOrEmpty(cx.Prompt) ? "" : $" \"{cx.Prompt}\"";
        return $"{Player(decision.For)} {name} ({cx.Reason}){prompt}";
    }

    public static string Value(object? value) => value switch
    {
        null => "none",
        string text => $"\"{text}\"",
        bool yes => yes ? "yes" : "no",
        Player player => Player(player),
        ICard card => Card(card),
        Spells.ISpell spell => $"spell {Card(spell.Card)}",
        PriorityAction action => Action(action),
        Payments.PaymentAnswer payment => payment.IsCancelled ? "cancel"
            : payment.Plan is { } plan ? Plan(plan)
            : "pay as proposed",
        Payments.PaymentPlan plan => Plan(plan),
        CombatPlan plan => "attack " + List(plan.Attackers.Select(a =>
            $"{Value(a.Attacker)} at {Value(a.DefendingPlayerOrPlaneswalker)}")),
        BlockPlan plan => "block " + List(plan.Blockers.Select(b => $"{Value(b.Blocker)} on {Value(b.Attacker)}")),
        Separation separation => $"keep {Value(separation.Kept)} rest {Value(separation.Rest)}",
        Enum constant => constant.ToString(),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable items => List(items.Cast<object?>().Select(Value)),
        _ => Other(value),
    };

    private static string List(IEnumerable<string> items) => "[" + string.Join(", ", items) + "]";

    /// <summary>A player by seat, which a rebuilt game has the same; by name outside a game.</summary>
    private static string Player(Player player)
    {
        if (player is null) return "nobody";
        var seats = player.Game?.Players;
        if (seats is not null)
        {
            for (var seat = 0; seat < seats.Count; seat++)
            {
                if (ReferenceEquals(seats[seat], player)) return $"seat {seat}";
            }
        }
        return player.Name;
    }

    /// <summary>CR 601.2g-h — a plan: each ability by its source and index,
    /// each unit spent with the symbol it pays, the symbols paid with life.</summary>
    private static string Plan(Payments.PaymentPlan plan) =>
        "pay with " + List(plan.Activations.Select(a => $"#{a.Source.CardId.ToString("N")[..8]}/{a.Ability}"))
        + (plan.Assignments.Length > 0
            ? " spending " + List(plan.Assignments.Select(a => $"{Payments.CostSymbol.Of(a.Unit.Color)} for {a.Pays}"))
            : "")
        + (plan.LifePips is { Count: > 0 } life ? $" and life for {Value(life)}" : "");

    private static string Card(ICard card) => $"{card.Name}#{card.InstanceId.ToString("N")[..8]}";

    private static string Action(PriorityAction action) => action switch
    {
        PriorityAction.PassAction => "pass",
        PriorityAction.CastSpell cast =>
            $"cast {Card(cast.Card)}"
            + (cast.Targets is { Count: > 0 } targets ? $" at {Value(targets)}" : "")
            + (cast.AlternativeCost is { } alternative ? $" for {alternative.GetType().Name}" : "")
            + (cast.AdditionalCosts is { Count: > 0 } additional ? $" with {additional.Count} additional costs" : "")
            + (cast.MdfcBackFace is true ? " back face" : "")
            + Hold(cast.HoldPriority),
        PriorityAction.PlayLand land => $"play {Card(land.Land)}" + Hold(land.HoldPriority),
        PriorityAction.ActivateAbility activate =>
            $"activate {Other(activate.Ability)}"
            + (activate.Targets is { Count: > 0 } targets ? $" at {Value(targets)}" : "")
            + Hold(activate.HoldPriority),
        PriorityAction.ActivateLoyaltyAbility loyalty =>
            $"activate {loyalty.Ability.Description} of {Value(loyalty.Ability.Source)}"
            + (loyalty.Targets is { Count: > 0 } targets ? $" at {Value(targets)}" : "")
            + Hold(loyalty.HoldPriority),
        PriorityAction.ActivateManaAbility mana => $"tap {Value(mana.Source)} for mana",
        _ => action.GetType().Name,
    };

    private static string Hold(bool holds) => holds ? " holding priority" : "";

    /// <summary>Anything else by its kind, and by its source where it has one (an ability).</summary>
    private static string Other(object value) => value switch
    {
        Abilities.ITriggeredAbility triggered => $"{value.GetType().Name} of {Value(triggered.Source)}",
        Abilities.IActivatedAbility activated => $"{value.GetType().Name} of {Value(activated.Source)}",
        Abilities.IManaAbility mana => $"{value.GetType().Name} of {Value(mana.Source)}",
        _ => value.GetType().Name,
    };
}
