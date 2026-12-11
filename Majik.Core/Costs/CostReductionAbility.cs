using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 117.7 — "This spell costs {N} less to cast for each X you control."
/// Printed on the card itself; consulted at cast time by
/// <see cref="CostReduction.GetEffectiveCost"/> to lower the spell's
/// generic-mana requirement. Cannot reduce coloured pips (CR 117.7c).
///
/// Instances are static metadata — no resolution / trigger semantics —
/// so they live on the card's <see cref="ICard.Abilities"/> list and are
/// scanned at cost-calculation time.
///
/// Two shapes are supported:
/// 1. Per-instance + predicate (Affinity / Affinity-for-basic-type): the
///    caster's battlefield is scanned, each matching card contributes
///    <see cref="PerInstance"/> generic.
/// 2. Whole-reduction function (<see cref="TotalReducer"/>): the
///    function is called once per cast with the caster and returns the
///    total generic reduction to apply. Used by Domain
///    (CR 702.16 — Scion of Draco / Tribal Flames family) where the
///    reduction is "{N} per distinct basic land type" rather than per
///    instance.
/// 3. Board-aware whole-reduction function (<see cref="ContextReducer"/>):
///    same shape as #2 but the closure receives a <see cref="ReducerContext"/>
///    carrying the caster <b>and the full player roster</b>, so the
///    reduction can count permanents an <i>opponent</i> controls
///    (Hagra Mauling — "costs {1} less if an opponent controls no basic
///    lands"; Affinity-for-opponent-permanents-style reducers). This widens
///    the closure's input beyond the caster — the caster-only
///    <see cref="TotalReducer"/> seam could only see the caster's own board.
/// </summary>
public class CostReductionAbility : IAbility
{
    /// <summary>How many generic mana to remove per matching object the
    /// caster controls. Zero when <see cref="TotalReducer"/> is used.</summary>
    public int PerInstance { get; }

    /// <summary>Predicate matching cards on the caster's battlefield that
    /// count toward the reduction (e.g. all artifacts). Unused when
    /// <see cref="TotalReducer"/> is supplied.</summary>
    public Func<ICard, bool> Predicate { get; }

    /// <summary>Optional whole-reduction computation. When non-null, this
    /// replaces the per-instance scan: the function returns the total
    /// generic reduction to apply for a given caster (e.g. Domain — count
    /// distinct basic land types × {N}).</summary>
    public Func<Player, int>? TotalReducer { get; }

    /// <summary>Optional board-aware whole-reduction computation. When
    /// non-null, this takes precedence over <see cref="PerInstance"/> /
    /// <see cref="TotalReducer"/>: the function receives a
    /// <see cref="ReducerContext"/> (caster + full player roster) and returns
    /// the total generic reduction to apply. This is the seam that lets a
    /// reducer enumerate permanents an opponent controls (Hagra Mauling,
    /// Affinity-for-opponent-permanents). When no player roster is threaded
    /// into <see cref="CostReduction.GetEffectiveCost(ICard, Player,
    /// IEnumerable{Player}?)"/> (callers passing <c>allPlayers: null</c>) the
    /// context still carries the caster alone, so opponent-board-aware
    /// reducers gracefully see an empty opponent set and contribute nothing
    /// (pre-roster cost-calc behaviour for shape tests / agents).</summary>
    public Func<ReducerContext, int>? ContextReducer { get; }

    public string Description { get; }

    /// <summary>#3963: the printed keyword this reduction is (affinity,
    /// CR 702.41), or null. <see cref="Abilities.KeywordEnforcement"/> reads it.</summary>
    public string? KeywordName { get; init; }

    /// <summary>CR 601.2f — the reduction depends on the spell's chosen
    /// targets, so its total is priced per target.</summary>
    public bool ReadsTargets { get; init; }

    /// <summary>CR 118.7 — the colour of mana the amount takes off ("costs {U}
    /// less for each ..."), or null for generic mana. What the cost does not
    /// require of that colour comes off its generic part (CR 118.7b-c).</summary>
    public ManaColor? Color { get; init; }

