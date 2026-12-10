using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.121 — the mana-flavoured "Escalate {cost}" additional cost paid
/// once per mode chosen beyond the first (Collective Defiance — "Escalate
/// {1}"). A pure mana additional cost (CR 601.2f): each extra mode the caster
/// chooses costs the escalate mana on top of the spell's printed cost.
///
/// <para>
/// Built once per extra mode by
/// <see cref="Majik.Core.Game.EscalateSpec.BuildPerModeCost"/>, so choosing N
/// modes creates (N − 1) of these. The cast flow checks the base cost and the
/// whole escalate mana are affordable together (CR 601.2g) and pays the
/// escalate mana as one payment once the modes are known. Structural step 7.6
/// folds it into the one locked-in total.
/// </para>
/// </summary>
public sealed class EscalateManaAdditionalCost : IAddsManaToTotalCost
{
    private readonly ManaCost _escalateCost;

    /// <param name="escalateCost">The per-extra-mode escalate mana
    /// (e.g. <c>{1}</c> for Collective Defiance).</param>
    public EscalateManaAdditionalCost(ManaCost escalateCost)
    {
        _escalateCost = escalateCost ?? throw new ArgumentNullException(nameof(escalateCost));
    }

    public ManaCost EscalateCost => _escalateCost;

    /// <inheritdoc/>
    public string Description => $"Escalate {_escalateCost}";

    /// <inheritdoc/>
    /// <remarks>The escalate mana is its own payment, made by the cast flow
    /// once the modes are chosen (<see cref="Majik.Core.Payments.Payment"/>);
    /// this cost carries the amount and pays nothing itself.</remarks>
    /// <inheritdoc/>
    public ManaCost? ManaAddedToTotal(Player caster, Majik.Core.Cards.ICard? spell) => _escalateCost;

    public bool CanPay(Player caster) => caster != null;

    /// <inheritdoc/>
    public bool Pay(Player caster) => caster != null;
}
