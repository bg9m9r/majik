using Majik.Core.Cards;

namespace Majik.Core.Players.Agents;

/// <summary>
/// What a mana payment prompt pays for (CR 601.2g-h). Display data only.
/// </summary>
/// <param name="Source">The spell's card.</param>
/// <param name="StackEntryId">The id the spell has on the stack once cast
/// (its CR 601.2a being-cast entry and the pushed spell share it). The cast
/// dispatchers ask for mana before the card moves to the stack, so the entry
/// is not in a snapshot taken while this prompt is open.</param>
/// <param name="AutoPayAvailable">Whether answering with no sources ("auto-pay")
/// would pay the cost: the floating pool covers it, or untapped sources can be
/// auto-selected (ManaPaymentResolver.TryAutoSelectSources).</param>
public sealed record ManaPaymentSubject(ICard Source, Guid? StackEntryId, bool AutoPayAvailable)
{
    /// <summary>
    /// Why an answer cannot pay, or null when it can (an empty answer is
    /// auto-pay; refused with the reason auto-pay is unavailable when it is). A seat that validates its own answers (a remote player)
    /// refuses such an answer with this reason and keeps the prompt open.
    /// Null: the engine checks the payment itself.
    /// </summary>
    public Func<ManaPayment, Majik.Core.Costs.ManaPaymentProblem?>? Refusal { get; init; }

    /// <summary>
    /// <paramref name="answer"/> where it can pay; otherwise backing out
    /// (<see cref="ManaPayment.Cancelled"/>, CR 601.2, 732.1; a cost asked for
    /// while resolving is then not paid, CR 118.3). What a seat that is a
    /// program answers with: a payment that cannot pay is an answer the
    /// decision does not allow (#4610), where a bot used to give it and have
    /// the cast reversed.
    /// </summary>
    public ManaPayment OrBackOut(ManaPayment answer) =>
        Refusal?.Invoke(answer) is null ? answer : ManaPayment.Cancelled;

    /// <summary>
    /// #3916 — the sources the player may name and, when auto-pay is
    /// unavailable, why. Built on demand by a seat that shows the prompt (a
    /// remote player); a bot never calls it. Null: not offered.
    /// </summary>
    public Func<Majik.Core.Costs.ManaPaymentOptions>? Options { get; init; }

    /// <summary>
    /// CR 106.4 / 106.6 / 601.2g — the spend context the engine pays this cost
    /// with: the spell being cast, the ability whose cost it is, or none (a
    /// cost that is neither). Mana it may not spend (Cavern of Souls' coloured
    /// mana for a sorcery) does not pay the cost, so a seat that answers for
    /// itself (a bot) decides under it. Null: not stated (the seat derives one).
    /// </summary>
    public Majik.Core.Mana.ManaSpendContext? Spend { get; init; }
}