    public CostReductionAbility(int perInstance, Func<ICard, bool> predicate, string description)
    {
        if (perInstance <= 0) throw new ArgumentOutOfRangeException(nameof(perInstance));
        PerInstance = perInstance;
        Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        TotalReducer = null;
        ContextReducer = null;
        Description = description ?? string.Empty;
    }

    /// <summary>Construct a whole-reduction cost reducer (e.g. Domain).
    /// <paramref name="totalReducer"/> returns the full generic-mana
    /// reduction for the given caster; floor-at-zero is enforced in
    /// <see cref="CostReduction.GetEffectiveCost"/>.</summary>
    public CostReductionAbility(Func<Player, int> totalReducer, string description)
    {
        TotalReducer = totalReducer ?? throw new ArgumentNullException(nameof(totalReducer));
        ContextReducer = null;
        PerInstance = 0;
        Predicate = static _ => false;
        Description = description ?? string.Empty;
    }

    /// <summary>Construct a board-aware whole-reduction cost reducer
    /// (Hagra Mauling et al.). <paramref name="contextReducer"/> receives a
    /// <see cref="ReducerContext"/> (caster + full player roster) and returns
    /// the full generic-mana reduction; floor-at-zero is enforced in
    /// <see cref="CostReduction.GetEffectiveCost"/>. This is the seam the
    /// caster-only <see cref="TotalReducer"/> could not satisfy — it lets the
    /// closure enumerate opponent-controlled permanents (CR 117.7).</summary>
    public CostReductionAbility(Func<ReducerContext, int> contextReducer, string description)
    {
        ContextReducer = contextReducer ?? throw new ArgumentNullException(nameof(contextReducer));
        TotalReducer = null;
        PerInstance = 0;
        Predicate = static _ => false;
        Description = description ?? string.Empty;
    }

    public static CostReductionAbility AffinityFor(CardType type) =>
        new(1, c => CurrentTypes.HasType(c, type), $"Affinity for {type.ToString().ToLowerInvariant()}s") { KeywordName = "Affinity" };
}

/// <summary>
/// CR 117.7 cost-reduction evaluation context. Widens the caster-only input
/// of <see cref="CostReductionAbility.TotalReducer"/> so a board-aware
/// reducer closure can enumerate permanents an <i>opponent</i> controls.
///
/// <para><see cref="Caster"/> is the player casting the spell;
/// <see cref="AllPlayers"/> is the full player roster threaded from the cast
/// flow. <see cref="Opponents"/> is the convenience projection (everyone in
/// the roster who is not the caster). When the cost-calc caller supplies no
/// roster (<c>allPlayers: null</c>), the context carries the caster alone and
/// <see cref="Opponents"/> is empty — opponent-board-aware reducers then
/// contribute nothing, preserving pre-roster behaviour for shape tests /
/// affordability probes.</para>
/// </summary>
public readonly struct ReducerContext
{
    /// <summary>The player casting the spell whose cost is being computed.</summary>
    public Player Caster { get; }

    /// <summary>The full player roster threaded from the cast flow. Always
    /// includes <see cref="Caster"/>; never null (the caster-only fallback
    /// yields a single-element roster).</summary>
    public IReadOnlyList<Player> AllPlayers { get; }

    public ReducerContext(Player caster, IEnumerable<Player>? allPlayers)
    {
        Caster = caster ?? throw new ArgumentNullException(nameof(caster));
        var roster = allPlayers?.Where(p => p != null).ToList();
        if (roster == null || roster.Count == 0)
        {
            roster = new List<Player> { caster };
        }
        else if (!roster.Any(p => ReferenceEquals(p, caster)))
        {
            // Defensive: a roster that somehow omits the caster still names
            // the caster so caster-relative counts stay correct.
            roster.Insert(0, caster);
        }
        AllPlayers = roster;
    }

    /// <summary>Every player in the roster who is not the caster (CR 102.2).
    /// Empty when the caster-only fallback applies.</summary>
    public IEnumerable<Player> Opponents
    {
        get
        {
            // Copy 'this'-backed members to locals — a struct's iterator /
            // closure can't capture 'this' (CS1673).
            var caster = Caster;
            foreach (var p in AllPlayers)
            {
                if (!ReferenceEquals(p, caster)) yield return p;
            }
        }
    }
}

