using Majik.Core.Domain.Exceptions;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// Mana cost that must be paid.
/// Uses the ManaCost value object for the cost amount.
/// </summary>
public class ManaCostCost : ICost, ISpendContextCost
{
    private readonly ValueObjects.ManaCost _manaCost;

    public string Description => _manaCost.ToString();
    public ValueObjects.ManaCost Cost => _manaCost;

    public ManaCostCost(ValueObjects.ManaCost manaCost)
    {
        _manaCost = manaCost ?? throw new ArgumentNullException(nameof(manaCost));
    }

    public ManaCostCost(string manaCostString)
    {
        if (string.IsNullOrWhiteSpace(manaCostString))
        {
            _manaCost = ValueObjects.ManaCost.Zero;
        }
        else
        {
            _manaCost = ValueObjects.ManaCost.Parse(manaCostString);
        }
    }

    /// <summary>
    /// The mana this cost asks <paramref name="player"/> for. The printed
    /// cost, unless a subclass changes it for the payer
    /// (<see cref="DynamicGenericReductionManaCost"/>, CR 601.2f applied to an
    /// activation by CR 602.2b). Every check, payment and source selection
    /// reads this, so the offer, the payment and the mana-source prompt agree.
    /// </summary>
    public virtual ValueObjects.ManaCost CostFor(Player? player) => _manaCost;

    /// <summary>CR 601.2f — what this cost asks for depends on the targets of
    /// the ability it is the cost of (an equip cost), so the ability is priced
    /// per target (<see cref="CostTargeting"/>).</summary>
    public virtual bool ReadsTargets => false;

    /// <summary><see cref="CostFor(Player?)"/> with <paramref name="targets"/>
    /// chosen for the ability (CR 601.2c comes before 601.2f). The targets are
    /// what the caller says they are: a cost never reads the ones an ability
    /// object holds, which are an earlier activation's.</summary>
    public virtual ValueObjects.ManaCost CostTargeting(Player? player, IReadOnlyList<IReadOnlyList<object>> targets) =>
        CostFor(player);

    /// <summary>
    /// <see cref="CostFor(Player?)"/> as paid under <paramref name="context"/>:
    /// when the spend may use mana as though it were mana of any color
    /// (<see cref="ManaSpendContext.SpendsAsAnyColor"/>, CR 609.4b — Agatha's
    /// Soul Cauldron) the coloured pips are folded into generic. The mana value
    /// is unchanged (CR 106.4 / 106.6); only which mana pays a coloured pip widens.
    /// </summary>
    public ValueObjects.ManaCost CostFor(Player? player, ManaSpendContext context) =>
        context.SpendsAsAnyColor ? CostFor(player).WithColoredFoldedToGeneric() : CostFor(player);

    /// <summary><see cref="CostTargeting"/> as paid under <paramref name="context"/>.</summary>
    internal ValueObjects.ManaCost CostTargeting(
        Player? player, IReadOnlyList<IReadOnlyList<object>> targets, ManaSpendContext context)
    {
        var asked = CostTargeting(player, targets);
        return context.SpendsAsAnyColor ? asked.WithColoredFoldedToGeneric() : asked;
    }

    public bool CanPay(Player player) => CanPay(player, ManaSpendContext.None);

    public void Pay(Player player) => PayFromPool(player, ManaSpendContext.None);

    /// <summary>
    /// CR 106.4 — spend-restriction-aware affordability. Floating restricted
    /// mana the <paramref name="context"/> does NOT permit (Eldrazi Temple's
    /// {C}{C} for a non-Eldrazi ability, Sunken Citadel's double-mana for a
    /// non-land ability / any spell) is treated as UNAVAILABLE for this payment.
    /// The legacy <see cref="CanPay(Player)"/> overload routes here with
    /// <see cref="ManaSpendContext.None"/> — preserving the prior behaviour for
    /// unrestricted mana (the common case) while correctly withholding restricted
    /// mana from a context that doesn't name it.
    /// </summary>
    public bool CanPay(Player player, ManaSpendContext context)
    {
        if (player == null)
        {
            return false;
        }

        return player.CanPayManaUnderSpendContext(CostFor(player, context), context);
    }

    /// <summary>
    /// CR 106.4 — pay this mana cost honouring spend restrictions under
    /// <paramref name="context"/>. Restricted floating mana the context doesn't
    /// permit is not offered to the cost; the units spent leave the pool and
    /// their riders happen (CR 106.6). The "or activate abilities of land sources / Eldrazi" half of
    /// Sunken Citadel / Eldrazi Temple is enforced here (the spell-cast half
    /// rides <see cref="ManaPaymentResolver"/>). Paid through
    /// <see cref="Majik.Core.Payments.Payment"/>, as every cost is. A subclass changes what is asked for
    /// (<see cref="CostFor(Player?)"/>), never how it is paid.
    /// </summary>
    public void Pay(Player player, ManaSpendContext context) => PayFromPool(player, context);

    private void PayFromPool(Player player, ManaSpendContext context)
    {
        if (player == null)
        {
            throw new ArgumentNullException(nameof(player));
        }

        if (!CanPay(player, context))
        {
            throw new InvalidPlayerActionException($"Cannot pay mana cost: {CostFor(player)}");
        }

        var cost = CostFor(player, context);
        var total = Majik.Core.Payments.TotalCost.OfMana(cost, context);
        if (!Majik.Core.Payments.Payment.PayFromPool(total, Majik.Core.Payments.PaymentContext.For(player)).Paid)
        {
            throw new InvalidPlayerActionException($"Failed to pay mana cost: {cost}");
        }
    }
}
