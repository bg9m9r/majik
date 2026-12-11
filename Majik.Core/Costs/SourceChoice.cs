using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// A payment named by its sources alone: the permanents tapped for mana, and
/// the Phyrexian symbols paid with life (CR 107.4f). The payment search
/// (<see cref="ManaPaymentResolver"/>) works in these; what a player answers
/// with and what is paid is a <see cref="Majik.Core.Payments.PaymentPlan"/>,
/// which also names each source's ability and the units spent.
/// <see cref="Majik.Core.Payments.Payment.PlanFrom"/> makes the plan a list
/// of sources stands for.
/// </summary>
/// <param name="Sources">The permanents tapped for mana; none: the engine
/// selects them.</param>
internal sealed record SourceChoice(IReadOnlyList<ICard> Sources)
{
    internal IReadOnlyList<Abilities.IManaAbility>? Steps { get; init; }

    public static readonly SourceChoice Empty = new(Array.Empty<ICard>());

    /// <summary>The colours of the Phyrexian symbols paid with 2 life each;
    /// null: left to the payment (fewest life, never the last life).</summary>
    public IReadOnlyList<ManaColor>? PhyrexianLife { get; init; }
}
