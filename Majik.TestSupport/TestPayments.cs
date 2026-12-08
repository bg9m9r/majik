using Majik.Core.Cards;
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
