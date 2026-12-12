using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// CR 601.2g, 605.3a — the mana a player could make now: each untapped
/// permanent with the mana abilities they could activate. The one answer to
/// "can this mana be paid", for the offer (a dry run), the stages and
/// <see cref="Payment.IsPayable"/>. Read once and asked about many costs: a
/// priority's offer prices a whole hand against one board.
/// </summary>
internal sealed class ManaAvailability
{
    // An optional sequence uses a finite announced count. This
    // ceiling is for X hints and bot choices when a repeatable source can
    // replenish its own activation price. Fixed costs still use their demand.
    private const int RepeatableManaXCeiling = 256;
    private readonly Player _payer;
    private readonly PaymentContext _context;
    private List<Source>? _sources;
    private ManaCounts[][]? _unrestrictedTaps;

    public ManaAvailability(PaymentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _payer = context.Payer;
    }

    /// <summary>The available abilities of a source, with its outputs cached for this offer.</summary>
    private sealed record Source(ICard Card, IReadOnlyList<IManaAbility> Abilities)
    {
        private IReadOnlyList<IManaAbility>? _outputs;

        internal IReadOnlyList<IManaAbility> Outputs(int demand) =>
            Card.Controller?.Game?.Services.Triggers.HasManaAdded == true
                ? Abilities.SelectMany(a => ProjectedManaAbility.For(a, null, demand: demand)).ToArray()
                : _outputs ??= Abilities.SelectMany(a => ProjectedManaAbility.For(a, null)).ToArray();

        /// <summary>CR 106.4 — this source with only the abilities whose mana
        /// <paramref name="spend"/> may spend; null when none is left.</summary>
        public Source? For(ManaSpendContext spend, int demand)
        {
            // This snapshot prices all spells at one priority. The firings
            // belong to the board, while spending restrictions belong to a cost.
            var permitted = Outputs(demand).Where(a => !spend.Withholds(a)).Select(a => ProjectedManaAbility.ForSpend(a, spend)).ToList();
            return permitted.Count == 0 ? null : new Source(Card, permitted);
        }
    }

    private List<Source> Sources => _sources ??= Read();

    private List<Source> Read()
    {
        var list = new List<Source>();
        foreach (var card in Payment.ManaSources(_payer))
        {
            try
            {
                var abilities = Payment.AbilitiesOf(card, _context.Layers)
                    .Where(ManaPaymentResolver.CouldActivateInSequence)
                    // #4115 — a bot does not count a source that costs its last life.
                    .Where(a => !_payer.DeclinesLastLifeFor(a))
                    .ToList();
                if (abilities.Count > 0) list.Add(new Source(card, abilities));
            }
            // A card-supplied gate that throws leaves that source out, not the answer.
            catch (Exception ex)
            {
                EngineDiagnostics.ReportOnce(card, "ManaAvailability:source", ex,
                    $"The mana abilities of '{card.Name}' threw; it is not counted as a mana source");
            }
        }
        return list;
    }

    /// <summary>A colour-blind upper bound on mana for sizing X. The
    /// exact X still requires a legal ordered payment for its total cost.</summary>
    public int Potential
    {
        get
        {
            var available = Sources.Select(SourcePotential).ToArray();
            var finite = _payer.ManaPool.Total + available.Sum(a => a.Finite);
            return (int)Math.Min(int.MaxValue,
                available.Any(a => a.CanReplenishItself) ? Math.Max(finite, RepeatableManaXCeiling) : finite);
        }
    }

    private (long Finite, bool CanReplenishItself) SourcePotential(Source source)
    {
        var oneShot = source.Abilities.Where(a => !ManaPaymentState.MayRepeat(a)).ToList();
        var ordinary = oneShot.Where(a => a.TapsAsCost || a.CostSacrificesOnlyItsSource)
            .Select(Output).DefaultIfEmpty(0).Max();
        var tapping = oneShot.Where(a => a.TapsAsCost && !a.CostSacrificesOnlyItsSource && !ManaPaymentState.IsOpaque(a))
            .Select(Output).DefaultIfEmpty(0).Max();
        var taplessSacrifice = oneShot.Where(a => !a.TapsAsCost && a.CostSacrificesOnlyItsSource)
            .Select(Output).DefaultIfEmpty(0).Max();
        ordinary = Math.Max(ordinary, tapping + taplessSacrifice);
        var limited = oneShot.Where(a => !a.TapsAsCost && !a.CostSacrificesOnlyItsSource)
            .GroupBy(a => (ManaPaymentState.BaseAbility(a) as ManaAbility)?.OnceEachTurnLine)
            .Sum(group => group.Max(Output));
        var repeatable = source.Abilities.Where(ManaPaymentState.MayRepeat)
            .Select(a => (Cost: a.ExtraCost, Output: Output(a), Capacity: Capacity(a))).ToArray();
        var repeated = repeatable.GroupBy(a => a.Cost)
            .Sum(group => group.Max(a => (long)a.Output * (a.Capacity ?? 0)));
        return (ordinary + (long)limited + repeated, repeatable.Any(a => a.Output > 0 && a.Capacity is null));

        static int Output(IManaAbility ability) =>
            Math.Max(0, TriggeredMana.MaximumTotal(ability) - (ability.ExtraCost?.Mana?.CheapestTotal ?? 0));

        int? Capacity(IManaAbility ability)
        {
            var limits = new List<int>();
            var cost = ability.ExtraCost;
            if (cost is { Life: > 0, DamageToController: 0 })
                limits.Add(Math.Max(0, _payer.LifeTotal - (_payer.NeverPaysLastLifeForMana ? 1 : 0)) / cost.Life);
            if (cost is { Energy: > 0 }) limits.Add(_payer.EnergyCounters / cost.Energy);
            if (cost?.RemovedCounter is { } type && source.Card is Permanent permanent) limits.Add(permanent.Counters.Count(type));
            if (ManaPaymentState.SacrificeOf(ability) is { SacrificeCount: > 0 } sacrifice)
                limits.Add(sacrifice.EligiblePermanents(_payer).Count / sacrifice.SacrificeCount);
            if (cost?.Component is ITapChoiceCost tap)
                limits.Add(tap.EligibleToTap(_payer).Count / Math.Max(1, tap.Requirement.Count));
            if (cost?.Component is IChooseCardToDiscardCost discard) limits.Add(discard.EligibleDiscards(_payer).Count);
            if (cost?.Component is IChooseCardsCost { CardCount: > 0 } cards)
                limits.Add(cards.EligibleCards(_payer).Count / cards.CardCount);
            return limits.Count == 0 ? null : limits.Min();
        }
    }

