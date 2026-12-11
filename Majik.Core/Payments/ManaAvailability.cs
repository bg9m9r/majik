using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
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
    private readonly Player _payer;
    private readonly PaymentContext _context;
    private List<Source>? _sources;

    public ManaAvailability(PaymentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _payer = context.Payer;
    }

    /// <summary>One untapped permanent's mana abilities (each source is used once).</summary>
    private sealed record Source(Permanent Permanent, IReadOnlyList<IManaAbility> Abilities)
    {
        private IReadOnlyList<IManaAbility>? _outputs;

        // #3949 — net of what an ability costs in mana (a Signet adds one).
        public int MaxTotal(Func<IManaAbility, int> output) =>
            Math.Max(0, Abilities.Max(a => output(a) - (a.ExtraCost?.Mana?.CheapestTotal ?? 0)));

        /// <summary>CR 106.4 — this source with only the abilities whose mana
        /// <paramref name="spend"/> may spend; null when none is left.</summary>
        public Source? For(ManaSpendContext spend, int demand)
        {
            // This snapshot prices all spells at one priority. The firings
            // belong to the board, while spending restrictions belong to a cost.
            var outputs = Permanent.Controller?.Game?.Services.Triggers.HasManaAdded == true
                ? Abilities.SelectMany(a => ProjectedManaAbility.For(a, null, demand: demand)).ToArray()
                : _outputs ??= Abilities.SelectMany(a => ProjectedManaAbility.For(a, null)).ToArray();
            var permitted = outputs.Where(a => !spend.Withholds(a)).Select(a => ProjectedManaAbility.ForSpend(a, spend)).ToList();
            return permitted.Count == 0 ? null : new Source(Permanent, permitted);
        }
    }

    private List<Source> Sources => _sources ??= Read();

    private List<Source> Read()
    {
        var list = new List<Source>();
        foreach (var card in _payer.Zones.Battlefield.GetCards())
        {
            if (card is not Permanent permanent || permanent.IsTapped) continue;
            try
            {
                var abilities = EffectiveManaAbilities.For(permanent, _context.Layers)
                    .Where(ManaPaymentResolver.CouldActivate)
                    // #4115 — a bot does not count a source that costs its last life.
                    .Where(a => !_payer.DeclinesLastLifeFor(a))
                    .ToList();
                if (abilities.Count > 0) list.Add(new Source(permanent, abilities));
            }
            // A card-supplied gate that throws leaves that source out, not the answer.
            catch (Exception ex)
            {
                EngineDiagnostics.ReportOnce(permanent, "ManaAvailability:source", ex,
                    $"The mana abilities of '{permanent.Name}' threw; it is not counted as a mana source");
            }
        }
        return list;
    }

    /// <summary>Whether the permanent is one of the sources.</summary>
    public bool IsSource(Permanent permanent) => Sources.Any(s => ReferenceEquals(s.Permanent, permanent));

    /// <summary>
    /// Total mana the payer could make, colour-blind: the floating pool plus
    /// the largest output of each source. A bound for an X, never a verdict on
    /// a cost.
    /// </summary>
    public int Potential => _payer.ManaPool.Total + Sources.Sum(s => s.MaxTotal(TriggeredMana.MaximumTotal));

    /// <summary>
    /// CR 601.2g-h — whether <paramref name="cost"/> can be paid under
    /// <paramref name="spend"/> from the floating pool and the sources, less
    /// those <paramref name="without"/> (given up for another cost) and the
    /// context's excluded permanent. Coloured and {C} symbols are matched by
    /// the bounded search the payment uses, so a dual land is not spent on the
    /// wrong colour; a Phyrexian symbol is its colour or 2 life (CR 107.4f).
    /// </summary>
    public bool CanPayWithAnySource(ManaCost cost, ManaSpendContext spend, object? subject = null,
        IReadOnlySet<Permanent>? without = null)
    {
        ArgumentNullException.ThrowIfNull(cost);
        cost = cost.ForPaymentBy(_payer);
        var pool = _payer.SpendablePool(spend);
        if (pool.CanPay(cost)) return true;
        var sources = Sources
            .Where(s => !ReferenceEquals(s.Permanent, _context.Exclude) && without?.Contains(s.Permanent) != true)
            .Select(s => s.For(spend, cost.MaximumManaPayment)).OfType<Source>().ToList();
        var maxTotal = pool.Total + sources.Sum(s => s.Abilities.Max(a => a.ManaGenerated.TotalValue));
        return CanPayFrom(pool, sources, cost, maxTotal, spend);
    }

    private bool CanPayFrom(ManaCounts pool, List<Source> sources, ManaCost cost, int maxTotal, ManaSpendContext spend)
    {
        if (pool.CanPay(cost)) return true;
        // The least mana that can pay it (a {2/W} pip as one {W}); a Phyrexian pip may be life.
        if (maxTotal < cost.CheapestTotal - cost.PhyrexianPips.Count) return false;

        // CR 107.4f / 119.4 — each Phyrexian pip is paid with mana of its
        // colour or 2 life (#3885): payable when some split of its pips has
        // life the player can pay (losing the game is legal) and the rest is
        // payable as a plain cost. A hybrid pip (CR 107.4e) is the search's.
        if (cost.PhyrexianPips.Count > 0)
        {
            return cost.PhyrexianSplits().Any(split =>
                Rules.LifePayment.CanPay(_payer, 2 * split.Count)
                && CanPayFrom(pool, sources, cost.PayPhyrexian(split), maxTotal, spend));
        }

        return ManaPaymentResolver.FindPayment(_payer.ManaPool, sources.Select(s => s.Abilities).ToList(), cost, spend, everySource: false) != null;
    }
}
