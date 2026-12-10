using Majik.Core.Cards;
using Majik.Core.Game;

namespace Majik.Core.Players.Agents;

/// <summary>
/// PLAN 01 (Slice C) — the kind of declarative choice a
/// <see cref="ChoiceRequest"/> represents. The single
/// <see cref="IPlayerAgent.ChooseAsync"/> sink switches on this to surface
/// the right UI / bot policy. Extend as new declarative choices are folded
/// in (the per-prompt bespoke methods remain as shims for now — Slice G
/// deletes them once every caller routes through <see cref="ChooseAsync"/>).
/// </summary>
public enum ChoiceKind
{
    /// <summary>Optional "may" gate — pick 0 or 1 "yes" sentinel (CR 117.x / 605.1).</summary>
    YesNo,

    /// <summary>Pick exactly one candidate (or decline when optional).</summary>
    PickOne,

    /// <summary>Pick N (Min..Max) candidates.</summary>
    PickN,

    /// <summary>
    /// Pick exactly N candidates AND their order in a single joint decision
    /// (CR 701.x library-top reorder — Brainstorm's "put two cards from your
    /// hand on top of your library in any order"). The agent returns an
    /// ORDERED list of N candidates; result[0] is the first element of the
    /// chosen order (for a put-on-top effect, the card that ends up on top).
    /// Distinct from <see cref="PickN"/> (unordered N-of) and <see cref="Order"/>
    /// (order ALL candidates, no sub-selection).
    /// </summary>
    OrderedPickN,

    /// <summary>Order the candidates (e.g. trigger ordering, CR 603.3b).</summary>
    Order,

    /// <summary>CR 701.20 — Scry partition (top-order vs. bottom).</summary>
    ScryPartition,

    /// <summary>CR 701.42 — Surveil partition (top-order vs. graveyard).</summary>
    SurveilPartition,

    /// <summary>
    /// CR 800.4-style "separate [objects] into two piles" partition (Liliana
    /// of the Veil's −6, Fact or Fiction, Fade Away — the pile-split family).
    /// The partitioning player selects the SUBSET of candidates that forms the
    /// FIRST pile; every remaining candidate forms the second pile. Modeled as
    /// a sub-selection (Min 0 .. Max all) — the empty pick is legal (one pile
    /// is empty, the other holds everything, CR 700.6 — a pile may be empty).
    /// The companion pile choice (the OTHER player picking which pile) flows
    /// through a separate <see cref="PickOne"/> over the two pile sentinels.
    /// </summary>
    SplitIntoPiles,
}

/// <summary>
/// PLAN 01 (Slice C) — declarative description of a non-targeting player
/// choice, mirroring <see cref="TargetRequest"/>. Replaces the ~20 bespoke
/// <c>IPlayerAgent.ChooseXxxAsync</c> prompt methods with one shape consumed
/// by the single <see cref="IPlayerAgent.ChooseAsync"/> sink.
///
/// <para>
/// <see cref="Candidates"/> is the static candidate pool snapshotted at
/// construction. For candidates that must be enumerated against live state at
/// prompt time, supply a <see cref="CandidateGatherer"/> instead — the agent
/// pipeline invokes it with the live <see cref="GameContext"/> and merges the
/// result into <see cref="Candidates"/> (same contract as
/// <see cref="TargetRequest.CandidateGatherer"/>).
/// </para>
/// </summary>
public sealed record ChoiceRequest(
    ChoiceKind Kind,
    string Description,
    int Min,
    int Max,
    IReadOnlyList<object> Candidates,
    BotIntent Intent = BotIntent.None,
    bool Optional = false,
    Func<GameContext, IReadOnlyList<object>>? CandidateGatherer = null,
    ReflexiveTrade? Trade = null,
    PickForAnother? ForAnother = null)
{
    // ForAnother: a pick made for another player (#3880, CR 113.3), so a bot
    // picks against them (PickForAnotherPlayer.TryChoose). Null elsewhere.

    // Trade: on a reflexive "you may" (CR 603.12), what saying yes gives up and
    // what the trigger would target, for a bot to weigh
    // (SacrificeTradePolicy). Not shown to a person; null elsewhere.

    /// <summary>
    /// The player making the choice, for a decision-maker whose answer depends
    /// on whose objects the candidates are (proliferate, CR 701.34:
    /// <see cref="ProliferatePolicy"/>). Not shown to a person; null where the
    /// request does not need it.
    /// </summary>
    public Majik.Core.Players.Player? Chooser { get; init; }

    /// <summary>
    /// The choice is made while announcing an activation, before anything is
    /// paid (a cost's choice: the card to discard, CR 602.2b), so the player
    /// may back out (CR 732.1): a person's prompt offers
    /// <c>CancelCastCommand</c>, and cancelling throws
    /// <see cref="CastCancelledException"/>, which the dispatcher treats as an
    /// activation that never happened.
    /// </summary>
    public bool Cancellable { get; init; }

    /// <summary>Rule 704.5j. Pairwise conflicts frozen when this legend choice was offered.</summary>
    public Rules.Sba.Checks.LegendConflictOffer? Legends { get; init; }

    /// <summary>
    /// What the permanents picked for a tap cost must add up to (crew's total
    /// power, "tap two"). A person's answer that does not pay is refused with
    /// the prompt left open; a bot reads it (<see cref="TapCostPolicy"/>).
    /// Null for every other choice.
    /// </summary>
    public Majik.Core.Costs.TapRequirement? Tap { get; init; }

    /// <summary>
    /// What a bot reads when the choice is what pays part of a spell's total
    /// cost (delve, improvise, convoke:
    /// <see cref="Majik.Core.Costs.TotalCostPayments"/>): how many of the
    /// candidates, in their order, its mana needs and how many cost it
    /// nothing (<see cref="TotalCostPaymentPolicy"/>). Not shown to a person;
    /// null for every other choice.
    /// </summary>
    public Majik.Core.Costs.TotalCostPaymentHint? PaysPartOfTotal { get; init; }

    /// <summary>
    /// Materialize the live candidate pool — the union of <see cref="Candidates"/>
    /// and any objects produced by <see cref="CandidateGatherer"/> (deduped by
    /// reference). When neither yields anything, returns <see cref="Candidates"/>
    /// as-is. Mirrors <see cref="TargetRequest.ResolveCandidates"/>.
    /// </summary>
    public IReadOnlyList<object> ResolveCandidates(GameContext ctx)
    {
        if (CandidateGatherer == null) return Candidates;
        var gathered = CandidateGatherer(ctx);
        if (gathered == null || gathered.Count == 0) return Candidates;
        if (Candidates.Count == 0) return gathered;
        var merged = new List<object>(Candidates);
        foreach (var g in gathered)
        {
            if (!merged.Any(m => ReferenceEquals(m, g))) merged.Add(g);
        }
        return merged;
    }

    /// <summary>
    /// Return a copy of this request with <see cref="Candidates"/> replaced by
    /// the supplied list. Mirrors <see cref="TargetRequest.WithCandidates"/>.
    /// </summary>
    public ChoiceRequest WithCandidates(IReadOnlyList<object> candidates) =>
        this with { Candidates = candidates };
}
