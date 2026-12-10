using Majik.TestSupport.Blocking;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.TestSupport;

/// <summary>
/// Pay a mana cost from named sources in one call, for tests of the payment
/// rules: the plan those sources stand for (<see cref="Payment.PlanFrom"/>),
/// carried out by <see cref="Payment.Execute"/>. No source named: the
/// engine's selection. A game pays through its cast flow; nothing but a test
/// calls these.
/// </summary>
public static class ResolverPayments
{
    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources) =>
        resolver.Pay(payer, cost, sources, spentOn: null, spendAsAnyColor: false, out _, out _);

    /// <summary>CR 609.4b — with the "spend mana as though it were mana of
    /// any color" permission.</summary>
    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        bool spendAsAnyColor) =>
        resolver.Pay(payer, cost, sources, spentOn: null, spendAsAnyColor, out _, out _);

    /// <summary>CR 107.4f — naming the Phyrexian symbols paid with life.</summary>
    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        IReadOnlyList<ManaColor> phyrexianLife) =>
        resolver.Pay(payer, cost, sources, phyrexianLife, spentOn: null, spendAsAnyColor: false, out _, out _);

    /// <summary>CR 702.44b — also reporting the colours of mana spent.</summary>
    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        out IReadOnlyList<ManaColor> colorsSpent) =>
        resolver.Pay(payer, cost, sources, spentOn: null, spendAsAnyColor: false, out colorsSpent, out _);

    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        out IReadOnlyList<ManaColor> colorsSpent, out IReadOnlyDictionary<ManaColor, int> colorCounts) =>
        resolver.Pay(payer, cost, sources, spentOn: null, spendAsAnyColor: false, out colorsSpent, out colorCounts);

    /// <summary>Paying for <paramref name="spentOn"/>, the card being cast
    /// (null: not a spell), so restrictions and riders read it (CR 106.6).</summary>
    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        ICard? spentOn, out IReadOnlyList<ManaColor> colorsSpent, out IReadOnlyDictionary<ManaColor, int> colorCounts) =>
        resolver.Pay(payer, cost, sources, spentOn, spendAsAnyColor: false, out colorsSpent, out colorCounts);

    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        ICard? spentOn, bool spendAsAnyColor,
        out IReadOnlyList<ManaColor> colorsSpent, out IReadOnlyDictionary<ManaColor, int> colorCounts) =>
        resolver.Pay(payer, cost, sources, phyrexianLife: null, spentOn, spendAsAnyColor, out colorsSpent, out colorCounts);

    /// <summary>The full form: <paramref name="phyrexianLife"/> names the
    /// Phyrexian symbols paid with life (CR 107.4f); null leaves the split to
    /// the payment.</summary>
    public static bool Pay(this ManaPaymentResolver resolver, Player payer, ManaCost cost, IReadOnlyList<ICard> sources,
        IReadOnlyList<ManaColor>? phyrexianLife, ICard? spentOn, bool spendAsAnyColor,
        out IReadOnlyList<ManaColor> colorsSpent, out IReadOnlyDictionary<ManaColor, int> colorCounts)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        var spend = spentOn is null ? ManaSpendContext.None : ManaSpendContext.ForSpell(new ProspectiveSpell(spentOn, payer));
        var total = TotalCost.OfMana(cost, spend, spentOn, spendAsAnyColor: spendAsAnyColor);
        var context = resolver.Context(payer);
        var receipt = Payment.ExecuteAsync(total, Payment.PlanFrom(total, context, sources, phyrexianLife), context).Sync();
        colorCounts = receipt.Paid ? receipt.ColorCounts : new Dictionary<ManaColor, int>();
        ManaColor[] order = [ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green];
        var counts = colorCounts;
        colorsSpent = order.Where(counts.ContainsKey).ToList();
        return receipt.Paid;
    }
}
