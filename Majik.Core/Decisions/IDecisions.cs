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

/// <summary>A seat that can keep a correction pending until it receives a legal edit.</summary>
public interface ICorrectionDecider
{
    /// <summary>Receives the reason before the channel asks the same decision again.</summary>
    void NotifyRefusal(RefusedAnswer refusal);

    /// <summary>Wait for a legal submission, or signal that the seat closed.</summary>
    Task<TAnswer> Correct<TAnswer>(DecisionCorrection<TAnswer> correction, CancellationToken ct);
}

/// <summary>A correction keeps the original question and sequence. A proposal is supplied only
/// when it passes the original decision's judge.</summary>
public sealed record DecisionCorrection<TAnswer>(
    int Sequence, Decision<TAnswer> Decision, string Reason, DecisionProposal<TAnswer>? Proposal)
{
    /// <summary>Check an edit before completing the pending answer.</summary>
    public DecisionCheck Check(TAnswer answer) => Decision.Check(Decision.Read(answer));
}

public readonly record struct DecisionProposal<TAnswer>(TAnswer Answer);

/// <summary>The answering seat permanently closed while the correction was pending.</summary>
public sealed class CorrectionSeatClosedException : InvalidOperationException
{
    public CorrectionSeatClosedException() : base("The answering seat closed during the correction.") { }
}

/// <summary>The answering seat cannot present a pending correction for this decision.</summary>
public sealed class UnsupportedCorrectionException(Decision decision)
    : InvalidOperationException($"The answering seat does not support corrections for {decision.Context.Reason}.");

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
    /// <summary>The asked player's decider answered, and the answer is one the decision allows.</summary>
    Decider,

    /// <summary>The decider had no answer for this kind of decision; the fallback was taken.</summary>
    FallbackNotUnderstood,

    /// <summary>Nobody answers for the asked player in this game; the fallback was taken.</summary>
    FallbackNoDecider,

    /// <summary>The decider gave no answer in the time its seat is allowed
    /// (<see cref="SeatPolicy.Timeout"/>); the fallback was taken.</summary>
    FallbackTimedOut,

    /// <summary>The decider's answer was one the decision does not allow
    /// (<see cref="Decision{TAnswer}.Check"/>) and its seat is not asked again
    /// (<see cref="SeatPolicy"/>); the fallback was taken.</summary>
    FallbackIllegalAnswer,

    /// <summary>A seat permanently closed and the legal close answer was taken.</summary>
    FallbackSeatClosed,
}

/// <summary>
/// What answers for a seat. It decides what an answer the decision does not
/// allow is (<see cref="DecisionPolicy"/>), and nothing else: the engine asks
/// every kind of seat the same way.
/// </summary>
public enum SeatKind
{
    /// <summary>A program of this engine's: a bot, a script. It is given what
    /// may be chosen, so an illegal answer is its defect.</summary>
    Bot,

    /// <summary>A person, or anything else that answers from outside the
    /// engine: its answers are not trusted, and an illegal one is a protocol
    /// error of that seat.</summary>
    Remote,
}

/// <summary>What the channel does with an answer the decision does not allow.</summary>
public enum IllegalAnswerResponse
{
    /// <summary>The answer is a defect: it is reported as a contained engine
    /// fault (<see cref="Game.EngineDiagnostics"/>, which test harnesses fail
    /// on and hosts log) and the decision's fallback is taken, so the game
    /// goes on by the rules.</summary>
    ReportAndTakeFallback,

    /// <summary>The answer is refused and the same decision is put to the seat
    /// again. At the limit the seat must explicitly answer a correction.</summary>
    RefuseAndAskAgain,
}

/// <summary>How the channel treats the answers of one kind of seat.</summary>
/// <param name="OnIllegal">What an answer the decision does not allow leads to.</param>
/// <param name="MaxRefusals">With <see cref="IllegalAnswerResponse.RefuseAndAskAgain"/>,
/// how often one decision is asked again before its correction limit.</param>
/// <param name="Timeout">How long the seat has for one answer before the
/// decision's fallback is taken and recorded
/// (<see cref="AnswerOrigin.FallbackTimedOut"/>); null waits as long as it takes.</param>
public sealed record SeatPolicy(IllegalAnswerResponse OnIllegal, int MaxRefusals = 0, TimeSpan? Timeout = null)
{
    internal bool RequiresCorrection => OnIllegal == IllegalAnswerResponse.RefuseAndAskAgain;
}

/// <summary>
/// The one policy for an answer that is missing or not allowed, by kind of
/// seat (<see cref="DecisionChannel.Policy"/>). No other code decides it.
/// <list type="bullet">
/// <item>No answer (nobody seated, a decision the seat does not understand, a
/// timeout): the decision's <see cref="Decision{TAnswer}.Fallback"/>, recorded
/// with its <see cref="AnswerOrigin"/> and counted
/// (<see cref="DecisionChannel.FallbacksTaken"/>).</item>
/// <item>An illegal answer of a <see cref="SeatKind.Bot"/>: a defect, reported
/// as a contained engine fault and replaced by the fallback.</item>
/// <item>An illegal answer of a <see cref="SeatKind.Remote"/> seat: a protocol
/// error, refused and asked again.</item>
/// </list>
/// </summary>
public sealed record DecisionPolicy(SeatPolicy Bot, SeatPolicy Remote)
{
    /// <summary>The policy of every game unless its host sets another.</summary>
    public static DecisionPolicy Default { get; } = new(
        Bot: new SeatPolicy(IllegalAnswerResponse.ReportAndTakeFallback),
        Remote: new SeatPolicy(IllegalAnswerResponse.RefuseAndAskAgain, MaxRefusals: 8));

    public SeatPolicy For(SeatKind kind) => kind == SeatKind.Remote ? Remote : Bot;
}

/// <summary>An answer the channel refused: what was asked, what was answered and why it is not allowed.</summary>
/// <param name="Sequence">The decision's place in the game (<see cref="DecisionLogEntry.Sequence"/>).</param>
/// <param name="Seat">The kind of seat that gave the answer.</param>
public sealed record RefusedAnswer(int Sequence, Decision Decision, object? Answer, DecisionCheck Check, SeatKind Seat)
{
    internal string Notice => $"That answer is not allowed: {Check.Problem!.TrimEnd('.')}.";

    public string Describe() =>
        $"{Sequence}: {DecisionText.Of(Decision)} -> {DecisionText.Value(Answer)} refused ({Seat}): {Check.Problem}";

    public override string ToString() => Describe();
}

/// <summary>A <see cref="SeatKind.Bot"/> seat answered a decision with something the decision does not allow.</summary>
public sealed class IllegalAnswerException(RefusedAnswer refused)
    : InvalidOperationException($"Illegal answer {refused.Describe()}")
{
    public RefusedAnswer Refused { get; } = refused;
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
