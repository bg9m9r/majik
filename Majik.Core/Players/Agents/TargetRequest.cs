using Majik.Core.Cards;

namespace Majik.Core.Players.Agents;

/// <summary>
/// Describes what an effect needs targeted: cardinality + legal candidates.
/// Candidates may be cards (creatures, permanents) or players; both fit
/// the `object` slot — engine validates per the source spell's rules.
///
/// <para>
/// A card builds a request from its <see cref="Majik.Core.Targeting.TargetSpec"/>
/// (<see cref="For"/>). <see cref="LegalCandidates"/> is what a prompt offers:
/// the engine fills it from the spec just before asking, and a choice an effect
/// raises carries its objects from the start.
/// </para>
///
/// <para>
/// <see cref="PrintedMinTargets"/> (default = <see cref="MinTargets"/>) is the
/// PRINTED minimum a chosen mode demands (CR 601.2c). For a modal spell whose
/// per-mode requests carry <see cref="MinTargets"/> = 0 so UNCHOSEN modes don't
/// gate the cast, this field records the minimum that mode actually requires
/// once it IS chosen ("Target creature gets −2/−2" → 1). The modal
/// target-collection path in <c>SpellCastFlow</c> raises a chosen mode's
/// effective minimum to this value via <see cref="AsChosenMode"/>, so an
/// escalate-paid (or single-mode) targeted mode with no legal target makes the
/// whole cast illegal and rewinds (CR 601.2c), rather than no-opping on
/// resolution. For non-modal requests it equals <see cref="MinTargets"/> and is
/// inert.
/// </para>
///
/// <para>
/// <see cref="ModeIndex"/> (default = null) ties this request to a specific
/// printed mode of a modal spell (CR 700.2d). It is only needed for SPARSE
/// modal spells whose targeted modes don't line up one-request-per-mode with
/// the printed mode list — e.g. Cryptic Command ("Choose two —") prints four
/// modes but only two are targeted (mode 0 = counter, mode 1 = bounce). When
/// set, the modal target-collection path in <c>SpellCastFlow</c> keys the
/// request to its mode index: it collects targets only when that mode was
/// chosen (raising the effective minimum to <see cref="EffectiveChosenMinTargets"/>
/// so a chosen targeted mode with no legal target rewinds the cast per
/// CR 601.2c), and returns the slot at <c>Targets[ModeIndex]</c> so the
/// EffectFactory's per-mode index lookups stay aligned. Aligned modal spells
/// (one request per mode, e.g. the Charm family) leave this null and rely on
/// positional alignment.
/// </para>
///
/// <para>
/// <see cref="DistinctFromRequest"/> (default = null) is the index of an
/// earlier request whose targets this one may not repeat: "any OTHER target"
/// (Arc Trail). <c>TargetCollection.CollectAsync</c> removes that request's
/// picks from this one's pool, and a repeated pick makes the cast illegal
/// (CR 601.2c).
/// </para>
///
/// <para>
/// <see cref="ControlledByRequest"/> (default = null) is the index of an
/// earlier request whose pick names whose permanent this one must be: "target
/// creature that player or that planeswalker's controller controls" (Searing
/// Blaze). <c>TargetCollection.CollectAsync</c> keeps only the candidates
/// controlled by the earlier pick (a player, or a planeswalker's controller),
/// CR 115.1 / 601.2c.
/// </para>
/// </summary>
public sealed record TargetRequest(
    string Description,
    int MinTargets,
    int MaxTargets,
    IReadOnlyList<object> LegalCandidates,
    BotIntent Intent = BotIntent.None,
    int? PrintedMinTargets = null,
    int? ModeIndex = null,
    int? DistinctFromRequest = null,
    int? ControlledByRequest = null)
{
    /// <summary>
    /// #4601 (structural step 7.4) — the filter this request was built with
    /// (<see cref="For"/>), or null for one made from its fields alone, whose
    /// filter <see cref="Spec"/> derives from them.
    /// </summary>
    public Majik.Core.Targeting.Selector? Filter { get; init; }

    /// <summary>The source is not a candidate although the phrase does not say
    /// "another" ("up to one other target creature",
    /// <see cref="Majik.Core.Targeting.TargetSpec.Another"/>; CR 115.1).</summary>
    public bool NotItsSource
    {
        get => _notItsSource ?? Majik.Core.Targeting.TargetRules.FromPhrase(Description).NotItsSource;
        init => _notItsSource = value;
    }

    // Legacy requests infer a missing rule from their phrase. A compiled spec supplies
    // the rule explicitly, including false; changing the label cannot reinstate it.
    private readonly bool? _notItsSource;

    /// <summary>
    /// #4601 — this requirement as data (CR 115.1, 601.2c): the filter, the
    /// count and the rules. Every question about its targets is answered from
    /// it by <see cref="Majik.Core.Targeting.TargetEvaluator"/>: the candidates
    /// offered, the dry run and the CR 608.2b recheck.
    /// <para>A request with no <see cref="Filter"/> offers its own objects
    /// (<see cref="Majik.Core.Targeting.Selector.Objects"/>), or with none, the
    /// engine's reading of its phrase
    /// (<see cref="Majik.Core.Targeting.Selector.Described"/>).</para>
    /// </summary>
    public Majik.Core.Targeting.TargetSpec Spec =>
        new(Filter ?? FieldFilter(), MinTargets, MaxTargets,
            new Majik.Core.Targeting.TargetRules(
                NotItsSource: NotItsSource) with
            {
                DistinctFromRequest = DistinctFromRequest,
                ControlledByRequest = ControlledByRequest,
            })
        {
            Description = Description,
        };

    private Majik.Core.Targeting.Selector FieldFilter() =>
        LegalCandidates.Count > 0
            ? Majik.Core.Targeting.Selector.Objects(LegalCandidates)
            : Majik.Core.Targeting.Selector.Described(Description);

    /// <summary>True when this request's candidates come from its phrase alone:
    /// a phrase filter (<see cref="Majik.Core.Targeting.Selector.Described"/>),
    /// or no filter and no objects of its own. Never for a request that
    /// <see cref="BringsItsPool"/>.</summary>
    internal bool ReadsItsPhrase =>
        !BringsItsPool
        && (Filter is Majik.Core.Targeting.DescribedSelector
            || (Filter is null && LegalCandidates.Count == 0));

    /// <summary>
    /// #4602 (structural step 7.5) — transitional. Set on a request whose card
    /// wrote its own candidate pool before its targets became a
    /// <see cref="Majik.Core.Targeting.TargetSpec"/> read from its phrase. Its
    /// candidates are the phrase's (CR 115.1, 601.2c); what it keeps is the
    /// standing a request with its own pool has in the pipeline, which a
    /// request that reads its phrase does not:
    /// <list type="bullet">
    ///   <item>a bot ranks the offered candidates rather than applying its
    ///   label defaults (<see cref="CandidatesSynthesized"/> stays false, #3667);</item>
    ///   <item>the dry run of a mode counts its candidates for an agent that
    ///   does not ask for synthesized pools (CR 700.2);</item>
    ///   <item>a spell template's printed-target check does not read its phrase.</item>
    /// </list>
    /// The two standings become one when every request reads a spec and the
    /// agents are given every pool; until then the uses are counted and only
    /// fall (<c>TargetSpecInFactoriesGuardTests</c>). Not for new cards.
    /// </summary>
    public bool BringsItsPool { get; init; }

    /// <summary>
    /// #4601 — the request for <paramref name="spec"/>: its phrase labels the
    /// prompt, its count and rules are the request's, and its filter is the one
    /// every target question reads. <paramref name="bringsItsPool"/> is
    /// <see cref="BringsItsPool"/> (a converted request only).
    /// </summary>
    public static TargetRequest For(
        Majik.Core.Targeting.TargetSpec spec,
        BotIntent intent = BotIntent.None,
        int? printedMinTargets = null,
        int? modeIndex = null,
        bool bringsItsPool = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new TargetRequest(
            Description: spec.Description,
            MinTargets: spec.Min,
            MaxTargets: spec.Max,
            LegalCandidates: spec.Filter is Majik.Core.Targeting.ObjectsSelector named ? named.Fixed : Array.Empty<object>(),
            Intent: intent,
            PrintedMinTargets: printedMinTargets,
            ModeIndex: modeIndex,
            DistinctFromRequest: spec.Rules.DistinctFromRequest,
            ControlledByRequest: spec.Rules.ControlledByRequest)
        {
            Filter = spec.Filter,
            NotItsSource = spec.Rules.NotItsSource,
            BringsItsPool = bringsItsPool,
        };
    }

    /// <summary>True when <see cref="LegalCandidates"/> is the engine's legal
    /// pool synthesized from the description (the card shipped no pool of its
    /// own). A bot then applies its label defaults within this pool rather
    /// than ranking it as a card-supplied list (#3667).</summary>
    public bool CandidatesSynthesized { get; init; }

    /// <summary>#4349 — 0-based position of this request among the target
    /// requirements of its spell or ability (CR 601.2c, 602.2b), set on the
    /// request a prompt is raised with (<c>TargetCollection.CollectAsync</c>), so
    /// a client can say "target 2 of 2". 0 when the request is asked alone.</summary>
    public int RequirementIndex { get; init; }

    /// <summary>#4349 — how many target requirements the spell or ability
    /// being prompted has; see <see cref="RequirementIndex"/>. 1 when the
    /// request is asked alone.</summary>
    public int RequirementCount { get; init; } = 1;

    /// <summary>CR 707.10c (#4453) — set on a "choose new targets" prompt for a
    /// spell copy, so an agent knows what the copy is and what it would keep by
    /// choosing nothing. Null on every other target prompt.</summary>
    public SpellCopyRetarget? CopyRetarget { get; init; }

    /// <summary>
    /// CR 601.2c — the PRINTED minimum this request demands when its mode is
    /// chosen: <see cref="PrintedMinTargets"/> when set. A modal factory
    /// definition gives each mode's request a minimum of 0 so an unchosen mode
    /// does not gate the cast; when that mode is chosen, its "target …" needs
    /// one target (CR 115.1, 601.2c), unless it reads "up to" or "any number".
    /// Outside a chosen mode this is not consulted.
    /// </summary>
    public int EffectiveChosenMinTargets =>
        PrintedMinTargets
        ?? (MinTargets == 0 && MaxTargets > 0 && !OptionalTargetWording.IsMatch(Description) ? 1 : MinTargets);

    private static readonly System.Text.RegularExpressions.Regex OptionalTargetWording = new(
        @"\b(?:up\s+to|any\s+number)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// CR 601.2c — return a copy of this request with <see cref="MinTargets"/>
    /// raised to <see cref="EffectiveChosenMinTargets"/>, used by the modal
    /// target-collection path to enforce the printed minimum of a CHOSEN mode.
    /// When the printed minimum is not greater than the current minimum the
    /// request is returned unchanged.
    /// </summary>
    public TargetRequest AsChosenMode() =>
        EffectiveChosenMinTargets > MinTargets
            ? this with { MinTargets = EffectiveChosenMinTargets }
            : this;
    /// <summary>
    /// #3982 — the request as a prompt offers it: exactly
    /// <paramref name="candidates"/>, already gathered and filtered to what the
    /// spell or ability can target (CR 115.4).
    /// </summary>
    public TargetRequest WithCandidates(IReadOnlyList<object> candidates) =>
        this with { LegalCandidates = candidates, Filter = null };

    /// <summary>
    /// Return a copy of this request whose <see cref="Description"/> names the
    /// activating <paramref name="source"/> card (e.g. "Yawgmoth, Thran
    /// Physician: up to one target creature") so the player knows what they're
    /// choosing a target FOR. Targeting semantics are untouched — only the
    /// human-readable prompt label changes. No-ops (returns <c>this</c>) when
    /// the source has no resolvable name or the description already leads with
    /// it (idempotent across the GameFacade / TurnDriver dispatcher twins).
    /// </summary>
    public TargetRequest WithSourceLabel(object? source)
    {
        var name = (source as ICard)?.Name;
        if (string.IsNullOrWhiteSpace(name)) return this;
        if (Description.StartsWith(name + ":", StringComparison.Ordinal)) return this;
        return this with { Description = $"{name}: {Description}" };
    }
}

/// <summary>
/// CR 707.10c — one target slot of a spell copy whose controller may choose new
/// targets: the copied spell's <paramref name="Card"/>, the targets the copy
/// has in this slot now (<paramref name="CurrentTargets"/>), and which of the
/// spell's <paramref name="SlotCount"/> target requirements the slot is.
/// </summary>
public sealed record SpellCopyRetarget(
    ICard Card,
    IReadOnlyList<object> CurrentTargets,
    int Slot,
    int SlotCount)
{
    /// <summary>The prompt chooses one announced position of this target requirement.</summary>
    public bool SinglePosition { get; init; }
}
