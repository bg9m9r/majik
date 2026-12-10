using Majik.TestSupport.Blocking;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.TestSupport;

/// <summary>
/// The payment prompt as a test asks it of an agent directly: the request for
/// a mana cost, and what an answer names.
/// </summary>
public static class TestPayments
{
    /// <summary>The request to pay <paramref name="cost"/> in
    /// <paramref name="payer"/>'s game, for <paramref name="source"/> when the
    /// payment is a spell's.</summary>
    public static PaymentRequest Request(Player payer, ManaCost cost, ICard? source = null, Guid? stackEntryId = null)
    {
        ArgumentNullException.ThrowIfNull(payer);
        var spend = source is null ? ManaSpendContext.None : ManaSpendContext.ForProspectiveCast(source, payer);
        return new PaymentRequest(TotalCost.OfMana(cost, spend, source), PaymentContext.For(payer), source, stackEntryId);
    }

    /// <inheritdoc cref="Request(Player, ManaCost, ICard?, Guid?)"/>
    public static PaymentRequest Request(Player payer, string cost, ICard? source = null, Guid? stackEntryId = null) =>
        Request(payer, ManaCost.Parse(cost), source, stackEntryId);

    /// <summary>CR 601.2f — the total cost of <paramref name="payer"/> casting
    /// <paramref name="spell"/> with <paramref name="additional"/>.</summary>
    public static TotalCost CastTotal(Player payer, ICard spell, params IAdditionalCost[] additional) =>
        TotalCost.ForCast(spell, payer, [payer], additional: additional);

    /// <summary>CR 601.2g — whether the mana of <see cref="CastTotal"/> can be paid.</summary>
    public static bool CanPayCast(Player payer, ICard spell, params IAdditionalCost[] additional) =>
        Payment.IsPayable(CastTotal(payer, spell, additional), PaymentContext.For(payer));

    /// <summary>CR 601.2h — pay <see cref="CastTotal"/> as the engine proposes,
    /// the way a cast does; nothing is paid when it cannot be.</summary>
    public static PaymentReceipt PayCast(Player payer, ICard spell, params IAdditionalCost[] additional)
    {
        var total = CastTotal(payer, spell, additional);
        var context = PaymentContext.For(payer);
        return Payment.ExecuteAsync(total, Payment.Propose(total, context) ?? PaymentPlan.Empty, context).Sync();
    }

    /// <summary>The permanents whose mana abilities <paramref name="answer"/>'s
    /// plan activates, each once, in the plan's order; none when the answer is
    /// the engine's proposal or a cancel.</summary>
    public static IReadOnlyList<ICard> SourcesOf(this PaymentAnswer answer, Player payer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(payer);
        if (answer.Plan is not { } plan) return [];
        var cards = payer.Zones.Battlefield.GetCards().Concat(payer.Zones.Hand.GetCards())
            .Concat(payer.Zones.Graveyard.GetCards()).ToList();
        return plan.Activations.Select(a => a.Source.CardId).Distinct()
            .Select(id => cards.First(c => c.InstanceId == id)).ToList();
    }
}