    /// <summary>
    /// CR 601.2g-h — whether <paramref name="cost"/> can be paid under
    /// <paramref name="spend"/> from the floating pool and the sources, less
    /// <paramref name="excludedSource"/> and the
    /// context's excluded permanent. Coloured and {C} symbols are matched by
    /// the bounded search the payment uses, so a dual land is not spent on the
    /// wrong colour; a Phyrexian symbol is its colour or 2 life (CR 107.4f).
    /// </summary>
    public bool CanPayWithAnySource(ManaCost cost, ManaSpendContext spend, object? subject = null,
        ICard? excludedSource = null)
    {
        ArgumentNullException.ThrowIfNull(cost);
        cost = cost.ForPaymentBy(_payer);
        var pool = _payer.SpendablePool(spend);
        if (spend.ObjectCosts is not null) spend = spend.ReadEligibility(_payer);
        if (spend.HasReservations && !ManaPaymentState.Start(_payer).CanFinish(spend)) return false;
        if (pool.CanPay(cost)) return true;
        // Across a hand, unrestricted independent taps have the same outputs for
        // every spell. A witness from that subset is sufficient; a miss still
        // uses the complete ordered search, including filters and reserved objects.
        if (cost.PhyrexianPips.Count == 0 && !spend.HasTapChoices && excludedSource == null && _context.Exclude == null && spend is { Tapped: null, Taken: null, Attacking: null }
            && _payer.Game?.Services.Triggers.HasManaAdded != true)
        {
            _unrestrictedTaps ??= Sources.Select(s => s.Outputs(1)
                .Where(a => a.TapsAsCost && !a.HasAdditionalCost && !a.CostSacrificesOrDiscards
                    && !ManaPaymentState.NeedsTracking(a) && ProjectedManaAbility.IsUnrestricted(a))
                .Select(ProjectedManaAbility.CountsOf).Distinct().ToArray())
                .Where(group => group.Length != 0).ToArray();
            if (cost.HybridResolutions().Any(plain =>
                    ManaPaymentResolver.SearchPayment(_unrestrictedTaps, pool, plain) != null))
                return true;
        }
        var sources = Sources
            .Where(s => !ReferenceEquals(s.Card, _context.Exclude) && !ReferenceEquals(s.Card, excludedSource))
            .Select(s => s.For(spend, cost.MaximumManaPayment)).OfType<Source>().ToList();
        var options = sources.Select(s => s.Abilities).ToList();
        if (!options.Any(g => ManaPaymentState.CanUseMoreThanOnce(g) || g.Any(ManaPaymentState.HasVariableOutput)))
        {
            var capacity = pool.Total + sources.Sum(s => s.Abilities.Max(a => a.ManaGenerated.TotalValue));
            if (capacity < cost.CheapestTotal - cost.PhyrexianPips.Count) return false;
        }

        // CR 107.4f, 119.4: life for a Phyrexian pip is reserved before
        // spending any life on mana abilities.
        if (cost.PhyrexianPips.Count == 0)
            return ManaPaymentResolver.FindPayment(_payer.ManaPool, options, cost, spend,
                everySource: false, keepLastLife: _payer.NeverPaysLastLifeForMana) != null;
        return cost.PhyrexianSplits().Any(split =>
            Rules.LifePayment.CanPay(_payer, 2 * split.Count)
            && ManaPaymentResolver.FindPayment(_payer.ManaPool, options, cost.PayPhyrexian(split), spend,
                everySource: false, keepLastLife: _payer.NeverPaysLastLifeForMana, reservedLife: 2 * split.Count) != null);
    }
}