/// <summary>
/// CR 117.7 — additive sibling to <see cref="CostReductionAbility"/>.
/// "Each spell a player casts costs {N} more to cast …" (Damping Sphere,
/// Thalia, Guardian of Thraben, Lodestone Golem family). Lives on a
/// permanent that's already on the battlefield rather than on the spell
/// being cast — <see cref="CostReduction.GetEffectiveCost(ICard, Player,
/// IEnumerable{Player}?)"/> scans every player's battlefield for these
/// abilities at cost-calculation time and sums their per-cast deltas onto
/// the spell's generic cost.
///
/// The increaser owns the spell-eligibility check via <see cref="Predicate"/>
/// — "each spell a player casts" defaults to "all spells" but Thalia-shaped
/// riders restrict to noncreature spells, artifact spells, etc. The
/// <see cref="ExtraGeneric"/> function returns the per-cast {N} given the
/// spell being cast and its caster, so dynamic riders ("for each OTHER
/// spell that player has cast this turn" — Damping Sphere) can read the
/// game's <see cref="Majik.Core.Game.TurnState"/> at evaluation time.
/// </summary>
public sealed class SpellCostIncreaseAbility : IAbility
{
    /// <summary>Predicate matching spells (the card being cast) that this
    /// ability increases the cost of. "Each spell a player casts" maps to
    /// <c>_ =&gt; true</c>.</summary>
    public Func<ICard, bool> Predicate { get; }

    /// <summary>Per-cast generic-mana increase. Inputs are the card being
    /// cast and the caster (so the function can read per-player state such
    /// as <see cref="Majik.Core.Game.TurnState.SpellsCastByPlayer"/>).
    /// Returning zero is fine — emits no rider for that cast.</summary>
    public Func<ICard, Player, int> ExtraGeneric { get; }

    public string Description { get; }

    public SpellCostIncreaseAbility(
        Func<ICard, bool> predicate,
        Func<ICard, Player, int> extraGeneric,
        string description)
    {
        Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        ExtraGeneric = extraGeneric ?? throw new ArgumentNullException(nameof(extraGeneric));
        Description = description ?? string.Empty;
    }
}

/// <summary>
/// CR 601.2f — a minimum on a spell's total cost: "each spell that would cost
/// less than three mana to cast costs three mana to cast" (Trinisphere). It is
/// not an increase. It applies last, to the total after the mana cost (plus
/// additional costs such as kicker), every increase and every reduction: if
/// that total is below <see cref="MinimumTotal"/>, generic mana is added to
/// reach it. Lives on a permanent on the battlefield;
/// <see cref="CostReduction.GetEffectiveCost(ICard, Player, IEnumerable{Player}?, ValueObjects.ManaCost?)"/>
/// scans every player's battlefield for it.
/// </summary>
public sealed class SpellCostMinimumAbility : IAbility
{
    /// <summary>Whether the minimum applies now to the spell being cast
    /// (Trinisphere: only while it is untapped).</summary>
    public Func<ICard, bool> Predicate { get; }

    /// <summary>The least total mana the spell costs.</summary>
    public int MinimumTotal { get; }

    public string Description { get; }

    public SpellCostMinimumAbility(Func<ICard, bool> predicate, int minimumTotal, string description)
    {
        Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        MinimumTotal = minimumTotal;
        Description = description ?? string.Empty;
    }
}

