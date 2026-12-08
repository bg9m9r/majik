using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// CR 601.2g-h — the question "how do you pay this?": the cost, what it is
/// for, and the engine's <see cref="Proposal"/>. The player answers with a
/// <see cref="PaymentAnswer"/>: the proposal, their own
/// <see cref="PaymentPlan"/>, or a cancel.
/// </summary>
public sealed class PaymentRequest
{
    private readonly Lazy<PaymentPlan?> _proposal;
    private readonly Lazy<ManaPaymentOptions> _options;

    /// <param name="cost">The cost to pay.</param>
    /// <param name="context">Who pays, in which game.</param>
    /// <param name="source">The card the payment is for: the spell, or the
    /// source of the ability; null when it has no card.</param>
    /// <param name="stackEntryId">The stack entry of the spell being cast,
    /// when it has one (display only).</param>
    public PaymentRequest(TotalCost cost, PaymentContext context, ICard? source, Guid? stackEntryId = null)
    {
        Cost = cost ?? throw new ArgumentNullException(nameof(cost));
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Source = source;
        StackEntryId = stackEntryId;
        _proposal = new Lazy<PaymentPlan?>(() => Payment.Propose(Cost, Context));
        _options = new Lazy<ManaPaymentOptions>(() =>
            Context.Search.OptionsFor(Context.Payer, Cost.Match, Cost.Spend, Context.Exclude, AutoPayAvailable));
    }

    public TotalCost Cost { get; }

    public PaymentContext Context { get; }

    public ICard? Source { get; }

    public Guid? StackEntryId { get; }

    /// <summary>The mana to pay (<see cref="TotalCost.ManaToPay"/>).</summary>
    public ManaCost Mana => Cost.ManaToPay;

    /// <summary>The plan the engine would pay with (<see cref="Payment.Propose"/>);
    /// null when it will not choose (only a source that is sacrificed can
    /// pay, #3683), and the player makes their own.</summary>
    public PaymentPlan? Proposal => _proposal.Value;

    /// <summary>The engine has a proposal: <see cref="PaymentAnswer.Proposed"/>
    /// pays.</summary>
    public bool AutoPayAvailable => Proposal is not null;

    /// <summary>What the prompt offers: the sources the player may name and
    /// why there is no proposal (#3916).</summary>
    public ManaPaymentOptions Options => _options.Value;

    /// <summary>Every mana ability the payer could activate for this cost
    /// (<see cref="Payment.Offers"/>). Built when asked for: only a seat that
    /// shows the prompt does.</summary>
    public IReadOnlyList<ManaAbilityOffer> Abilities => _abilities ??= Payment.Offers(Cost, Context);

    private IReadOnlyList<ManaAbilityOffer>? _abilities;

    /// <summary>The plan that activates <paramref name="activations"/> and
    /// leaves the units to the engine (<see cref="Payment.PlanWith"/>).</summary>
    public PaymentPlan PlanWith(IReadOnlyList<ManaAbilityUse> activations, IReadOnlyList<ManaColor>? phyrexianLife = null) =>
        Payment.PlanWith(Cost, Context, activations, phyrexianLife);

    /// <summary>
    /// When nothing the payer has can pay, <see cref="PaymentAnswer.Proposed"/>
    /// is still accepted: the payment then fails and what it was for is
    /// reversed (CR 732.1). A cast asks this way; other costs refuse the
    /// answer with the reason.
    /// </summary>
    public bool UnpayableGoesToPayment { get; init; }

    /// <summary>
    /// Why <paramref name="answer"/> cannot be taken, or null when it can
    /// (CR 601.2g, 106.4). A seat that validates its answers keeps the prompt
    /// open with the reason.
    /// </summary>
    public ManaPaymentProblem? Check(PaymentAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.IsCancelled) return null;
        if (answer.Plan is { } plan) return Payment.Validate(Cost, plan, Context).Problem;
        return EmptyAnswerPays ? null : Options.AutoPayUnavailable;
    }

    /// <summary>
    /// <paramref name="answer"/> where <see cref="Check"/> takes it; otherwise
    /// backing out (CR 601.2, 732.1; a cost asked for while resolving is then
    /// not paid, CR 118.3). What a seat that is a program answers with: a
    /// payment that cannot pay is an answer the decision does not allow
    /// (#4610).
    /// </summary>
    public PaymentAnswer OrBackOut(PaymentAnswer answer) =>
        Check(answer) is null ? answer : PaymentAnswer.Cancelled;

    /// <summary>
    /// <see cref="Check"/> for an answer that names only its sources (an
    /// older client's): the reason says which source cannot help or that
    /// more are needed.
    /// </summary>
    /// <param name="phyrexianLife">The colours of the Phyrexian symbols paid
    /// with life; null: none named, so mana pays each (a person's life is
    /// never spent unnamed, #3885).</param>
    public ManaPaymentProblem? CheckSources(IReadOnlyList<ICard> sources, IReadOnlyList<ManaColor>? phyrexianLife = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return ActivationMana.RefusalFor(Context.Payer, Cost.Match,
            new SourceChoice(sources) { PhyrexianLife = phyrexianLife }, Context.Exclude, Cost.Spend, Context.Search,
            EmptyAnswerPays, Cost.What);
    }

    /// <summary>The plan <paramref name="sources"/> stand for
    /// (<see cref="Payment.PlanFrom"/>).</summary>
    public PaymentPlan PlanFrom(IReadOnlyList<ICard> sources, IReadOnlyList<ManaColor>? phyrexianLife = null) =>
        Payment.PlanFrom(Cost, Context, sources, phyrexianLife);

    /// <summary>The answer that pays with <paramref name="sources"/>
    /// (<see cref="PlanFrom"/>).</summary>
    public PaymentAnswer AnswerFrom(IReadOnlyList<ICard> sources, IReadOnlyList<ManaColor>? phyrexianLife = null) =>
        PaymentAnswer.Of(PlanFrom(sources, phyrexianLife));

    private bool EmptyAnswerPays =>
        AutoPayAvailable
        || (UnpayableGoesToPayment && (Cost.ManaToPay.PhyrexianPips.Count > 0 || !Payment.IsPayable(Cost, Context)));
}

/// <summary>
/// The answer to a <see cref="PaymentRequest"/>.
/// </summary>
public sealed record PaymentAnswer
{
    private PaymentAnswer(PaymentPlan? plan, bool cancelled)
    {
        Plan = plan;
        IsCancelled = cancelled;
    }

    /// <summary>Pay as the engine proposes (<see cref="PaymentRequest.Proposal"/>).</summary>
    public static PaymentAnswer Proposed { get; } = new(null, false);

    /// <summary>CR 601.2 / 732.1 — the player backs out of what the payment
    /// is for: nothing is paid and it is reversed.</summary>
    public static PaymentAnswer Cancelled { get; } = new(null, true);

    /// <summary>Pay with <paramref name="plan"/>.</summary>
    public static PaymentAnswer Of(PaymentPlan plan) => new(plan ?? throw new ArgumentNullException(nameof(plan)), false);

    /// <summary>The player's own plan; null: the proposal, or a cancel.</summary>
    public PaymentPlan? Plan { get; }

    public bool IsCancelled { get; }

    /// <summary>The answer returns the engine's proposal.</summary>
    public bool IsProposed => !IsCancelled && Plan is null;
}
