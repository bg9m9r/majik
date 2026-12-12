using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// Activates a player's chosen mana sources (lands, mana abilities), adds the
/// generated mana into the player's pool, then attempts to pay the cost
/// from the pool. Atomic: if cost can't be paid, no sources are tapped.
/// </summary>
public sealed partial class ManaPaymentResolver
{
    private readonly ContinuousEffectsService? _layers;
    // CR 605 — where a tapped source's ManaAbilityActivatedEvent is published.
    private readonly Majik.Core.Events.IEventBus? _eventBus;

    /// <summary>
    /// Construct a resolver. When <paramref name="layers"/> is supplied,
    /// each source's mana abilities are derived via
    /// <see cref="EffectiveManaAbilities.For"/> so CR 305.6 retyping
    /// (Blood Moon, Spreading Seas, etc.) is honoured. When null, the
    /// resolver falls back to the printed mana abilities — preserves
    /// behaviour for callers (and tests) that don't have a layer service.
    /// </summary>
    /// <param name="eventBus">Where each source the payment taps publishes its
    /// ManaAbilityActivatedEvent (CR 605), exactly as a manual activation does.
    /// Null in harnesses without a bus.</param>
    public ManaPaymentResolver(ContinuousEffectsService? layers = null, Majik.Core.Events.IEventBus? eventBus = null)
    {
        _layers = layers;
        _eventBus = eventBus;
    }

    /// <summary>
    /// Portal "Auto-pay" support. The portal's mana-cost prompt offers an
    /// Auto-pay button that returns a <see cref="SourceChoice"/> with an EMPTY
    /// source list, meaning "tap my untapped lands for me". Greedily selects
    /// untapped mana sources <paramref name="payer"/> controls so that —
    /// combined with the player's current floating pool — the
    /// <paramref name="cost"/> can be paid, and returns them packaged as a
    /// <see cref="SourceChoice"/> (no source is tapped here:
    /// <see cref="Majik.Core.Payments.Payment"/> plans and pays).
    ///
    /// <para>A hybrid pip (CR 107.4e) is paid by one of its halves: every
    /// plain resolution of the cost is tried and the fewest sources win.
    /// Phyrexian pips need the player's choice of mana or life (#3885): those
    /// costs return <c>false</c> with <see cref="SourceChoice.Empty"/>. Returns
    /// <c>false</c> when the floating pool plus the available untapped
    /// sources still can't cover the cost.</para>
    ///
    /// <para>Mana abilities are derived via
    /// <see cref="EffectiveManaAbilities.For"/> (the same path a payment
    /// uses) so CR 305.6 retyping (Blood Moon, Spreading Seas) and
    /// summoning-sickness gating (CR 605.3a — creature mana sources) are
    /// honoured. Lands aren't summoning-sick, so their abilities activate
    /// freely.</para>
    /// </summary>
    /// <summary>
    /// CR 601.2g — the cast path's affordability check: the floating pool
    /// covers <paramref name="cost"/>, or it can be covered with auto-selected
    /// untapped sources (<see cref="TryAutoSelectSources"/>). Probes only.
    /// </summary>
    public bool CanAfford(Player payer, ManaCost cost) =>
        payer.ManaPool.CanPay(cost.ForPaymentBy(payer)) || TryAutoSelectSources(payer, cost, out _);

    /// <summary>
    /// <see cref="CanAfford(Player, ManaCost)"/> for casting <paramref name="spell"/>:
    /// floating mana and sources count only as far as the spell may spend
    /// them (CR 106.4).
    /// </summary>
    public bool CanAfford(Player payer, ManaCost cost, ICard spell) =>
        CanAfford(payer, cost, ManaSpendContext.ForProspectiveCast(spell, payer));

    /// <summary><see cref="CanAfford(Player, ManaCost, ICard)"/> under
    /// <paramref name="spend"/>, which may also withhold sources the same
    /// cast uses another way (<see cref="ManaSpendContext.Withholds"/>).</summary>
    public bool CanAfford(Player payer, ManaCost cost, ManaSpendContext spend) =>
        payer.SpendablePool(spend).CanPay(cost.ForPaymentBy(payer)) || TryAutoSelectSources(payer, cost, out _, exclude: null, spend);