/// <summary>
/// CR 117.7 — subtractive sibling to <see cref="SpellCostIncreaseAbility"/>.
/// "&lt;Spell-shape&gt; spells you cast cost {N} less to cast" (Goblin
/// Electromancer, Baral Chief of Compliance, Goblin Anarchomancer family).
/// Lives on a permanent that's already on the battlefield rather than on
/// the spell being cast — <see cref="CostReduction.GetEffectiveCost(ICard,
/// Player, IEnumerable{Player}?)"/> scans the controller's battlefield for
/// these abilities at cost-calculation time and sums their per-cast deltas
/// into the spell's generic-mana reduction.
///
/// The reducer owns the spell-eligibility check via <see cref="Predicate"/>
/// — "instant and sorcery spells you cast" maps to a predicate that returns
/// true only when the spell being cast has CardType.Instant or
/// CardType.Sorcery. Coloured pips are untouched (CR 117.7c); the reduction
/// is layered into the same floor-at-zero clamp as
/// <see cref="CostReductionAbility"/>, before <see cref="SpellCostIncreaseAbility"/>
/// riders are layered back on. Scoped to the CONTROLLER's battlefield —
/// "spells YOU cast" means the controller of the reducer permanent (no
/// opponent-affecting global cost reducers in v1).
/// </summary>
public sealed class SpellCostReductionAbility : IAbility
{
    /// <summary>Predicate matching spells (the card being cast) that this
    /// ability reduces the cost of. "Instant and sorcery spells you cast"
    /// returns true when <c>card.HasType(CardType.Instant) ||
    /// card.HasType(CardType.Sorcery)</c>.</summary>
    public Func<ICard, bool> Predicate { get; }

    /// <summary>Per-cast generic-mana reduction. Inputs are the card being
    /// cast and the caster. Returning zero is fine — emits no reduction for
    /// that cast.</summary>
    public Func<ICard, Player, int> Reduction { get; }

    public string Description { get; }

    public SpellCostReductionAbility(
        Func<ICard, bool> predicate,
        Func<ICard, Player, int> reduction,
        string description)
    {
        Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        Reduction = reduction ?? throw new ArgumentNullException(nameof(reduction));
        Description = description ?? string.Empty;
    }
}

/// <summary>
/// Cost-calculation entry point. Pure function — no side effects. Called
/// by <see cref="Majik.Core.Game.SpellCastFlow"/> for the actual payment
/// cost and by HeuristicBotAgent's mana picker for affordability.
/// </summary>
public static class CostReduction
{
    /// <summary>
    /// CR 107.3a / 601.2f — the largest X, from <paramref name="upTo"/> down
    /// to 0, whose TOTAL cost (<see cref="TotalCost"/> with that X: every tax,
    /// reduction and minimum applied) <paramref name="canPay"/> accepts, among
    /// the X the spell may be announced with (<see cref="IsXAllowed"/>); null
    /// when none is. The one way a player who chooses X by rule (the bot) sizes
    /// it, so the X chosen is never reversed.
    /// </summary>
    public static int? LargestAffordableX(
        ICard card,
        Player caster,
        IEnumerable<Player>? allPlayers,
        Func<ManaCost, bool> canPay,
        int upTo,
        IAlternativeCost? alternative = null,
        IReadOnlyList<IAdditionalCost>? additional = null)
    {
        ArgumentNullException.ThrowIfNull(canPay);
        for (var x = Math.Max(0, upTo); x >= 0; x--)
            if (IsXAllowed(card, caster, x, alternative)
                && canPay(TotalCost(card, caster, allPlayers, alternative, additional, xValue: x))) return x;
        return null;
    }

    /// <summary>
    /// CR 601.2e — whether no "can't cast" effect forbids the spell once
    /// <paramref name="x"/> is announced for it: a mana-value restriction (Void
    /// Winnower, Sanctum Prelate) reads the X, and so does the permission
    /// <paramref name="alternative"/> casts it under (Lurrus). The test the cast itself applies.
    /// True for a card with no {X} in its cost: an X asked of it is not part of
    /// casting it.
    /// </summary>
    public static bool IsXAllowed(ICard card, Player caster, int x, IAlternativeCost? alternative = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(caster);
        return !ManaCost.Parse(card.ManaCost ?? "").HasX
            || Majik.Core.Rules.ActionValidator.WhyCantCast(card, caster, CastFaces.For(card, alternative), x, alternative) is null;
    }

