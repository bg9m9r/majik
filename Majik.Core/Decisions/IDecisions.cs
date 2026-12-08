using Majik.Core.Players;

namespace Majik.Core.Decisions;

/// <summary>
/// The one way to ask a player a question. A game has one
/// (<see cref="Game.GameServices.Decisions"/>): it finds who answers for the
/// asked player, and every question and its answer passes through it.
/// </summary>
public interface IDecisions
{
    /// <summary>
    /// Put <paramref name="decision"/> to the player it is
    /// <see cref="Decision.For"/> and return their answer. The player is part
    /// of the decision: there is no asking without saying whom.
    /// </summary>
    Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default);

    /// <summary>Whether somebody answers for <paramref name="player"/> in this game.</summary>
    bool IsSeated(Player player);
}

/// <summary>
/// What answers a player's decisions: a bot, a person's seat, a remote seat.
/// One method. It is not given defaults to fall back on: a decider that has
/// no answer for a kind of decision says so
/// (<see cref="UnansweredDecisionException"/>), and the channel takes the
/// decision's <see cref="Decision{TAnswer}.Fallback"/> and records that it did.
/// </summary>
public interface IDecider
{
    Task<TAnswer> Decide<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default);
}

/// <summary>Thrown by an <see cref="IDecider"/> that has no answer for a decision.</summary>
public sealed class UnansweredDecisionException(Decision decision, string? why = null)
    : InvalidOperationException(
        $"No answer for {decision.GetType().Name} ({decision.Context.Reason})" + (why is null ? "." : $": {why}"))
{
    public Decision Decision { get; } = decision;
}

/// <summary>How a decision came by its answer.</summary>
public enum AnswerOrigin
{
    /// <summary>The asked player's decider answered.</summary>
    Decider,

    /// <summary>The decider had no answer for this kind of decision; the fallback was taken.</summary>
    FallbackNotUnderstood,

    /// <summary>Nobody answers for the asked player in this game; the fallback was taken.</summary>
    FallbackNoDecider,
}

/// <summary>
/// One entry of a game's decision log: the decision and its answer. The whole
/// entry of a replay log: nothing is written per kind of question.
/// </summary>
/// <param name="Sequence">The entry's place in the game, from 0.</param>
/// <param name="Decision">What was asked, of whom.</param>
/// <param name="Answer">What was answered.</param>
/// <param name="Origin">Whether the player's decider answered or the fallback was taken.</param>
public sealed record DecisionLogEntry(int Sequence, Decision Decision, object? Answer, AnswerOrigin Origin)
{
    /// <summary>
    /// The entry as text that is the same for the same game: players by seat,
    /// cards by name and object id (which a seeded game mints in order).
    /// </summary>
    public string Describe() =>
        $"{Sequence}: {DecisionText.Of(Decision)} -> {DecisionText.Value(Answer)}"
        + (Origin == AnswerOrigin.Decider ? "" : $" ({Origin})");

    public override string ToString() => Describe();
}