    /// <summary>The mana ability each source in <paramref name="payment"/>
    /// activates to pay <paramref name="matchCost"/>, or null when the sources
    /// cannot pay it together with the floating pool (nothing is tapped), so
    /// offering, planning and producing pick the same abilities.</summary>
    private List<IManaAbility>? PickAbilities(Player payer, ManaCost matchCost, SourceChoice payment, ManaSpendContext? spend = null)
        => PickAbilities(payer, matchCost, payment, spend, out _);

    /// <summary><see cref="PickAbilities(Player, ManaCost, SourceChoice, ManaSpendContext?)"/>,
    /// also reporting the Phyrexian pips the payment pays with life
    /// (<see cref="PhyrexianLifeSplits"/>).</summary>
    private List<IManaAbility>? PickAbilities(Player payer, ManaCost matchCost, SourceChoice payment, ManaSpendContext? spend,
        out IReadOnlyList<ManaColor> life)
    {
        life = Array.Empty<ManaColor>();
        foreach (var split in PhyrexianLifeSplits(payer, matchCost, payment))
        {
            // CR 107.4e — a hybrid pip is paid by one of its halves: the sources
            // pay the cost when they pay one of its plain resolutions.
            var spellCost = matchCost.PayPhyrexian(split);
            var permitted = spellCost.ForPaymentBy(payer);
            IEnumerable<ManaCost> alternatives = permitted.HasSpendColors ? [permitted] : spellCost.HybridResolutions();
            foreach (var plain in alternatives)
            {
                if (PickAbilitiesPlain(payer, plain, payment, spend, 2 * split.Count) is { } picked)
                {
                    life = split;
                    return picked;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// CR 107.4f / 601.2h / 119.4 — the ways <paramref name="payment"/> may pay
    /// the Phyrexian pips of <paramref name="cost"/>, each as the colours paid
    /// with 2 life (the others are paid with mana of their colour). The
    /// player's choice (<see cref="SourceChoice.PhyrexianLife"/>) is the only
    /// way when made, if the player can pay that life. Left to the payment:
    /// fewest life first, so mana pays a pip whenever the sources can, and
    /// never a split whose life would lose the game (a player who wants that
    /// names it). A cost with no Phyrexian pip has the one empty split.
    /// </summary>
    internal static IEnumerable<IReadOnlyList<ManaColor>> PhyrexianLifeSplits(Player payer, ManaCost cost, SourceChoice payment)
    {
        if (cost.PhyrexianPips.Count == 0)
        {
            yield return Array.Empty<ManaColor>();
            yield break;
        }
        if (payment.PhyrexianLife is { } chosen)
        {
            if (cost.HasPhyrexianPips(chosen) && Majik.Core.Rules.LifePayment.CanPay(payer, 2 * chosen.Count))
                yield return chosen;
            yield break;
        }
        foreach (var split in cost.PhyrexianSplits())
        {
            var life = 2 * split.Count;
            if (Majik.Core.Rules.LifePayment.CanPay(payer, life) && !Majik.Core.Rules.LifePayment.IsLethal(payer, life))
                yield return split;
        }
    }

    private List<IManaAbility>? PickAbilitiesPlain(Player payer, ManaCost matchCost, SourceChoice payment, ManaSpendContext? spend, int reservedLife)
    {
        var optionsPerSource = new List<IReadOnlyList<IManaAbility>>(payment.Sources.Count);
        foreach (var src in payment.Sources)
        {
            // CR 305.6 — when a Layer 4 retyping effect has changed the
            // source's land subtypes (Blood Moon, Spreading Seas, …),
            // EffectiveManaAbilities substitutes basic mana abilities
            // for the printed ones. Otherwise prints are returned as-is.
            // Null _layers ⇒ printed path (legacy/tests).
            var options = src is Permanent perm
                ? EffectiveManaAbilities.For(perm, _layers).ToList()
                : src.Abilities.OfType<IManaAbility>().ToList();
            if (options.Count == 0)
                throw new InvalidOperationException($"{src.Name} has no mana ability.");
            // CR 605.3a — only an ability that can be activated now is a
            // payment option (it threw "Cannot activate mana ability" when the
            // pick landed on one that could not, which rewound the cast).
            // A named source pays through an ability that sacrifices or
            // discards only when none of its other abilities will do.
            // #4023 — and through one that costs the last life only then;
            // #3949 — an ability that costs mana is judged before the other
            // sources have made the mana for it.
            var activatable = options.Where(o => (spend is null || !spend.Value.Withholds(o)) && CouldActivateInSequence(o))
                .SelectMany(o => ProjectedManaAbility.For(o, spend, includeFeeders: true, demand: matchCost.MaximumManaPayment))
                .OrderBy(o => o.CostSacrificesOrDiscards).ThenBy(o => CostsLastLife(o, payer))
                .ThenBy(CostRank).ToList(); // #4075 — a free ability before one with a cost, the cheapest cost first
            if (activatable.Count == 0) return null;
            optionsPerSource.Add(activatable);
        }

        var assigned = FindPayment(payer.ManaPool, optionsPerSource, matchCost, spend, everySource: true, reservedLife: reservedLife);
        // #4384 — a named source pays with its mana that affects the spell.
        return assigned is null || reservedLife > 0 || NeedsOrderedSearch(optionsPerSource, spend)
            ? assigned : PreferRiderAbilities(payer, matchCost, optionsPerSource, spend, assigned);
    }

    /// <summary>
    /// Whether the sources in <paramref name="payment"/>, with the floating
    /// pool, can pay <paramref name="cost"/> under <paramref name="spend"/>.
    /// Probes only: nothing is tapped.
    /// </summary>
    internal bool CanProduceFor(Player payer, ManaCost cost, SourceChoice payment, ManaSpendContext? spend = null)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(payment);
        try { return PickAbilities(payer, cost, payment, spend) is not null; }
        catch (InvalidOperationException) { return false; } // a chosen source has no mana ability
    }

    /// <summary>CR 106.4 — a mana ability whose mana <paramref name="spend"/> may
    /// spend. No spend context: every ability (the spell path checks its
    /// restrictions at payment).</summary>
    private static bool Permitted(IManaAbility ability, ManaSpendContext? spend) =>
        spend is not { } s || (!s.Withholds(ability) && ProjectedManaAbility.For(ability, spend).Any());

    /// <summary>#4075 — a mana ability whose only cost is tapping its source
    /// (no life, damage, mana, sacrifice or other cost).</summary>
    internal static bool IsFree(IManaAbility ability) =>
        ability.ExtraCost is null && !ability.HasAdditionalCost && !ability.CostSacrificesOrDiscards;

    /// <summary>
    /// #4075 — the order in which auto-pay spends costs, cheapest first; the
    /// one place it is stated. 0: free (tapping only). 1: mana from the pool
    /// (a Signet's {1}). Then life (Sunbaked Canyon, Mana Confluence, a
    /// Talisman's coloured mana), less before more; then damage to you (a
    /// painland, City of Brass), less before more; then any other declared
    /// cost. An undeclared additional cost ranks last. Sacrifices and discards
    /// are never auto-paid (the player names them).
    /// </summary>
    internal static int CostRank(IManaAbility ability) =>
        IsFree(ability) ? 0
        : ability.ExtraCost switch
        {
            { Mana: not null, Life: 0, Other: null } => 1,
            { Mana: null, Life: > 0 and var life, Other: null } => 100 + life,
            { Mana: null, Life: > 0 and var damage } => 200 + damage,
            not null => 300,
            null => 400,
        };

    internal static bool SafeCanActivate(IManaAbility ability)
    {
        try { return ability.CanActivate(); }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>#4492 — the mana <paramref name="ability"/> made, or null when
    /// its activation was refused (its mana or energy cost could not be paid,
    /// CR 602.2b, 732.1). The payment then fails like any other short payment
    /// and the caller reverses it, instead of the throw tearing the cast
    /// down halfway.</summary>
    internal async ValueTask<ManaCost?> TryProduceAsync(IManaAbility ability, Player payer,
        Majik.Core.Game.GameContext? view, CancellationToken ct, Action retain)
    {
        var projected = ability as ProjectedManaAbility;
        var original = projected?.Ability ?? ability;
        var chosen = projected?.CostObjects;
        try
        {
            if (!Payments.ManaPaymentState.Start(payer)
                .Advance(ability, spend: null, mana: projected?.ActivationPayment, objects: chosen).Any())
                return null;
            if (chosen != null) Payments.ManaPaymentState.ApplyChoice(original, chosen);
            return await Services.ManaAbilityActivator.ProduceAsync(original, payer,
                _eventBus, projected?.Bundle.Choices, view, ct, retain, projected?.ActivationPayment).ConfigureAwait(false);
        }
        catch (InvalidOperationException) { return null; }
        finally
        {
            if (chosen != null) Payments.ManaPaymentState.ApplyChoice(original, null);
        }
    }

    internal bool TryAutoSelectSources(Player payer, ManaCost cost, out SourceChoice payment, ICard? exclude = null) =>
        TryAutoSelectSources(payer, cost, out payment, exclude, spend: null);

    /// <summary>
    /// <see cref="TryAutoSelectSources(Player, ManaCost, out SourceChoice, ICard?)"/>
    /// for a spend context (an activated ability's cost, CR 106.4): mana the
    /// context may not spend, floating or from a source, does not count.
    /// </summary>
    internal bool TryAutoSelectSources(Player payer, ManaCost cost, out SourceChoice payment, ICard? exclude, ManaSpendContext? spend) =>
        AutoSelect(payer, cost, out payment, exclude, spend, alsoAllow: null);

    /// <summary>
    /// Auto-pay for an answer that names no source (CR 601.2g-h): the
    /// selection <see cref="TryAutoSelectSources(Player, ManaCost, out SourceChoice, ICard?, ManaSpendContext?)"/>
    /// makes, keeping the Phyrexian pips the player chose to pay with life
    /// (<see cref="SourceChoice.PhyrexianLife"/>, CR 107.4f): the sources are
    /// chosen for the rest of the cost. False when that life cannot be paid
    /// (CR 119.4) or the sources cannot pay the rest.
    /// </summary>
    internal bool TryAutoSelectSources(Player payer, ManaCost cost, SourceChoice answer, out SourceChoice payment, ICard? exclude,
        ManaSpendContext? spend)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.PhyrexianLife is not { } life || cost.PhyrexianPips.Count == 0)
            return TryAutoSelectSources(payer, cost, out payment, exclude, spend);
        payment = SourceChoice.Empty;
        if (!PhyrexianLifeSplits(payer, cost, answer).Any()) return false;
        if (!AutoSelect(payer, cost.PayPhyrexian(life), out var plain, exclude, spend, alsoAllow: null, reservedLife: life.Count * 2)) return false;
        payment = plain with { PhyrexianLife = life };
        return true;
    }

    /// <summary>
    /// The selection <see cref="TryAutoSelectSources(Player, ManaCost, out SourceChoice, ICard?, ManaSpendContext?)"/>
    /// makes, but also using abilities with a sacrifice or discard cost that
    /// <paramref name="alsoAllow"/> accepts. Not auto-pay: an agent that calls
    /// this names the sources it returns (a bot choosing to spend a Treasure).
    /// </summary>
    internal bool TrySelectSourcesAllowing(Player payer, ManaCost cost, Func<IManaAbility, bool> alsoAllow, out SourceChoice payment,
        ICard? exclude = null, ManaSpendContext? spend = null)
    {
        ArgumentNullException.ThrowIfNull(alsoAllow);
        return AutoSelect(payer, cost, out payment, exclude, spend, alsoAllow);
    }

    private bool AutoSelect(Player payer, ManaCost cost, out SourceChoice payment, ICard? exclude, ManaSpendContext? spend,
        Func<IManaAbility, bool>? alsoAllow, int reservedLife = 0)
    {
        if (payer == null) throw new ArgumentNullException(nameof(payer));
        if (cost == null) throw new ArgumentNullException(nameof(cost));

        payment = SourceChoice.Empty;

        // CR 107.4f — a Phyrexian pip is paid with its colour or 2 life.
        // Auto-pay pays with mana when the sources can and with life otherwise
        // (PhyrexianLifeSplits, fewest life first), and the payment it returns
        // records that choice so Pay pays exactly it. A hybrid pip (CR 107.4e)
        // is paid too: each plain resolution is tried and the fewest sources win.
        if (cost.PhyrexianPips.Count > 0)
        {
            foreach (var split in PhyrexianLifeSplits(payer, cost, SourceChoice.Empty))
            {
                if (AutoSelect(payer, cost.PayPhyrexian(split), out var plainPayment, exclude, spend, alsoAllow, split.Count * 2))
                {
                    payment = plainPayment with { PhyrexianLife = split };
                    return true;
                }
            }
            return false;
        }

        cost = cost.ForPaymentBy(payer);
        var pool = payer.ManaPool;

        // Candidate untapped mana sources the player controls.
        var candidates = new List<(ICard Card, IReadOnlyList<IManaAbility> Abilities)>();
        var keepForLast = new List<(ICard Card, IReadOnlyList<IManaAbility> Abilities)>();
        foreach (var card in Payments.Payment.ManaSources(payer))
        {
            // An ability that taps or sacrifices its own source cannot also
            // tap that source for mana (CR 602.2b, 605.3a).
            if (ReferenceEquals(card, exclude)) continue;

            // CR 601.2g / 605.3a — auto-pay never chooses an ability whose
            // cost sacrifices or discards (a Treasure, Phyrexian Tower's
            // creature): which permanent or card to give up is the player's
            // choice, made by naming the source. The cast or activation is
            // still offered when only such a source can pay.
            // #4023 — nor one that costs the player's last life (CR 119.4):
            // paying it is theirs to choose, by naming the source.
            var all = Payments.Payment.AbilitiesOf(card, _layers);
            bool Allowed(IManaAbility a) => (spend is null || !spend.Value.Withholds(a))
                && ((!a.CostSacrificesOrDiscards && !CostsLastLife(a, payer)) || alsoAllow?.Invoke(a) == true);
            var abilities = all.Where(a => Allowed(a) && CouldActivateInSequence(a))
                .SelectMany(a => ProjectedManaAbility.For(a, spend, includeFeeders: true, demand: cost.MaximumManaPayment)).ToList();
            if (abilities.Count == 0) continue;

            // A source that also has such an ability (Phyrexian Tower's
            // {B}{B}) is used last, so tapping it does not take that choice
            // away when another source can pay.
            (all.Any(a => a.CostSacrificesOrDiscards) ? keepForLast : candidates).Add((card, abilities));
        }
        candidates.AddRange(keepForLast);

        // #4075 — auto-pay never pays a declared cost (life, damage, mana,
        // anything beyond tapping) when free abilities pay, and when they
        // cannot it uses as few sources with a cost as it can, the cheapest
        // first (CostRank). Pass 0 selects from the free abilities alone; pass
        // k adds every ability of the k cheapest sources that have a cost.
        // (It used to take the sources in battlefield order: Sunbaked Canyon's
        // life before a Mountain; and then any costed set: Ash Zealot's {R}{R}
        // with Canyon, Mana Confluence and a Mountain paid 2 life, not 1.)
        var (best, tier) = SelectByCostTier();
        if (best == null) return false;
        var steps = reservedLife > 0 || NeedsOrderedSearch(candidates.Select(c => c.Abilities).ToList(), spend)
            ? best : PreferRiderSources(best, tier);
        payment = new SourceChoice(steps.Select(a => (ICard)a.Source).ToArray()) { Steps = steps };
        return true;

        // The cheapest tier of costs that pays (see above) and its selection.
        (List<IManaAbility>? Chosen, int Tier) SelectByCostTier()
        {
            var everyCandidate = candidates;
            var costed = everyCandidate.Where(c => c.Abilities.Any(a => !IsFree(a)))
                // Ranked by its cheapest COSTED ability: a source's free ability ({C}
                // from a painland or Talisman) is already in every pass, so it says
                // nothing about what adding the source costs.
                .OrderBy(c => c.Abilities.Where(a => !IsFree(a)).Min(CostRank)).ToList();
            List<IManaAbility>? best = null;
            var k = 0;
            for (; k <= costed.Count; k++)
            {
                var added = costed.Take(k).Select(c => c.Card).ToHashSet(ReferenceEqualityComparer.Instance);
                candidates = everyCandidate
                    .Select(c => (c.Card, Abilities: added.Contains(c.Card) ? c.Abilities
                        : (IReadOnlyList<IManaAbility>)c.Abilities.Where(IsFree).ToList()))
                    .Where(c => c.Abilities.Count > 0)
                    .OrderBy(c => added.Contains(c.Card) ? 1 : 0).ToList();
                best = FindPayment(pool, candidates.Select(c => c.Abilities).ToList(), cost, spend, everySource: false,
                    keepLastLife: payer.NeverPaysLastLifeForMana || payer.AutoPayKeepsLastLife && alsoAllow is null, reservedLife: reservedLife);
                if (best is not null) break;
            }
            candidates = everyCandidate;
            return (best, best is null ? int.MaxValue : k);
        }

        // #4384 — CR 106.6: use the sources whose mana affects this spell when
        // that takes no more sources and no dearer cost than the selection
        // already made. Each is committed to that mana, and the rest of the
        // cost is selected as if it were floating.
        List<IManaAbility> PreferRiderSources(List<IManaAbility> selection, int selectionTier)
        {
            var everyCandidate = candidates;
            var floating = pool;
            var committed = new List<IManaAbility>();
            var committedPool = floating;
            foreach (var source in everyCandidate)
            {
                foreach (var rider in source.Abilities.Where(a => GivesRider(a, spend)))
                {
                    candidates = everyCandidate
                        .Where(c => !ReferenceEquals(c.Card, source.Card) && !committed.Any(a => ReferenceEquals(a.Source, c.Card))).ToList();
                    pool = committedPool.Add(ProjectedManaAbility.UnitsOf(rider));
                    var (rest, restTier) = SelectByCostTier();
                    if (rest is null || restTier > selectionTier || committed.Count + 1 + rest.Count > selection.Count) continue;
                    committed.Add(rider);
                    committedPool = pool;
                    selection = committed.Concat(rest).ToList();
                    break;
                }
            }
            candidates = everyCandidate;
            pool = floating;
            return selection;
        }

    }

    /// <summary>
    /// Maximum number of previously visited states to retain. An uncached
    /// state may be visited again. It can never change the payment verdict.
    /// </summary>
    internal const int SearchStateBudget = 100_000;

    private static readonly AsyncLocal<int?> BudgetOverride = new();

    /// <summary>The budget in force on this flow (<see cref="SearchStateBudget"/>
    /// unless a test lowered it with <see cref="WithSearchBudget"/>).</summary>
    internal static int EffectiveSearchBudget => BudgetOverride.Value ?? SearchStateBudget;

    /// <summary>Tests only: lower the state budget on the current flow until disposed.</summary>
    internal static IDisposable WithSearchBudget(int budget)
    {
        var previous = BudgetOverride.Value;
        BudgetOverride.Value = budget;
        return new Restore(() => BudgetOverride.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>States the last search on this thread visited (for tests).</summary>
    [ThreadStatic]
    internal static int LastSearchStates;

    private static ManaCounts[][] Outputs(IReadOnlyList<IReadOnlyList<IManaAbility>> options) =>
        options.Select(o => o.Select(ProjectedManaAbility.CountsOf).ToArray()).ToArray();

    // CR 106.1c, 107.4c: a matching unit pays its typed pip first. Only
    // the surplus can pay generic. Equal remainders have equal continuations.
    // CR 107.4h: snow mana pays {S} before generic. One that paid a typed pip
    // is "held": other mana of that type, found later, takes the pip over and
    // frees it for {S}, so the order sources are tried in does not matter.
    private readonly record struct Remainder(ManaCounts Typed, int Generic, int Snow, ManaCounts Held)
    {
        public int Total => Typed.Total + Generic + Snow;

        public Remainder After(ManaCounts output)
        {
            if (Snow == 0)
            {
                var left = Typed.Remove(output);
                var surplus = output.Total - (Typed.Total - left.Total);
                return new(left, Math.Max(0, Generic - surplus), 0, ManaCounts.None);
            }

            var typed = Typed;
            var held = Held;
            int freed = 0, spare = 0;
            foreach (var type in ManaTypes)
            {
                var snow = output.Snow(type);
                var plain = output[type] - snow;
                var pip = Math.Min(plain, typed[type]);
                typed = typed.Without(type, pip);
                var taken = Math.Min(plain - pip, held[type]);
                held = held.Without(type, taken);
                freed += taken;
                spare += plain - pip - taken;
                var snowPip = Math.Min(snow, typed[type]);
                typed = typed.Without(type, snowPip);
                held = held.Plus(type, snowPip);
                freed += snow - snowPip;
            }
            var toSnow = Math.Min(freed, Snow);
            return new(typed, Math.Max(0, Generic - spare - (freed - toSnow)), Snow - toSnow,
                toSnow == Snow ? ManaCounts.None : held);
        }
    }

    private static readonly ManaColor[] ManaTypes =
    [
        ManaColor.Colorless, ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green,
    ];

    private static ManaCounts MaxByType(ManaCounts a, ManaCounts b) => new(
        Math.Max(a.White, b.White), Math.Max(a.Blue, b.Blue), Math.Max(a.Black, b.Black),
        Math.Max(a.Red, b.Red), Math.Max(a.Green, b.Green), Math.Max(a.Colorless, b.Colorless));

    // Depth-first branch and bound. The remaining sources' total and per-type
    // maxima rule out impossible prefixes. The largest single output bounds
    // the fewest further sources needed. Only the memo is budgeted: a miss
    // always explores a real option and a success retains its exact witnesses.
    internal static int[]? SearchPayment(ManaCounts[][] outputs, ManaCounts pool, ManaCost cost,
        bool everySource = false, int required = -1)
    {
        LastSearchStates = 0;
        var remaining = new Remainder(new ManaCounts(cost.White, cost.Blue, cost.Black, cost.Red, cost.Green, cost.Colorless),
            cost.PlainGeneric, cost.Snow, ManaCounts.None).After(pool);
        var count = outputs.Length;
        var capacity = new (ManaCounts Types, int Total, int Largest, int Snow)[count + 1];
        for (var i = count - 1; i >= 0; i--)
        {
            if ((everySource || i == required) && outputs[i].Length == 0) return null;
            var types = ManaCounts.None;
            var largest = 0;
            var snow = 0;
            foreach (var output in outputs[i])
            {
                types = MaxByType(types, output);
                largest = Math.Max(largest, output.Total);
                snow = Math.Max(snow, output.SnowTotal);
            }
            var suffix = capacity[i + 1];
            capacity[i] = (types.Add(suffix.Types), largest + suffix.Total, Math.Max(largest, suffix.Largest),
                snow + suffix.Snow);
        }

        int[]? best = null;
        var bestCount = int.MaxValue;
        var path = new int[count];
        var memo = new Dictionary<(int Index, Remainder Left), int>();
        var budget = EffectiveSearchBudget;
        Visit(0, remaining, 0);
        return best;

        void Visit(int index, Remainder left, int used)
        {
            if (left.Total == 0)
            {
                int size = everySource ? count : used + (required >= index ? 1 : 0);
                if (size >= bestCount) return;
                bestCount = size;
                best = (int[])path.Clone();
                Array.Fill(best, everySource ? 0 : -1, index, count - index);
                if (required >= index) best[required] = 0;
                return;
            }
            var (types, total, largest, snow) = capacity[index];
            if (left.Total > total || !left.Typed.Remove(types).IsEmpty || left.Snow > snow + left.Held.Total) return;
            int minimum = used + 1 + (left.Total - 1) / largest;
            if (minimum >= bestCount) return;

            var key = (index, left);
            if (memo.TryGetValue(key, out var earlier) && earlier <= used) return;
            if (memo.Count < budget) memo[key] = used;
            LastSearchStates++;

            var seen = new HashSet<Remainder>();
            for (var o = 0; o < outputs[index].Length; o++)
            {
                var next = left.After(outputs[index][o]);
                if ((!everySource && index != required && next == left) || !seen.Add(next)) continue;
                path[index] = o;
                Visit(index + 1, next, used + 1);
                if (best != null && (everySource || bestCount == minimum)) return;
            }
            if (!everySource && index != required)
            {
                path[index] = -1;
                Visit(index + 1, left, used);
            }
        }
    }

    /// <summary>The payment context of this search's game, for a test that
    /// holds a search and pays with it.</summary>
    internal Majik.Core.Payments.PaymentContext Context(Player payer) => new(payer, _layers, _eventBus);

    /// <summary>
    /// Whether the engine would select sources that pay <paramref name="cost"/>
    /// together with the floating mana (<see cref="Majik.Core.Payments.Payment.Propose"/>
    /// makes the plan). Probes only.
    /// </summary>
    public bool CanAutoPay(Player payer, ManaCost cost, ICard? exclude = null, ManaSpendContext? spend = null) =>
        TryAutoSelectSources(payer, cost, out _, exclude, spend);

    /// <summary>
    /// Whether <paramref name="sources"/>, with the floating mana, pay
    /// <paramref name="cost"/> under <paramref name="spend"/>. Probes only.
    /// </summary>
    /// <param name="phyrexianLife">The colours of the Phyrexian symbols paid
    /// with life; null: any split the payer can pay (never the last life);
    /// empty: mana pays every one.</param>
    public bool SourcesPay(Player payer, ManaCost cost, IReadOnlyList<ICard> sources, ManaSpendContext? spend = null,
        IReadOnlyList<ManaColor>? phyrexianLife = null) =>
        CanProduceFor(payer, cost, new SourceChoice(sources) { PhyrexianLife = phyrexianLife }, spend);

    /// <summary>
    /// The sources the search selects for <paramref name="cost"/> when it may
    /// also use an ability with a sacrifice or discard cost that
    /// <paramref name="alsoAllow"/> accepts; null when none pay. Not the
    /// engine's proposal: an agent that calls this names the sources it
    /// returns (a bot choosing to spend a Treasure).
    /// </summary>
    public IReadOnlyList<ICard>? SelectSourcesAllowing(Player payer, ManaCost cost, Func<IManaAbility, bool> alsoAllow,
        ICard? exclude = null, ManaSpendContext? spend = null) =>
        TrySelectSourcesAllowing(payer, cost, alsoAllow, out var selected, exclude, spend) ? selected.Sources : null;

    /// <summary>
    /// CR 601.2g-h, 107.4f — the mana abilities that pay <paramref name="cost"/>
    /// from the sources <paramref name="choice"/> names, in the order they are
    /// activated, or null when those sources and the floating mana cannot pay
    /// it. Changes nothing: <see cref="Majik.Core.Payments.Payment"/> makes
    /// the plan from it and pays that.
    /// <para>Each Phyrexian symbol is paid with mana of its colour or 2 life:
    /// the split the choice names, or (left to the payment) the one with the
    /// least life these sources can pay (<see cref="PhyrexianLifeSplits"/>).
    /// Under <paramref name="spendAsAnyColor"/> (CR 609.4b) the coloured
    /// symbols take mana of any colour. Mana with a restriction that does not
    /// permit <paramref name="spend"/> pays nothing (CR 106.6), and an
    /// ability's own mana cost is paid from the mana made before it (#3949).</para>
    /// </summary>
    /// <param name="lifePips">The Phyrexian symbols paid with life.</param>
    /// <param name="match">The cost the mana is matched against: the life
    /// symbols gone, the coloured ones generic under the permission.</param>
    /// <exception cref="InvalidOperationException">A named source has no mana
    /// ability.</exception>
    internal List<IManaAbility>? PlanFor(Player payer, ManaCost cost, SourceChoice choice, ManaSpendContext spend,
        bool spendAsAnyColor, out IReadOnlyList<ManaColor> lifePips, out ManaCost match)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(choice);
        lifePips = Array.Empty<ManaColor>();
        match = spendAsAnyColor ? cost.WithColoredFoldedToGeneric() : cost;
        if (choice.Steps is { } steps)
        {
            lifePips = choice.PhyrexianLife ?? [];
            var plain = cost.PayPhyrexian(lifePips);
            match = spendAsAnyColor ? plain.WithColoredFoldedToGeneric() : plain;
            match = match.ForPaymentBy(payer);
            return steps.ToList();
        }
        List<IManaAbility>? picked = null;
        if (cost.PhyrexianPips.Count > 0)
        {
            picked = PickAbilities(payer, match, choice, spend, out lifePips);
            if (picked is null) return null;
            var plain = cost.PayPhyrexian(lifePips);
            match = spendAsAnyColor ? plain.WithColoredFoldedToGeneric() : plain;
            choice = choice with { PhyrexianLife = null };
        }

        // CR 106.4 — each source's ability is picked under the spend: a
        // source with restricted and unrestricted abilities (Delighted
        // Halfling's {C} beside its legendary-only colours) pays a generic
        // symbol with the unrestricted one (#3673).
        match = match.ForPaymentBy(payer);
        var abilities = picked ?? PickAbilities(payer, match, choice, spend);
        if (abilities is null) return null;
        // CR 106.6: an activation can deposit units with different spend restrictions.
        if (Majik.Core.Payments.Payment.PoolAfter(payer, abilities) is not { } simulated
            || !simulated.CountsFor(spend).CanPay(match)) return null;
        return abilities;
    }
}
/// <summary>Reported (contained) when the payment search could not decide whether a card is affordable.</summary>
public sealed class PaymentSearchBudgetExceededException(string message) : Exception(message);