    /// <summary>
    /// #4437 — CR 601.3a: the smallest X the cast may be announced with, or null
    /// when no X passes and it can't be begun. A "can't cast" effect does not
    /// stop a proposal that a choice made in it could satisfy: here X
    /// (CR 601.2b), part of the mana value on the stack (CR 202.3e). The card is
    /// read as it reads now, which is the spell being cast. Each X is asked of
    /// the same gate the cast applies once it is announced (CR 601.2e).
    /// </summary>
    internal static int? LeastAllowedX(ICard card, Player caster, IAlternativeCost? alternative = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(caster);
        bool Allows(int x) => Majik.Core.Rules.ActionValidator.WhyCantCast(card, caster, face: null, x, alternative) is null;

        // CR 107.3b — a cost may declare X itself (a Shoal): no other choice.
        if (alternative is IAlternativeCostWithX declared) return Allows(declared.X) ? declared.X : null;
        if (Allows(0)) return 0;

        // Another X changes nothing unless the mana cost has {X} (202.3e) and
        // the cost being paid lets the caster choose it (107.3a/b). Suspending
        // asks whether the card could be cast from hand (CR 702.62a).
        if (card is not Card { ManaCostValue.XSymbols: > 0 } spell
            || !Majik.Core.Game.SpellX.IsAnnounced(definition: null, TotalCost(
                spell, caster, allPlayers: null,
                alternative is SuspendAlternativeCost ? null : alternative, face: spell.CastFace)))
        {
            return null;
        }

        // Two past the highest value any effect names, only parity still varies
        // with X, so no larger X can be the first allowed one.
        var highest = Majik.Core.Rules.CastingRestrictions.HighestRestrictedManaValue + 2;
        for (var x = 1; x <= highest; x++)
            if (Allows(x)) return x;
        return null;
    }

