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

    public bool Pay(Player payer, ManaCost cost, ManaPayment payment) =>
        Pay(payer, cost, payment, out _);

    /// <summary>
    /// CR 609.4b — overload carrying the "you may spend mana as though it were
    /// mana of any color" permission (Robber of the Rich's stolen-card cast,
    /// Fist of Suns, Cascading Cataracts). When
    /// <paramref name="spendAsAnyColor"/> is <c>true</c>, every colored pip of
    /// <paramref name="cost"/> is treated as a generic requirement for the
    /// purposes of color matching, payability and the actual spend — so any
    /// mana of any color (and any generic) qualifies (CR 106.6 — the
    /// permission widens which mana satisfies the cost; it does NOT reduce the
    /// cost's mana value). The Sunburst colors-spent ledger still reports the
    /// real colors of mana consumed.
    /// </summary>
    public bool Pay(Player payer, ManaCost cost, ManaPayment payment, bool spendAsAnyColor) =>
        Pay(payer, cost, payment, spentOn: null, spendAsAnyColor, out _, out _);

    /// <summary>
    /// Portal "Auto-pay" support. The portal's mana-cost prompt offers an
    /// Auto-pay button that returns a <see cref="ManaPayment"/> with an EMPTY
    /// source list, meaning "tap my untapped lands for me". Greedily selects
    /// untapped mana sources <paramref name="payer"/> controls so that —
    /// combined with the player's current floating pool — the
    /// <paramref name="cost"/> can be paid, and returns them packaged as a
    /// <see cref="ManaPayment"/> (no source is tapped here; the caller pays
    /// via <see cref="Pay(Player, ManaCost, ManaPayment)"/>, which simulates
    /// before committing).
    ///
    /// <para>A hybrid pip (CR 107.4e) is paid by one of its halves: every
    /// plain resolution of the cost is tried and the fewest sources win.
    /// Phyrexian pips need the player's choice of mana or life (#3885): those
    /// costs return <c>false</c> with <see cref="ManaPayment.Empty"/>. Returns
    /// <c>false</c> when the floating pool plus the available untapped
    /// sources still can't cover the cost.</para>
    ///
    /// <para>Mana abilities are derived via
    /// <see cref="EffectiveManaAbilities.For"/> (the same path
    /// <see cref="Pay(Player, ManaCost, ManaPayment, out IReadOnlyList{ValueObjects.ManaColor})"/>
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
        payer.ManaPool.CanPay(cost) || TryAutoSelectSources(payer, cost, out _);

    /// <summary>
    /// CR 601.2g / 605.3a — the offer's and the refusal's question: can
    /// <paramref name="cost"/> be paid from the floating pool and ANY of the
    /// payer's untapped sources, including one whose cost sacrifices or
    /// discards (a Treasure)? Auto-pay does not use such a source (#3683), so
    /// when only it can pay, the player is asked and names it. Probes only.
    /// </summary>
    public bool CanPayWithAnySource(Player payer, ManaCost cost, ManaSpendContext? spend = null) =>
        (spend is { } s ? payer.SpendablePool(s) : payer.ManaPool).CanPay(cost)
        || TrySelectSourcesAllowing(payer, cost, _ => true, out _, exclude: null, spend);

    /// <summary>
    /// <see cref="CanAfford(Player, ManaCost)"/> for casting <paramref name="spell"/>:
    /// floating mana and sources count only as far as the spell may spend
    /// them (CR 106.4).
    /// </summary>
    public bool CanAfford(Player payer, ManaCost cost, ICard spell)
    {
        var spend = ManaSpendContext.ForProspectiveCast(spell, payer);
        return payer.SpendablePool(spend).CanPay(cost) || TryAutoSelectSources(payer, cost, out _, exclude: null, spend);
    }

    /// <summary>
    /// The mana ability each source in <paramref name="payment"/> activates to
    /// pay <paramref name="matchCost"/>, or null when the sources cannot pay it
    /// together with the floating pool (nothing is tapped). Shared by
    /// <see cref="Pay(Player, ManaCost, ManaPayment)"/> and <see cref="ProduceFor"/>
    /// so offering, producing and paying pick the same abilities.
    /// </summary>
    /// <summary>
    /// CR 601.2h / 602.2b / 605.3a — the sacrifice costs the mana abilities that
    /// would pay <paramref name="cost"/> from the sources in
    /// <paramref name="payment"/> carry (Phyrexian Tower named to pay: "{T},
    /// Sacrifice a creature: Add {B}{B}"). The payer chooses what each
    /// sacrifices before any of them is activated
    /// (<see cref="ActivationMana.ChooseSacrificesAsync"/>). Probes only: nothing
    /// is tapped or sacrificed. Empty when the payment cannot be made.
    /// </summary>
    public IReadOnlyList<ISacrificeChoiceCost> SacrificeChoicesFor(
        Player payer, ManaCost cost, ManaPayment payment, ManaSpendContext? spend = null)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(payment);
        List<IManaAbility>? picked;
        try { picked = PickAbilities(payer, cost, payment with { PhyrexianLife = Array.Empty<ManaColor>() }, spend); }
        catch (InvalidOperationException) { return Array.Empty<ISacrificeChoiceCost>(); }
        return (picked ?? new List<IManaAbility>())
            .OfType<ManaAbility>()
            .Select(a => a.SacrificeChoiceCost)
            .OfType<ISacrificeChoiceCost>()
            .Distinct()
            .ToList();
    }

    private List<IManaAbility>? PickAbilities(Player payer, ManaCost matchCost, ManaPayment payment, ManaSpendContext? spend = null)
        => PickAbilities(payer, matchCost, payment, spend, out _);

    /// <summary><see cref="PickAbilities(Player, ManaCost, ManaPayment, ManaSpendContext?)"/>,
    /// also reporting the Phyrexian pips the payment pays with life
    /// (<see cref="PhyrexianLifeSplits"/>).</summary>
    private List<IManaAbility>? PickAbilities(Player payer, ManaCost matchCost, ManaPayment payment, ManaSpendContext? spend,
        out IReadOnlyList<ManaColor> life)
    {
        life = Array.Empty<ManaColor>();
        foreach (var split in PhyrexianLifeSplits(payer, matchCost, payment))
        {
            // CR 107.4e — a hybrid pip is paid by one of its halves: the sources
            // pay the cost when they pay one of its plain resolutions.
            foreach (var plain in matchCost.PayPhyrexian(split).HybridResolutions())
            {
                if (PickAbilitiesPlain(payer, plain, payment, spend) is { } picked)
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
    /// player's choice (<see cref="ManaPayment.PhyrexianLife"/>) is the only
    /// way when made, if the player can pay that life. Left to the payment:
    /// fewest life first, so mana pays a pip whenever the sources can, and
    /// never a split whose life would lose the game (a player who wants that
    /// names it). A cost with no Phyrexian pip has the one empty split.
    /// </summary>
    public static IEnumerable<IReadOnlyList<ManaColor>> PhyrexianLifeSplits(Player payer, ManaCost cost, ManaPayment payment)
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

    private List<IManaAbility>? PickAbilitiesPlain(Player payer, ManaCost matchCost, ManaPayment payment, ManaSpendContext? spend)
    {
        // Pick the best ability per source given the cost. Dual / any-colour
        // lands (Sacred Foundry, Mox Opal) bind multiple ManaAbility options;
        // picking First() blindly short-pays when the bot picked the source
        // for a colour the first ability doesn't produce. Greedy: for each
        // source, choose the ability whose generated colour is still needed
        // (W, U, B, R, G in cost order); fall back to the first ability
        // when no coloured need matches.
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
            var activatable = options.Where(o => Permitted(o, spend) && CouldActivate(o))
                .OrderBy(o => o.CostSacrificesOrDiscards).ThenBy(o => CostsLastLife(o, payer))
                .ThenBy(CostRank).ToList(); // #4075 — a free ability before one with a cost, the cheapest cost first
            if (activatable.Count == 0) return null;
            optionsPerSource.Add(activatable);
        }

        var assigned = AssignAndCheck(payer, matchCost, optionsPerSource, spend);
        // #4384 — a named source pays with its mana that affects the spell.
        return assigned is null ? null : PreferRiderAbilities(payer, matchCost, optionsPerSource, spend, assigned);
    }

    /// <summary>One ability per source, from <paramref name="optionsPerSource"/>,
    /// that with the floating mana pays <paramref name="matchCost"/>; null when
    /// none does.</summary>
    private List<IManaAbility>? AssignAndCheck(Player payer, ManaCost matchCost,
        IReadOnlyList<IReadOnlyList<IManaAbility>> optionsPerSource, ManaSpendContext? spend)
    {
        var remaining = new Dictionary<char, int>
        {
            ['W'] = matchCost.White, ['U'] = matchCost.Blue, ['B'] = matchCost.Black,
            ['R'] = matchCost.Red,   ['G'] = matchCost.Green, ['C'] = matchCost.Colorless,
        };
        var abilities = new List<IManaAbility>(optionsPerSource.Count);
        foreach (var options in optionsPerSource)
        {
            IManaAbility picked = options[0];
            foreach (var opt in options)
            {
                var mana = opt.ManaGenerated;
                char? satisfies = null;
                if (remaining['W'] > 0 && mana.White > 0) satisfies = 'W';
                else if (remaining['U'] > 0 && mana.Blue > 0) satisfies = 'U';
                else if (remaining['B'] > 0 && mana.Black > 0) satisfies = 'B';
                else if (remaining['R'] > 0 && mana.Red > 0) satisfies = 'R';
                else if (remaining['G'] > 0 && mana.Green > 0) satisfies = 'G';
                else if (remaining['C'] > 0 && mana.Colorless > 0) satisfies = 'C';
                if (satisfies.HasValue)
                {
                    picked = opt;
                    remaining[satisfies.Value]--;
                    break;
                }
            }
            abilities.Add(picked);
        }

        // #3949 — an ability that costs mana (a filter land, a Signet) is
        // activated after the others, its cost paid from their mana.
        if (AnyCostsMana(optionsPerSource))
            // #4094 — their cost is paid only from mana with no restriction
            // (CR 106.4, 106.6).
            return PickWithCostedAbilities(optionsPerSource, spend is { } costedSpend ? payer.SpendablePool(costedSpend) : payer.ManaPool,
                payer.SpendablePool(ManaSpendContext.None), matchCost);

        // The first-fit pick above can make a dual land produce the wrong
        // colour when it is listed before a basic (issue 3597); use an
        // assignment that pays when one exists.
        if (AssignAbilities(optionsPerSource, payer.ManaPool, matchCost) is { } searched)
        {
            abilities = searched.ToList();
        }

        // Simulate adding mana into a copy of the pool to verify the cost
        // is payable BEFORE we tap anything. Under a spend context only the
        // floating mana it may spend counts (CR 106.4).
        var simulated = spend is { } sc ? payer.SpendablePool(sc) : payer.ManaPool;
        var produced = new List<ManaCost>(abilities.Count);
        foreach (var ab in abilities)
        {
            // ManaAbility's pre-built ctor stores the cost on ManaGenerated.
            produced.Add(ab.ManaGenerated);
            simulated = simulated.Add(ab.ManaGenerated);
        }

        var (_, canPay) = simulated.Pay(matchCost);
        if (!canPay)
        {
            return null;
        }
        return abilities;
    }

    /// <summary>
    /// CR 601.2g / 605.3a — activate the mana abilities of the sources in
    /// <paramref name="payment"/> that pay <paramref name="cost"/>, adding their
    /// mana to the pool without spending it. An activated ability's cost is then
    /// paid from the pool by <see cref="CostPayment"/> under the ability's own
    /// spend context (CR 106.4), which a spell-oriented <c>Pay</c> cannot apply.
    /// Returns false, tapping nothing, when the sources cannot pay the cost.
    /// </summary>
    public bool ProduceFor(Player payer, ManaCost cost, ManaPayment payment, ManaSpendContext? spend = null) =>
        ProduceFor(payer, cost, payment, spend, out _);

    /// <summary><see cref="ProduceFor(Player, ManaCost, ManaPayment, ManaSpendContext?)"/>,
    /// reporting each activated ability and the mana it added, so an
    /// activation that then fails can reverse them (CR 732.1).</summary>
    public bool ProduceFor(Player payer, ManaCost cost, ManaPayment payment, ManaSpendContext? spend,
        out IReadOnlyList<(IManaAbility Ability, ManaCost Produced)> produced)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(payment);
        produced = Array.Empty<(IManaAbility, ManaCost)>();
        // The mana goes to the pool, which pays a Phyrexian pip with mana of
        // its colour (CR 107.4f): produce for every pip, none paid with life.
        var abilities = PickAbilities(payer, cost, payment with { PhyrexianLife = Array.Empty<ManaColor>() }, spend);
        if (abilities is null) return false;
        var list = new List<(IManaAbility, ManaCost)>(abilities.Count);
        foreach (var ability in abilities)
        {
            if (ability.ExtraCost?.Mana is not null && !SafeCanActivate(ability)) { produced = list; return false; }
            list.Add((ability, Services.ManaAbilityActivator.Produce(ability, payer, _eventBus)));
        }
        produced = list;
        return true;
    }

    /// <summary>
    /// Whether the sources in <paramref name="payment"/>, with the floating
    /// pool, can pay <paramref name="cost"/> under <paramref name="spend"/>.
    /// Probes only: nothing is tapped.
    /// </summary>
    public bool CanProduceFor(Player payer, ManaCost cost, ManaPayment payment, ManaSpendContext? spend = null)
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
        spend is not { } s || s.Permits((ability as ManaAbility)?.SpendRestriction);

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

    private static bool SafeCanActivate(IManaAbility ability)
    {
        try { return ability.CanActivate(); }
        catch (InvalidOperationException) { return false; }
    }

    public bool TryAutoSelectSources(Player payer, ManaCost cost, out ManaPayment payment, ICard? exclude = null) =>
        TryAutoSelectSources(payer, cost, out payment, exclude, spend: null);

    /// <summary>
    /// <see cref="TryAutoSelectSources(Player, ManaCost, out ManaPayment, ICard?)"/>
    /// for a spend context (an activated ability's cost, CR 106.4): mana the
    /// context may not spend, floating or from a source, does not count.
    /// </summary>
    public bool TryAutoSelectSources(Player payer, ManaCost cost, out ManaPayment payment, ICard? exclude, ManaSpendContext? spend) =>
        AutoSelect(payer, cost, out payment, exclude, spend, alsoAllow: null);

    /// <summary>
    /// Auto-pay for an answer that names no source (CR 601.2g-h): the
    /// selection <see cref="TryAutoSelectSources(Player, ManaCost, out ManaPayment, ICard?, ManaSpendContext?)"/>
    /// makes, keeping the Phyrexian pips the player chose to pay with life
    /// (<see cref="ManaPayment.PhyrexianLife"/>, CR 107.4f): the sources are
    /// chosen for the rest of the cost. False when that life cannot be paid
    /// (CR 119.4) or the sources cannot pay the rest.
    /// </summary>
    public bool TryAutoSelectSources(Player payer, ManaCost cost, ManaPayment answer, out ManaPayment payment, ICard? exclude,
        ManaSpendContext? spend)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.PhyrexianLife is not { } life || cost.PhyrexianPips.Count == 0)
            return TryAutoSelectSources(payer, cost, out payment, exclude, spend);
        payment = ManaPayment.Empty;
        if (!PhyrexianLifeSplits(payer, cost, answer).Any()) return false;
        if (!AutoSelect(payer, cost.PayPhyrexian(life), out var plain, exclude, spend, alsoAllow: null)) return false;
        payment = plain with { PhyrexianLife = life };
        return true;
    }

    /// <summary>
    /// The selection <see cref="TryAutoSelectSources(Player, ManaCost, out ManaPayment, ICard?, ManaSpendContext?)"/>
    /// makes, but also using abilities with a sacrifice or discard cost that
    /// <paramref name="alsoAllow"/> accepts. Not auto-pay: an agent that calls
    /// this names the sources it returns (a bot choosing to spend a Treasure).
    /// </summary>
    public bool TrySelectSourcesAllowing(Player payer, ManaCost cost, Func<IManaAbility, bool> alsoAllow, out ManaPayment payment,
        ICard? exclude = null, ManaSpendContext? spend = null)
    {
        ArgumentNullException.ThrowIfNull(alsoAllow);
        return AutoSelect(payer, cost, out payment, exclude, spend, alsoAllow);
    }

    private bool AutoSelect(Player payer, ManaCost cost, out ManaPayment payment, ICard? exclude, ManaSpendContext? spend,
        Func<IManaAbility, bool>? alsoAllow)
    {
        if (payer == null) throw new ArgumentNullException(nameof(payer));
        if (cost == null) throw new ArgumentNullException(nameof(cost));

        payment = ManaPayment.Empty;

        // CR 107.4f — a Phyrexian pip is paid with its colour or 2 life.
        // Auto-pay pays with mana when the sources can and with life otherwise
        // (PhyrexianLifeSplits, fewest life first), and the payment it returns
        // records that choice so Pay pays exactly it. A hybrid pip (CR 107.4e)
        // is paid too: each plain resolution is tried and the fewest sources win.
        if (cost.PhyrexianPips.Count > 0)
        {
            foreach (var split in PhyrexianLifeSplits(payer, cost, ManaPayment.Empty))
            {
                if (AutoSelect(payer, cost.PayPhyrexian(split), out var plainPayment, exclude, spend, alsoAllow))
                {
                    payment = plainPayment with { PhyrexianLife = split };
                    return true;
                }
            }
            return false;
        }

        var pool = spend is { } sc ? payer.SpendablePool(sc) : payer.ManaPool;

        // Candidate untapped mana sources the player controls.
        var candidates = new List<(ICard Card, IReadOnlyList<IManaAbility> Abilities)>();
        var keepForLast = new List<(ICard Card, IReadOnlyList<IManaAbility> Abilities)>();
        var withManaCosts = new List<(ICard Card, IReadOnlyList<IManaAbility> Free, IReadOnlyList<IManaAbility> CostsMana)>();
        foreach (var card in payer.Zones.Battlefield.GetCards())
        {
            if (card is not Permanent perm) continue;
            if (perm.IsTapped) continue;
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
            var all = EffectiveManaAbilities.For(perm, _layers);
            bool Allowed(IManaAbility a) => Permitted(a, spend)
                && ((!a.CostSacrificesOrDiscards && !CostsLastLife(a, payer)) || alsoAllow?.Invoke(a) == true);
            // #3949 — an ability that costs mana is used only when the others
            // cannot pay, its cost charged (CostedPlans).
            var abilities = all.Where(a => Allowed(a) && a.ExtraCost?.Mana is null && a.CanActivate()).ToList();
            var costsMana = all.Where(a => Allowed(a) && a.ExtraCost?.Mana is not null && CouldActivate(a)).ToList();
            if (costsMana.Count > 0) withManaCosts.Add((card, abilities, costsMana));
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
        best ??= SelectWithManaCosts();
        if (best == null) return false;
        payment = new ManaPayment(PreferRiderSources(best, tier));
        return true;

        // The cheapest tier of costs that pays (see above) and its selection.
        (List<ICard>? Chosen, int Tier) SelectByCostTier()
        {
            var everyCandidate = candidates;
            var costed = everyCandidate.Where(c => c.Abilities.Any(a => !IsFree(a)))
                // Ranked by its cheapest COSTED ability: a source's free ability ({C}
                // from a painland or Talisman) is already in every pass, so it says
                // nothing about what adding the source costs.
                .OrderBy(c => c.Abilities.Where(a => !IsFree(a)).Min(CostRank)).ToList();
            List<ICard>? best = null;
            var k = 0;
            for (; k <= costed.Count; k++)
            {
                var added = costed.Take(k).Select(c => c.Card).ToHashSet(ReferenceEqualityComparer.Instance);
                candidates = everyCandidate
                    .Select(c => (c.Card, Abilities: added.Contains(c.Card) ? c.Abilities
                        : (IReadOnlyList<IManaAbility>)c.Abilities.Where(IsFree).ToList()))
                    .Where(c => c.Abilities.Count > 0)
                    .OrderBy(c => added.Contains(c.Card) ? 1 : 0).ToList();
                foreach (var plain in cost.HybridResolutions())
                {
                    if (SelectFor(plain) is { } chosen && (best is null || chosen.Count < best.Count)) best = chosen;
                }
                if (best is not null) break;
            }
            candidates = everyCandidate;
            return (best, best is null ? int.MaxValue : k);
        }

        // #4384 — CR 106.6: use the sources whose mana affects this spell when
        // that takes no more sources and no dearer cost than the selection
        // already made. Each is committed to that mana, and the rest of the
        // cost is selected as if it were floating.
        List<ICard> PreferRiderSources(List<ICard> selection, int selectionTier)
        {
            var everyCandidate = candidates;
            var floating = pool;
            var committed = new List<ICard>();
            var committedPool = floating;
            foreach (var source in everyCandidate)
            {
                foreach (var rider in source.Abilities.Where(a => GivesRider(a, spend)))
                {
                    candidates = everyCandidate
                        .Where(c => !ReferenceEquals(c.Card, source.Card) && !committed.Contains(c.Card)).ToList();
                    pool = committedPool.Add(rider.ManaGenerated);
                    var (rest, restTier) = SelectByCostTier();
                    if (rest is null || restTier > selectionTier || committed.Count + 1 + rest.Count > selection.Count) continue;
                    committed.Add(source.Card);
                    committedPool = pool;
                    selection = committed.Concat(rest).ToList();
                    break;
                }
            }
            candidates = everyCandidate;
            pool = floating;
            return selection;
        }

        // #3949 — the fewest sources when some abilities that cost mana are
        // used: their cost is paid by the others (CostedPlans).
        List<ICard>? SelectWithManaCosts()
        {
            if (withManaCosts.Count == 0) return null;
            var cards = candidates.Select(c => c.Card)
                .Concat(withManaCosts.Where(w => w.Free.Count == 0).Select(w => w.Card)).ToList();
            var options = cards.Select(card =>
            {
                var free = candidates.FirstOrDefault(c => ReferenceEquals(c.Card, card)).Abilities ?? Array.Empty<IManaAbility>();
                var costs = withManaCosts.FirstOrDefault(w => ReferenceEquals(w.Card, card)).CostsMana ?? Array.Empty<IManaAbility>();
                return (IReadOnlyList<IManaAbility>)free.Concat(costs).ToList();
            }).ToList();
            List<ICard>? fewest = null;
            // #4094 — the abilities' costs are paid only from mana with no
            // restriction; mana restricted to the spell pays the spell.
            var unrestricted = payer.SpendablePool(ManaSpendContext.None);
            var spellOnly = ManaCost.FromPool(RestrictedPart(pool, unrestricted));
            foreach (var plan in CostedPlans(options, cost, everySource: false, spellOnly))
            {
                if (plan.Costed.Count == 0) continue;
                if (fewest is not null && plan.Costed.Count + plan.SpellOnly.Count >= fewest.Count) continue;
                foreach (var target in plan.Targets)
                {
                    if (FewestSourcesThatPay(plan.RestOptions, unrestricted, target) is not { } picks) continue;
                    var chosen = picks.Select(i => cards[plan.Rest[i]]).Concat(plan.SpellOnly.Select(f => cards[f.Source]))
                        .Concat(plan.Costed.Select(c => cards[c.Source])).ToList();
                    if (fewest is null || chosen.Count < fewest.Count) fewest = chosen;
                }
            }
            return fewest;
        }

        List<ICard>? SelectFor(ManaCost cost)
        {
            // Colored shortfall after the floating pool absorbs what it can.
            int needW = Math.Max(0, cost.White - pool.White);
            int needU = Math.Max(0, cost.Blue  - pool.Blue);
            int needB = Math.Max(0, cost.Black - pool.Black);
            int needR = Math.Max(0, cost.Red   - pool.Red);
            int needG = Math.Max(0, cost.Green - pool.Green);

            // Generic still needed after the pool's leftover (the floating mana
            // not consumed by colored pips) is applied. CanPay already short-
            // circuits the all-from-pool case at the call site, but compute the
            // generic shortfall precisely so we don't over-select sources.
            int poolUsedForColored =
                Math.Min(pool.White, cost.White) + Math.Min(pool.Blue, cost.Blue) +
                Math.Min(pool.Black, cost.Black) + Math.Min(pool.Red, cost.Red) +
                Math.Min(pool.Green, cost.Green);
            // CR 107.4c / 106.1b — a {C} pip (a tagged subset of Generic) is paid
            // only with colorless mana: floating colorless first, then a source
            // that makes it. Without this step the generic pick could take
            // coloured sources for it, and the final check then failed for a
            // payable cost (Kozilek's Command, Glaring Fleshraker).
            int poolUsedForColorless = Math.Min(pool.Colorless, cost.Colorless);
            int needC = cost.Colorless - poolUsedForColorless;
            int poolLeftoverForGeneric = pool.Total - poolUsedForColored - poolUsedForColorless;
            int needGeneric = Math.Max(0, cost.Generic - cost.Colorless - poolLeftoverForGeneric);

            var selected = Greedy();
            if (selected != null)
            {
                var greedyOptions = selected
                    .Select(card => candidates.First(c => ReferenceEquals(c.Card, card)).Abilities)
                    .ToList();
                if (AssignAbilities(greedyOptions, pool, cost) == null) selected = null;
            }

            // The greedy pick is first-fit: it can take a dual land for the
            // wrong colour and then find nothing for the other (issue 3597).
            // When it fails, search for the fewest sources that can pay.
            selected ??= FewestSourcesThatPay(candidates.Select(c => c.Abilities).ToList(), pool, cost)
                ?.Select(i => candidates[i].Card).ToList();
            return selected;

            // The tuned first pick: each coloured pip, then generic, first fit.
            List<ICard>? Greedy()
            {
                var selected = new List<ICard>();
                var used = new HashSet<ICard>();

                // Colored mana a selected source produced BEYOND the colored pip it was
                // chosen for. Generic accepts any mana (CR 106.1c), so this over-yield
                // is banked and applied against the remaining generic before any extra
                // source is tapped.
                int surplusForGeneric = 0;

                // 1) Satisfy each needed colored pip with a source that can produce it,
                // using PER-SOURCE per-color accounting (CR 605 / 106.1c): a source
                // whose ability adds N of the needed color covers N pips with ONE tap.
                // The earlier per-UNIT loop tapped one source per colored pip, so a
                // {G}{G} source neither covered {G}{G} alone (under-select → auto-pay
                // failed for a payable cost) NOR avoided a second tap when a spare
                // source existed (over-select → surplus floated). This mirrors the
                // generic greedy-pack fix (residual (c)) on the colored axis. Any
                // over-yield (a {G}{G} source used for a single {G} pip) spills into
                // surplusForGeneric so the leftover pays a generic unit instead of
                // floating.
                bool TrySelectFor(Func<ManaCost, int> colorOf, int count)
                {
                    int remaining = count;
                    while (remaining > 0)
                    {
                        var pick = candidates.FirstOrDefault(c =>
                            !used.Contains(c.Card) &&
                            c.Abilities.Any(a => colorOf(a.ManaGenerated) > 0));
                        if (pick.Card == null) return false;
                        used.Add(pick.Card);
                        selected.Add(pick.Card);
                        // The source's contribution to THIS color is the largest single-
                        // ability yield of that color (pick the most-paying option).
                        int yield = pick.Abilities.Max(a => colorOf(a.ManaGenerated));
                        // Cap the color credit at what's still needed; bank the rest of
                        // the source's TOTAL output (colored over-yield + any colorless
                        // riders) as generic-payable surplus.
                        int applied = Math.Min(yield, remaining);
                        remaining -= applied;
                        int total = pick.Abilities.Max(a => a.ManaGenerated.TotalValue);
                        surplusForGeneric += Math.Max(0, total - applied);
                    }
                    return true;
                }

                if (!TrySelectFor(m => m.White, needW)) return null;
                if (!TrySelectFor(m => m.Blue,  needU)) return null;
                if (!TrySelectFor(m => m.Black, needB)) return null;
                if (!TrySelectFor(m => m.Red,   needR)) return null;
                if (!TrySelectFor(m => m.Green, needG)) return null;
                if (!TrySelectFor(m => m.Colorless, needC)) return null;

                // 2) Cover the remaining generic with any unused untapped source.
                // CR 106.1c — generic can be paid with mana of ANY type, so a single
                // multi-mana source (Sol Ring's {C}{C}, Mind Stone-class rocks, the
                // ritual lands) covers as many generic units as its total output. Use
                // PER-SOURCE accounting: subtract each selected source's full output
                // from the remaining generic before selecting the next. The earlier
                // per-UNIT loop tapped one source per generic point, so a 2-output
                // source still pulled a second land and floated the surplus (cosmetic
                // tap-waste; deferral mana-payment-over-select residual (c)). The
                // colored-pick over-yield banked above is consumed FIRST, so a single
                // {G}{G} source pays both the {G} pip AND a generic unit of {1}{G}.
                int remainingGeneric = Math.Max(0, needGeneric - surplusForGeneric);
                while (remainingGeneric > 0)
                {
                    var pick = candidates.FirstOrDefault(c => !used.Contains(c.Card));
                    if (pick.Card == null) return null;
                    used.Add(pick.Card);
                    selected.Add(pick.Card);
                    // A source's generic contribution is its largest single-ability
                    // total output (every option pays generic; pick the most-paying
                    // one). At least 1, so a zero-total guard can't loop forever.
                    int output = pick.Abilities.Max(a => a.ManaGenerated.TotalValue);
                    remainingGeneric -= Math.Max(1, output);
                }

                return selected;
            }
        }
    }

    /// <summary>
    /// The most states <see cref="SearchPayment"/> visits for one cost before
    /// it gives up. A state is how much of the cost the floating pool plus
    /// the mana picked so far covers (<see cref="PaymentTarget"/>), so the
    /// number of states per source is fixed by the cost, not by the board:
    /// {2}{W}{U}{B}{R}{G} has at most 96, and 25 sources visit at most 25
    /// times that.
    /// Over budget, the search answers "no automatic payment": auto-pay then
    /// declines and the player chooses the sources at the mana prompt.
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

    /// <summary>
    /// CR 601.2g-h / 605.3a — choose one mana ability per source so that the
    /// floating pool plus every source's mana can pay <paramref name="cost"/>.
    /// A search, not first-fit: a W/U dual offered before a Plains must make
    /// {U} for {W}{U} (issue 3597). Null when no assignment pays, or when the
    /// search exceeds <see cref="SearchStateBudget"/>.
    /// </summary>
    internal static IManaAbility[]? AssignAbilities(
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaPool pool, ManaCost cost)
    {
        int[]? picks = null;
        var outputs = Outputs(options);
        foreach (var plain in cost.HybridResolutions())
        {
            picks = SearchPayment(outputs, pool, plain, everySource: true, out _);
            if (picks != null) break;
        }
        if (picks == null) return null;
        var abilities = new IManaAbility[options.Count];
        for (var i = 0; i < options.Count; i++) abilities[i] = options[i][picks[i]];
        return abilities;
    }

    /// <summary>
    /// The smallest set of sources (indices into <paramref name="options"/>)
    /// that, with the floating pool, can pay <paramref name="cost"/>; null
    /// when even all of them cannot, or when the search exceeds
    /// <see cref="SearchStateBudget"/>. Used when the greedy auto-tap pick
    /// fails. It finds a payment with the fewest sources; it does not try to
    /// keep particular lands untapped.
    /// </summary>
    internal static IReadOnlyList<int>? FewestSourcesThatPay(
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaPool pool, ManaCost cost)
    {
        if (pool.CanPay(cost)) return Array.Empty<int>();
        // CR 107.4e — the fewest sources over every way to pay the hybrid pips.
        List<int>? best = null;
        var outputs = Outputs(options);
        foreach (var plain in cost.HybridResolutions())
        {
            var picks = SearchPayment(outputs, pool, plain, everySource: false, out _);
            if (picks == null) continue;
            var chosen = new List<int>();
            for (var i = 0; i < picks.Length; i++)
            {
                if (picks[i] >= 0) chosen.Add(i);
            }
            if (best is null || chosen.Count < best.Count) best = chosen;
        }
        return best;
    }

    /// <summary>
    /// Forward search over the sources, one at a time. A state is how much of
    /// the cost the floating pool plus the outputs picked so far cover
    /// (<see cref="PaymentTarget"/>); two different picks that cover the same
    /// are the same state, which keeps the search small and fixed by the cost
    /// rather than by the board. For each state the fewest sources used to
    /// reach it is kept.
    /// Returns, per source, the index of the chosen ability, or -1 when the
    /// source is not used (only when <paramref name="everySource"/> is false);
    /// null when nothing pays or the budget is exceeded.
    /// </summary>
    /// <summary>
    /// CR 601.2g-h — can <paramref name="cost"/> be paid from the floating
    /// <paramref name="pool"/> plus one output of each source (each source
    /// listed as the outputs it can choose between)? The same bounded search
    /// auto-pay uses; the legal-action hints call it for every card in hand.
    /// </summary>
    internal static bool CanPayFrom(ManaPool pool, IReadOnlyList<IReadOnlyList<ManaCost>> outputs, ManaCost cost) =>
        CheckPayFrom(pool, outputs, cost) == PaymentCheck.Pays;

    /// <summary>
    /// As <see cref="CanPayFrom"/>, but tells "cannot pay" apart from
    /// "unknown": a search that exceeds its budget has not shown the cost is
    /// unpayable, and a caller deciding whether to offer a card must not read
    /// it as "cannot pay" (issue 3611).
    /// </summary>
    internal static PaymentCheck CheckPayFrom(ManaPool pool, IReadOnlyList<IReadOnlyList<ManaCost>> outputs, ManaCost cost)
    {
        if (pool.CanPay(cost)) return PaymentCheck.Pays;
        // CR 107.4e — payable when one way to pay the hybrid pips is.
        var unknown = false;
        foreach (var plain in cost.HybridResolutions())
        {
            if (SearchPayment(outputs, pool, plain, everySource: true, out var overBudget) != null) return PaymentCheck.Pays;
            unknown |= overBudget;
        }
        return unknown ? PaymentCheck.Unknown : PaymentCheck.CannotPay;
    }

    private static IReadOnlyList<IReadOnlyList<ManaCost>> Outputs(IReadOnlyList<IReadOnlyList<IManaAbility>> options) =>
        options.Select(o => (IReadOnlyList<ManaCost>)o.Select(a => a.ManaGenerated).ToList()).ToList();

    private static int[]? SearchPayment(
        IReadOnlyList<IReadOnlyList<ManaCost>> options, ManaPool pool, ManaCost cost, bool everySource,
        out bool overBudget)
    {
        overBudget = false;
        LastSearchStates = 0;
        var budget = EffectiveSearchBudget;
        var target = new PaymentTarget(cost);
        var start = target.Start(pool);

        // Infeasible at a glance: even every source at its largest output
        // cannot reach the total, or a colour's (or {C}'s) pips.
        if (!target.Reachable(pool, options)) return null;

        var current = new Dictionary<long, int> { [start] = 0 };
        var parents = new List<Dictionary<long, (long Prev, int Option)>>(options.Count);
        var visited = 1;
        for (var i = 0; i < options.Count; i++)
        {
            var next = new Dictionary<long, int>();
            var parent = new Dictionary<long, (long, int)>();
            foreach (var (state, used) in current)
            {
                var seen = new HashSet<long>();
                for (var o = 0; o < options[i].Count; o++)
                {
                    var reached = target.Add(state, options[i][o]);
                    if (!seen.Add(reached)) continue;
                    Relax(reached, used + 1, state, o);
                }
                if (!everySource) Relax(state, used, state, -1);
            }
            next = target.Frontier(next);
            visited += next.Count;
            LastSearchStates = visited;
            if (visited > budget)
            {
                overBudget = true;
                return null;
            }
            parents.Add(parent);
            current = next;

            void Relax(long reached, int count, long from, int option)
            {
                if (next.TryGetValue(reached, out var best) && best <= count) return;
                next[reached] = count;
                parent[reached] = (from, option);
            }
        }

        long? end = null;
        var fewest = int.MaxValue;
        foreach (var (state, used) in current)
        {
            if (used < fewest && target.Pays(state))
            {
                end = state;
                fewest = used;
            }
        }
        if (end is not { } at) return null;

        var picks = new int[options.Count];
        for (var i = options.Count - 1; i >= 0; i--)
        {
            var (prev, option) = parents[i][at];
            picks[i] = option;
            at = prev;
        }
        return picks;
    }

    /// <summary>
    /// The mana a cost needs, and a compact form of "mana available" for it:
    /// how many of each pip (W, U, B, R, G, {C}) are already covered, plus how
    /// much other mana is left for the generic part, packed into a long. Mana
    /// of a colour first covers that colour's pips and only the rest counts
    /// toward generic; that is never worse (CR 106.1c: any mana pays generic;
    /// CR 107.4c: only colorless pays {C}). Every counter is capped at what
    /// the cost can use, so the number of states depends on the cost alone:
    /// at most (pips of each kind + 1) multiplied together, times (generic + 1).
    /// </summary>
    private sealed class PaymentTarget
    {
        private const int Pips = 6;
        private readonly int[] _need;
        private readonly int _generic;

        public PaymentTarget(ManaCost cost)
        {
            _need = new[] { cost.White, cost.Blue, cost.Black, cost.Red, cost.Green, cost.Colorless };
            _generic = cost.Generic - cost.Colorless;
        }

        private static int[] Counters(ManaPool p) =>
            new[] { p.White, p.Blue, p.Black, p.Red, p.Green, p.Colorless, p.Generic - p.Colorless };

        private static int[] Counters(ManaCost m) =>
            new[] { m.White, m.Blue, m.Black, m.Red, m.Green, m.Colorless, m.Generic - m.Colorless };

        public long Start(ManaPool pool) => Add(0, Counters(pool));

        public long Add(long state, ManaCost mana) => Add(state, Counters(mana));

        private long Add(long state, int[] mana)
        {
            var covered = Unpack(state, out var spare);
            for (var k = 0; k < Pips; k++)
            {
                var credit = Math.Min(_need[k] - covered[k], mana[k]);
                covered[k] += credit;
                spare += mana[k] - credit;
            }
            spare += mana[Pips];
            return Pack(covered, Math.Min(spare, _generic));
        }

        private static long Pack(int[] covered, int spare)
        {
            long key = spare;
            for (var k = 0; k < Pips; k++) key |= (long)covered[k] << (8 * (k + 1));
            return key;
        }

        private static int[] Unpack(long key, out int spare)
        {
            spare = (int)(key & 0xFF);
            var covered = new int[Pips];
            for (var k = 0; k < Pips; k++) covered[k] = (int)((key >> (8 * (k + 1))) & 0xFF);
            return covered;
        }

        /// <summary>
        /// Drop every state another state beats: covers at least as much of
        /// every pip and of the generic part, with no more sources. Whatever
        /// the dropped state can still reach, the better one can too, with no
        /// more sources, so the answer and the fewest-sources count are
        /// unchanged while the search stays small.
        /// </summary>
        public Dictionary<long, int> Frontier(Dictionary<long, int> states)
        {
            if (states.Count <= 1) return states;
            var ordered = states
                .Select(kv => (Key: kv.Key, Used: kv.Value, Covered: Unpack(kv.Key, out var spare), Spare: spare))
                .OrderBy(s => s.Used)
                .ThenByDescending(s => s.Covered.Sum() + s.Spare)
                .ToList();
            var kept = new List<(long Key, int Used, int[] Covered, int Spare)>();
            foreach (var s in ordered)
            {
                var beaten = false;
                foreach (var k in kept)
                {
                    if (k.Used > s.Used || k.Spare < s.Spare) continue;
                    var all = true;
                    for (var i = 0; i < Pips && all; i++) all = k.Covered[i] >= s.Covered[i];
                    if (all) { beaten = true; break; }
                }
                if (!beaten) kept.Add(s);
            }
            if (kept.Count == states.Count) return states;
            var frontier = new Dictionary<long, int>(kept.Count);
            foreach (var k in kept) frontier[k.Key] = k.Used;
            return frontier;
        }

        public bool Pays(long state)
        {
            var covered = Unpack(state, out var spare);
            for (var k = 0; k < Pips; k++)
            {
                if (covered[k] < _need[k]) return false;
            }
            return spare >= _generic;
        }

        /// <summary>Could the sources reach the cost at all, each at its
        /// largest output of every colour and in total? A necessary
        /// condition only; false means no payment exists.</summary>
        public bool Reachable(ManaPool pool, IReadOnlyList<IReadOnlyList<ManaCost>> options)
        {
            var best = Counters(pool).Select(v => (long)v).ToArray();
            long total = pool.Total;
            foreach (var source in options)
            {
                if (source.Count == 0) continue;
                var counters = source.Select(Counters).ToList();
                for (var k = 0; k < Pips; k++) best[k] += counters.Max(c => c[k]);
                total += source.Max(a => a.TotalValue);
            }
            for (var k = 0; k < Pips; k++)
            {
                if (best[k] < _need[k]) return false;
            }
            return total >= _need.Sum() + _generic;
        }
    }
    /// <summary>
    /// CR 702.44b — overload that also reports the distinct colors of
    /// mana actually spent on this payment. "Spent" = the colored portion
    /// of the player's pool that was consumed (colored pips + colored
    /// mana used to cover generic), computed by diffing pool-before-spend
    /// (pre-existing-floating-mana + mana produced by tapped sources)
    /// against pool-after-spend. Empty when payment failed OR when no
    /// colored mana was spent (e.g. paying {2} entirely from generic
    /// floating mana). Order is deterministic WUBRG to match the engine's
    /// canonical color iteration order.
    /// </summary>
    public bool Pay(
        Player payer,
        ManaCost cost,
        ManaPayment payment,
        out IReadOnlyList<ValueObjects.ManaColor> colorsSpent) =>
        Pay(payer, cost, payment, out colorsSpent, out _);

    /// <summary>
    /// Mana-provenance overload that reports BOTH the distinct colors spent
    /// (<paramref name="colorsSpent"/>, the Sunburst / CR 702.44b set) AND
    /// the per-color spent <em>count</em> (<paramref name="colorCounts"/>),
    /// preserving multiplicity so an intervening-if can tell "{R}{R} spent"
    /// from "{R}{G} spent" (the hybrid Elemental Incarnation family). The
    /// distinct set is exactly the count ledger collapsed to "> 0", so a
    /// caller that stamps the counts onto the card
    /// (<see cref="Cards.Card.SetPendingCastColorCounts"/>) gets the distinct
    /// set derived for free. Both are empty when payment failed or no colored
    /// mana was spent (e.g. {2} paid entirely from generic floating mana).
    /// Counts are keyed by color; only positive counts appear.
    /// </summary>
    public bool Pay(
        Player payer,
        ManaCost cost,
        ManaPayment payment,
        out IReadOnlyList<ValueObjects.ManaColor> colorsSpent,
        out IReadOnlyDictionary<ValueObjects.ManaColor, int> colorCounts) =>
        Pay(payer, cost, payment, spentOn: null, spendAsAnyColor: false, out colorsSpent, out colorCounts);

    /// <summary>
    /// Slot-level mana-provenance overload (CR 106.4 — deferral #1). Identical
    /// to the count-reporting overload, but additionally consumes the payer's
    /// per-color <see cref="Majik.Core.Mana.ManaProvenanceSlot"/> ledger by the
    /// same per-color spent counts and fires each consumed slot's
    /// <see cref="Majik.Core.Mana.ManaProvenanceSlot.OnSpent"/> reaction with
    /// <paramref name="spentOn"/> — the object the mana was spent on (the cast
    /// card for a spell, or <c>null</c> for an ability-activation context).
    /// This is the "if THAT mana (from this specific source) is spent on THIS
    /// spell" mechanism: a card stamps its produced mana with a reaction
    /// (Arena of Glory's exert → grant haste to a creature spell), and the
    /// reaction fires precisely when one of its tagged units pays a cost —
    /// strictly per-pip, not "the first spell after the source resolved".
    /// </summary>
    public bool Pay(
        Player payer,
        ManaCost cost,
        ManaPayment payment,
        Cards.ICard? spentOn,
        out IReadOnlyList<ValueObjects.ManaColor> colorsSpent,
        out IReadOnlyDictionary<ValueObjects.ManaColor, int> colorCounts) =>
        Pay(payer, cost, payment, spentOn, spendAsAnyColor: false, out colorsSpent, out colorCounts);

    /// <summary>
    /// Full overload — slot-level provenance (CR 106.4, deferral #1) PLUS the
    /// CR 609.4b "spend mana as though it were mana of any color" permission
    /// (deferral: spend-mana-as-any-color-permission). When
    /// <paramref name="spendAsAnyColor"/> is set, the cost's colored pips are
    /// folded into generic (<see cref="ManaCost.WithColoredFoldedToGeneric"/>)
    /// for every color-sensitive step — the per-source greedy ability pick, the
    /// payability simulation and the real spend — so any color of mana (or
    /// generic) qualifies. The Sunburst colors-spent / count ledger is computed
    /// from the actual per-color pool delta, so it still reports the true
    /// colors of mana consumed (unaffected by the permission).
    /// </summary>
    public bool Pay(
        Player payer,
        ManaCost cost,
        ManaPayment payment,
        Cards.ICard? spentOn,
        bool spendAsAnyColor,
        out IReadOnlyList<ValueObjects.ManaColor> colorsSpent,
        out IReadOnlyDictionary<ValueObjects.ManaColor, int> colorCounts)
    {
        colorsSpent = Array.Empty<ValueObjects.ManaColor>();
        colorCounts = new Dictionary<ValueObjects.ManaColor, int>();
        if (payer == null) throw new ArgumentNullException(nameof(payer));
        if (cost == null) throw new ArgumentNullException(nameof(cost));
        if (payment == null) throw new ArgumentNullException(nameof(payment));

        // CR 107.4f / 601.2h — each Phyrexian pip is paid with mana of its
        // colour or 2 life: the split the player chose, or (left to the
        // payment) the one with the least life these sources can pay. The mana
        // part is paid as a plain cost, then the life (CR 119.4). Nothing is
        // paid when no split can be.
        if (cost.PhyrexianPips.Count > 0)
        {
            var splitSpend = spentOn != null ? ManaSpendContext.ForSpell(new Mana.ProspectiveSpell(spentOn, payer)) : ManaSpendContext.None;
            var splitMatch = spendAsAnyColor ? cost.WithColoredFoldedToGeneric() : cost;
            if (PickAbilities(payer, splitMatch, payment, splitSpend, out var lifePips) is null) return false;
            var plainCost = cost.PayPhyrexian(lifePips);
            if (!Pay(payer, plainCost, payment with { PhyrexianLife = null }, spentOn, spendAsAnyColor, out colorsSpent, out colorCounts))
                return false;
            PayPhyrexianLife(payer, 2 * lifePips.Count);
            return true;
        }

        // CR 609.4b — under a "spend as though any color" permission the colored
        // pips become color-agnostic generic requirements. Fold once; all the
        // color-sensitive steps below (greedy ability pick, payability sim,
        // actual PayMana) consume this relaxed cost. The Sunburst delta uses
        // the player's pool buckets, so the reported colors-spent stay accurate.
        var matchCost = spendAsAnyColor ? cost.WithColoredFoldedToGeneric() : cost;

        // CR 106.4 — pick each source's ability under the spell's spend: a
        // source with restricted and unrestricted abilities (Delighted
        // Halfling's {C} beside its legendary-only colours) pays a generic pip
        // with the unrestricted one (#3673). The spell is probed, not cast.
        var spellContext = spentOn != null ? new Mana.ProspectiveSpell(spentOn, payer) : null;
        var spend = spellContext != null ? ManaSpendContext.ForSpell(spellContext) : ManaSpendContext.None;
        var abilities = PickAbilities(payer, matchCost, payment, spend);
        if (abilities is null) return false;
        var produced = abilities.Select(ab => ab.ManaGenerated).ToList();
        // #3949 — an ability that costs mana pays it from the pool as it is activated.
        if (PoolAfter(payer.ManaPool, payer.SpendablePool(ManaSpendContext.None), abilities) is not { } simulated) return false;

        // CR 106.4 — spend-restriction gate. Some mana carries a "spend this
        // mana only to cast a creature spell" (Ancient Ziggurat), "…of the
        // chosen type" (Cavern of Souls), or "…on Eldrazi spells" (Eldrazi
        // Temple) rider. Such a unit is UNAVAILABLE to pay this cost unless
        // the object being paid for (spentOn) satisfies the restriction. The
        // pool buckets colour counts, so the per-slot restriction lives in the
        // provenance ledger (existing floating slots) plus the produced mana of
        // any restricted ability in THIS payment. Recompute payability with the
        // blocked colored units removed; if it no longer covers the cost,
        // reject atomically (nothing has been tapped yet).
        var blockedW = CountBlocked(payer, abilities, ValueObjects.ManaColor.White, spellContext);
        var blockedU = CountBlocked(payer, abilities, ValueObjects.ManaColor.Blue, spellContext);
        var blockedB = CountBlocked(payer, abilities, ValueObjects.ManaColor.Black, spellContext);
        var blockedR = CountBlocked(payer, abilities, ValueObjects.ManaColor.Red, spellContext);
        var blockedG = CountBlocked(payer, abilities, ValueObjects.ManaColor.Green, spellContext);
        // CR 106.1b — colorless ({C}) restricted units (Karn, Legacy Reforged's
        // "can't be spent to cast nonartifact spells") live in the Generic
        // pool bucket. Count + withhold them from Generic the same way.
        var blockedC = CountBlocked(payer, abilities, ValueObjects.ManaColor.Colorless, spellContext);
        var hasBlocked = blockedW + blockedU + blockedB + blockedR + blockedG + blockedC > 0;
        if (hasBlocked)
        {
            var spendable = simulated.RemoveColored(
                white: blockedW, blue: blockedU, black: blockedB,
                red: blockedR, green: blockedG, colorless: blockedC);
            var (_, canPaySpendable) = spendable.Pay(matchCost);
            if (!canPaySpendable)
            {
                return false;
            }
        }

        // Snapshot the player's pool BEFORE we tap producers + pay, so
        // we can diff the colored buckets post-spend to compute Sunburst-
        // style "colors of mana spent" (CR 702.44b). Pool-before-spend +
        // produced mana = pool-with-sources; subtract pool-after-pay to
        // get the actually-consumed delta per color.
        var poolBefore = payer.ManaPool;

        // Commit: tap each source through the same funnel a manual activation
        // uses (CR 605): it adds the mana the ability actually produced, stamped
        // with its spend restriction / provenance (CR 106.4), and publishes
        // ManaAbilityActivatedEvent so "tapped for mana" triggers fire for
        // auto-paid mana too. Then pay.
        for (var i = 0; i < abilities.Count; i++)
        {
            // #3949 — an ability that costs mana was judged before the mana for
            // it was made; if it still cannot be activated, the payment fails
            // here (the mana made so far stays, CR 732.1, as below).
            if (abilities[i].ExtraCost?.Mana is not null && !SafeCanActivate(abilities[i])) return false;
            produced[i] = Services.ManaAbilityActivator.Produce(abilities[i], payer, _eventBus);
        }

        // CR 106.4 — withhold the blocked restricted colored mana from the pool
        // across the actual payment so the bucketed ManaPool.Pay (which has no
        // per-slot view and would otherwise greedily spend a restricted unit on
        // a generic pip) can only consume SPENDABLE mana. The withheld mana is
        // restored afterward and stays floating, its provenance slots intact.
        if (hasBlocked)
        {
            payer.WithholdColoredMana(blockedW, blockedU, blockedB, blockedR, blockedG, colorless: blockedC);
        }
        var ok = PayRiderManaFirst(payer, matchCost, spellContext);
        if (hasBlocked)
        {
            payer.RestoreColoredMana(blockedW, blockedU, blockedB, blockedR, blockedG, colorless: blockedC);
        }
        // Failure AFTER production (a dynamic ability produced less, or other,
        // than its preview): nothing is spent (PayMana is all-or-nothing), the
        // sources stay tapped, their mana and the earlier floating mana stay in
        // the pool, and their tapped-for-mana events have fired. The caller
        // reverses the cast. CR 732.1 — the payments are cancelled; reversing
        // the mana abilities is the player's option, so keeping the mana is a
        // legal outcome. Pinned by ManaPaymentFailureAfterProductionTests.
        if (!ok) return false;

        var poolAfter = payer.ManaPool;
        var availableW = poolBefore.White;
        var availableU = poolBefore.Blue;
        var availableB = poolBefore.Black;
        var availableR = poolBefore.Red;
        var availableG = poolBefore.Green;
        foreach (var p in produced)
        {
            availableW += p.White;
            availableU += p.Blue;
            availableB += p.Black;
            availableR += p.Red;
            availableG += p.Green;
        }
        // CR 702.44b — the per-color pool delta IS the multiplicity of that
        // color's mana spent (colored pips + colored mana used to cover
        // generic). The distinct set is just this ledger collapsed to "> 0".
        // Keep BOTH: counts preserve multiplicity so "{R}{R} was spent"
        // intervening-ifs (Vibrance / Wistfulness) can distinguish {R}{R}
        // from {R}{G}; the distinct list keeps Sunburst working unchanged.
        var counts = new Dictionary<ValueObjects.ManaColor, int>(5);
        var spent = new List<ValueObjects.ManaColor>(5);
        var deltaW = availableW - poolAfter.White;
        var deltaU = availableU - poolAfter.Blue;
        var deltaB = availableB - poolAfter.Black;
        var deltaR = availableR - poolAfter.Red;
        var deltaG = availableG - poolAfter.Green;
        if (deltaW > 0) { spent.Add(ValueObjects.ManaColor.White); counts[ValueObjects.ManaColor.White] = deltaW; }
        if (deltaU > 0) { spent.Add(ValueObjects.ManaColor.Blue);  counts[ValueObjects.ManaColor.Blue]  = deltaU; }
        if (deltaB > 0) { spent.Add(ValueObjects.ManaColor.Black); counts[ValueObjects.ManaColor.Black] = deltaB; }
        if (deltaR > 0) { spent.Add(ValueObjects.ManaColor.Red);   counts[ValueObjects.ManaColor.Red]   = deltaR; }
        if (deltaG > 0) { spent.Add(ValueObjects.ManaColor.Green); counts[ValueObjects.ManaColor.Green] = deltaG; }
        colorsSpent = spent;
        colorCounts = counts;

        // CR 106.4 — slot-level provenance (deferral #1). Consume the payer's
        // provenance ledger by exactly the per-color spent counts, firing each
        // tagged slot's OnSpent reaction with what the mana was spent on. The
        // pool delta is the multiplicity of mana spent of that color, so we
        // pop that many matching slots FIFO — untagged spends pop nothing, and
        // a slot's reaction (e.g. Arena of Glory's haste grant) fires only
        // when one of its units actually paid.
        if (deltaW > 0) payer.ConsumeProvenanceSlotsOnSpend(ValueObjects.ManaColor.White, deltaW, spentOn);
        if (deltaU > 0) payer.ConsumeProvenanceSlotsOnSpend(ValueObjects.ManaColor.Blue,  deltaU, spentOn);
        if (deltaB > 0) payer.ConsumeProvenanceSlotsOnSpend(ValueObjects.ManaColor.Black, deltaB, spentOn);
        if (deltaR > 0) payer.ConsumeProvenanceSlotsOnSpend(ValueObjects.ManaColor.Red,   deltaR, spentOn);
        if (deltaG > 0) payer.ConsumeProvenanceSlotsOnSpend(ValueObjects.ManaColor.Green, deltaG, spentOn);

        // CR 107.4c — colorless ({C}) mana now lives in its own pool bucket and
        // its provenance slots (Karn, Legacy Reforged) track it. The colorless
        // delta is the number of colorless-bucket units the payment consumed;
        // pop that many Colorless slots FIFO that the spend satisfies, firing
        // their reactions. Untagged colorless spends pop nothing (no slots). The
        // withheld restricted colorless (blockedC) was held back across PayMana,
        // so a nonartifact spell never consumes Karn's {C} here.
        var availableColorless = poolBefore.Colorless + produced.Sum(p => p.Colorless);
        var deltaC = availableColorless - poolAfter.Colorless;
        if (deltaC > 0) payer.ConsumeProvenanceSlotsOnSpend(ValueObjects.ManaColor.Colorless, deltaC, spentOn);

        return true;
    }

    /// <summary>CR 107.4f / 119.4 — pay the life for Phyrexian pips: life
    /// loss through <see cref="Player.LoseLife"/>, published as a cost
    /// (<see cref="Majik.Core.Events.LifePaidEvent"/>) as
    /// <see cref="PayLifeCost"/> does.</summary>
    private void PayPhyrexianLife(Player payer, int life)
    {
        if (life <= 0) return;
        payer.LoseLife(life);
        _eventBus?.Publish(new Majik.Core.Events.LifePaidEvent(payer, life, wasCost: true));
    }

    /// <summary>
    /// CR 106.4 — count the units of <paramref name="color"/> that are
    /// UNAVAILABLE for the current payment because they carry a spend-
    /// restriction the spell being cast (<paramref name="spell"/>, null for a
    /// non-spell context) does not satisfy. Two sources contribute:
    /// <list type="number">
    /// <item>floating mana already in the payer's provenance ledger
    /// (e.g. mana floated via a Cavern of Souls ability earlier this step);</item>
    /// <item>mana about to be produced by the <paramref name="abilities"/>
    /// tapped for THIS payment (e.g. Ancient Ziggurat's any-color ability) —
    /// not yet in the ledger at gate time, so counted from the ability's
    /// <see cref="Abilities.ManaAbility.SpendRestriction"/> + its generated
    /// colored amount.</item>
    /// </list>
    /// Generic mana is never restricted, so only WUBRG colors are counted.
    /// </summary>
    private static int CountBlocked(
        Player payer,
        IReadOnlyList<IManaAbility> abilities,
        ValueObjects.ManaColor color,
        Spells.ISpell? spell)
    {
        var blocked = 0;

        // (1) Already-floating restricted slots that don't satisfy the spell.
        foreach (var slot in payer.ManaProvenance)
        {
            if (slot.Color == color && slot.Restriction != null && !slot.CanSpendOn(spell))
            {
                blocked++;
            }
        }

        // (2) About-to-be-produced restricted units from this payment.
        foreach (var ab in abilities)
        {
            var restriction = (ab as Abilities.ManaAbility)?.SpendRestriction;
            if (restriction == null || restriction.SatisfiedBy(spell))
            {
                continue;
            }
            var produced = ab.ManaGenerated;
            blocked += color switch
            {
                ValueObjects.ManaColor.White => produced.White,
                ValueObjects.ManaColor.Blue => produced.Blue,
                ValueObjects.ManaColor.Black => produced.Black,
                ValueObjects.ManaColor.Red => produced.Red,
                ValueObjects.ManaColor.Green => produced.Green,
                // CR 107.4c — colorless {C} mana now lives in its own bucket.
                ValueObjects.ManaColor.Colorless => produced.Colorless,
                _ => 0,
            };
        }

        return blocked;
    }
}

/// <summary>The answer of a bounded payment search (issue 3611).</summary>
internal enum PaymentCheck
{
    /// <summary>An assignment of the sources pays the cost.</summary>
    Pays,

    /// <summary>No assignment pays the cost.</summary>
    CannotPay,

    /// <summary>The search exceeded its state budget before it could tell.</summary>
    Unknown,
}

/// <summary>Reported (contained) when the payment search could not decide whether a card is affordable.</summary>
public sealed class PaymentSearchBudgetExceededException(string message) : Exception(message);