    /// <summary>
    /// CR 601.2f — the total cost of one way of casting <paramref name="card"/>,
    /// the single calculation every cast path uses (the offer, the mana
    /// prompt, the refusal of a named answer and the payment):
    ///   0. the spell is read as cast (CR 601.2f applies cost changes to the
    ///      spell being cast): a modal double-faced card's back face
    ///      (<paramref name="face"/>, CR 712.3 / 712.8), a split card's half or
    ///      both halves fused (CR 709.3a / 709.4d) or an adventure (CR 715.3b)
    ///      (<see cref="CastFaces.For"/>). Its name, mana cost, colours and
    ///      types are that face's, so a modifier that asks "noncreature" or
    ///      "red" or "instant" reads the spell that goes on the stack;
    ///   1. the base: the face's mana cost, else the alternative cost's mana
    ///      (evoke, flashback, a pitch's {0}, a cast "without paying its mana
    ///      cost"'s {0}), else the printed mana cost;
    ///   2. plus the chosen value of X (<paramref name="xValue"/>; CR 601.2f:
    ///      the total includes it, so reductions and a minimum apply to it),
    ///      and the mana of additional costs paid with it (a kicker);
    ///   3. plus cost increases (Thalia, Sphere of Resistance), less cost
    ///      reductions (a static, or an additional cost that reduces, such as
    ///      a March's exiled cards: <see cref="IReducesTotalCost"/>), the
    ///      generic part floored at zero once;
    ///   4. then minimums (Trinisphere), last.
    /// An alternative cost is no exception: a tax applies to an evoked or
    /// pitched spell and to a free cast, and so does a minimum (issue 3779).
    /// Delve, convoke and improvise are not cost reductions: they pay part of
    /// the total once it is locked in (CR 702.66a, 702.51a, 702.127a), so they
    /// are applied after the calculation (<see cref="IPaysPartOfTotalCost"/>).
    /// </summary>
    public static ManaCost TotalCost(
        ICard card,
        Player caster,
        IEnumerable<Player>? allPlayers,
        IAlternativeCost? alternative = null,
        IReadOnlyList<IAdditionalCost>? additional = null,
        SpellFace? face = null,
        int? xValue = null)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        // CR 601.2f / 712.8 / 715.3b / 709.3 — one mechanism for every face:
        // read the card as the spell cast while the cost is computed.
        face ??= CastFaces.For(card, alternative);
        if (face != null && card is Card concrete && !ReferenceEquals(concrete.CastFace, face))
        {
            using (concrete.ReadAsFace(face))
                return TotalCost(card, caster, allPlayers, alternative, additional, face, xValue);
        }
        if (alternative is IPaysPartOfTotalCost partPayment)
        {
            var locked = TotalCost(card, caster, allPlayers, alternative: null, additional, face, xValue);
            return partPayment.PayPartOf(locked);
        }
        // A face cast (a half, an adventure, a back face) starts from the
        // face's own mana cost, which the card now reads as; one cast without
        // paying it starts from nothing (CR 118.9). More Than Meets the Eye
        // selects the back face and names an alternative price (CR 702.162).
        var paysFace = alternative is null or (IFaceCastCost { WithoutPayingManaCost: false } and not CastConvertedCost);
        var start = paysFace
            ? ManaCost.Parse(card.ManaCost ?? "")
            : alternative!.AlternativeManaCost;
        // CR 107.3 / 601.2f — once X is chosen the total includes it. An
        // alternative cost with no {X} ignores it; the spell's own cost adds it
        // even where the engine's cost string omits the {X} (as it always did).
        // Each {X} symbol is paid with X (CR 107.3): WithXPaid charges X per
        // symbol the cost counts ({X}{X} with X = 2 adds four).
        if (xValue is { } x && (start.HasX || paysFace)) start = start.WithXPaid(Math.Max(0, x));
        // CR 601.2f, 118.8 — each additional cost's mana (a kicker, an "or
        // pay {N}" paid with mana) joins the total, which the one mana
        // payment pays (lands included).
        if (additional != null)
            foreach (var orMana in additional.OfType<IAddsManaToTotalCost>())
                if (orMana.ManaAddedToTotal(caster, card) is { } mana) start = start.Combine(mana);
        // CR 903.8 / 118.9d — the commander tax: an additional cost the game
        // itself adds to a cast from the command zone, whatever way it is cast.
        // Stated here, in the one total, so that the cast, the offer and every
        // bound on X read the same amount.
        if (caster.Game?.Commanders.TaxOn(card, caster) is > 0 and var tax)
            start = start.Combine(ManaCost.Parse("{" + tax + "}"));
        var paidReduction = 0;
        if (additional != null)
            foreach (var reduces in additional.OfType<IReducesTotalCost>())
                paidReduction += Math.Max(0, reduces.ReductionAmount);
        return GetEffectiveCost(card, caster, allPlayers, start, paidReduction);
    }

    public static ManaCost GetEffectiveCost(ICard card, Player caster) =>
        GetEffectiveCost(card, caster, allPlayers: null);

    /// <summary>
    /// CR 117.7 / 601.2f cost calculation. Applies (in order):
    ///   1. Printed cost reductions on the card itself
    ///      (<see cref="CostReductionAbility"/> — Affinity, Domain,
    ///      opponent-board-aware reducers via
    ///      <see cref="CostReductionAbility.ContextReducer"/> — Hagra
    ///      Mauling, …). The board-aware shape receives the player roster
    ///      passed via <paramref name="allPlayers"/>; null collapses it to a
    ///      caster-only context (opponent counts read as zero).
    ///   2. Subtractive riders from battlefield permanents under the caster
    ///      (<see cref="SpellCostReductionAbility"/> — Goblin Electromancer,
    ///      Baral, …) — "&lt;X&gt; spells you cast cost {N} less". Always
    ///      scanned against the caster's battlefield (no
    ///      <paramref name="allPlayers"/> needed since the rider is scoped
    ///      to the controller).
    ///   3. Additive riders from battlefield permanents under any player
    ///      (<see cref="SpellCostIncreaseAbility"/> — Damping Sphere, Thalia,
    ///      …) — only scanned when <paramref name="allPlayers"/> is supplied.
    ///      Callers without a game-graph reference pass null and the
    ///      additive riders are silently skipped, preserving pre-rider
    ///      cost-calc behaviour for tests / agents.
    /// CR 601.2f — the total cost is the mana cost plus cost increases, less
    /// cost reductions; the generic part cannot be reduced below zero. So
    /// the increases are added before the reductions are taken off and the
    /// floor is applied once, at the end ({R} with Thalia's {1} more and a
    /// Ruby Medallion's {1} less costs {R}).
    /// </summary>
    public static ManaCost GetEffectiveCost(
        ICard card,
        Player caster,
        IEnumerable<Player>? allPlayers) =>
        GetEffectiveCost(card, caster, allPlayers, baseCost: null);

    /// <summary>
    /// CR 601.2f — as <see cref="GetEffectiveCost(ICard, Player, IEnumerable{Player}?)"/>,
    /// starting from <paramref name="baseCost"/> instead of the printed mana
    /// cost: the mana cost plus the mana of additional costs (a kicker), so
    /// increases and reductions apply to the whole total. Null starts from the
    /// printed mana cost.
    /// </summary>
    public static ManaCost GetEffectiveCost(
        ICard card,
        Player caster,
        IEnumerable<Player>? allPlayers,
        ManaCost? baseCost,
        int paidReduction = 0)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (caster == null) throw new ArgumentNullException(nameof(caster));

        // CR 709.3 / 709.4b — a split card off the stack has both halves'
        // mana costs combined, but it is cast as one half: with no half
        // chosen, its left half (the cost and characteristics that spell has).
        // A caller's base cost (a kicker folded in) is computed under the same
        // face: KickerAdditionalCost.TotalCost reads the card as its left half.
        if (card is Card { CastFace: null, SplitSpec: { } split } splitCard)
        {
            using (splitCard.ReadAsFace(split.Left.Face))
                return GetEffectiveCost(card, caster, allPlayers, baseCost ?? ManaCost.Parse(card.ManaCost ?? ""), paidReduction);
        }

        var cost = baseCost ?? ManaCost.Parse(card.ManaCost ?? "");
        var reducers = card.Abilities.OfType<CostReductionAbility>().ToList();

        // CR 601.2f — a reduction paid for with an additional cost (a March's
        // exiled cards) joins the other reductions.
        var totalReduction = Math.Max(0, paidReduction);
        Dictionary<ManaColor, int>? coloured = null;
        void Reduce(ManaColor? color, int amount)
        {
            if (color is not { } of) totalReduction += amount;
            else (coloured ??= [])[of] = coloured.GetValueOrDefault(of) + amount;
        }
        if (reducers.Count > 0)
        {
            var battlefield = caster.Zones.Battlefield.GetCards().ToList();
            ReducerContext? reducerContext = null;
            foreach (var r in reducers)
            {
                if (r.ContextReducer != null)
                {
                    // Board-aware whole-reduction shape (Hagra Mauling et al.).
                    // The closure receives the caster + full player roster so
                    // it can count permanents an opponent controls. When the
                    // caller supplied no roster, ReducerContext degrades to a
                    // caster-only roster and Opponents is empty (the reducer
                    // sees no opponent board, contributes per its own logic).
                    reducerContext ??= new ReducerContext(caster, allPlayers);
                    Reduce(r.Color, Math.Max(0, r.ContextReducer(reducerContext.Value)));
                    continue;
                }

                if (r.TotalReducer != null)
                {
                    // Whole-reduction shape (Domain et al.). The function
                    // owns its semantics — distinct-basic-type counting for
                    // Domain is computed against the caster's battlefield
                    // and may dwarf the printed generic; floor-at-zero is
                    // enforced below.
                    Reduce(r.Color, Math.Max(0, r.TotalReducer(caster)));
                    continue;
                }

                // The spell itself doesn't count toward its own Affinity
                // discount (it's still on the stack at cost-calc time, not
                // battlefield); excluding by InstanceId is defensive.
                var count = battlefield.Count(c =>
                    c.InstanceId != card.InstanceId && r.Predicate(c));
                Reduce(r.Color, count * r.PerInstance);
            }
        }

        // SpellCostReductionAbility — "<X> spells you cast cost {N} less"
        // (Goblin Electromancer family). Scoped to the caster's battlefield
        // since the printed text says "you cast"; no allPlayers scan needed.
        // Reducer permanent itself doesn't need to exclude — the spell being
        // cast is on the stack, not the battlefield. Folds into the same
        // floor-at-zero bucket as the printed reducers below.
        // The caster's floating reductions (a resolved "until your next turn"
        // effect) join them.
        foreach (var red in caster.Zones.Battlefield.GetCards()
            .SelectMany(perm => perm.Abilities.OfType<SpellCostReductionAbility>())
            .Concat(caster.SpellCostReductions))
        {
            if (!red.Predicate(card)) continue;
            var delta = red.Reduction(card, caster);
            if (delta > 0) totalReduction += delta;
        }

        var totalIncrease = 0;
        var minimumTotal = 0;
        if (allPlayers != null)
        {
            foreach (var p in allPlayers)
            {
                if (p == null) continue;
                foreach (var perm in p.Zones.Battlefield.GetCards())
                {
                    foreach (var inc in perm.Abilities.OfType<SpellCostIncreaseAbility>())
                    {
                        if (!inc.Predicate(card)) continue;
                        var delta = inc.ExtraGeneric(card, caster);
                        if (delta > 0) totalIncrease += delta;
                    }
                    foreach (var min in perm.Abilities.OfType<SpellCostMinimumAbility>())
                    {
                        if (min.Predicate(card)) minimumTotal = Math.Max(minimumTotal, min.MinimumTotal);
                    }
                }
            }
        }

        // CR 118.7b-c — coloured reductions take their colour's symbols; the
        // rest of each joins the generic reduction.
        int Take(ManaColor color, int required)
        {
            var amount = coloured?.GetValueOrDefault(color) ?? 0;
            totalReduction += Math.Max(0, amount - required);
            return Math.Max(0, required - amount);
        }
        var white = Take(ManaColor.White, cost.White);
        var blue = Take(ManaColor.Blue, cost.Blue);
        var black = Take(ManaColor.Black, cost.Black);
        var redLeft = Take(ManaColor.Red, cost.Red);
        var green = Take(ManaColor.Green, cost.Green);

        var newGeneric = Math.Max(0, cost.Generic + totalIncrease - totalReduction);
        var result = cost.WithGeneric(newGeneric);
        if (coloured != null) result = result.WithPlainPips(result.Generic, white, blue, black, redLeft, green);

        // CR 601.2f — a minimum (Trinisphere) applies to the total last, after
        // every increase and reduction. Once X is chosen it has been folded in
        // by TotalCost (issue 3803). While X is not yet chosen (the offer, the
        // castability check, the bot's probe) the cost is read with X = 0, the
        // cheapest X, and the minimum applies to it too: Wrath of the Skies
        // under Trinisphere is {X}{1}{W}{W}, not castable with two Plains.
        if (minimumTotal > 0 && result.TotalValue < minimumTotal)
            // From the result's generic: {C} and {S} weren't reduced (CR 107.4h).
            result = result.WithGeneric(result.Generic + minimumTotal - result.TotalValue);
        // #3885 — a Phyrexian pip paid with life is not mana: the minimum is
        // kept, so the mana left once the pips are announced is raised to it.
        return result.WithMinimumTotal(minimumTotal);
    }
}
