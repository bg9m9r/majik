using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Combat;

/// <summary>
/// CR 509.1 — one defending player's block declaration as a question: which of
/// their creatures block, and which creature does each block? One per
/// defending player (CR 802.4): the attackers are the ones attacking that
/// player, their planeswalkers or their battles (CR 802.4a), and the answer is
/// judged against those and that player's creatures alone (CR 802.4b). Like
/// <see cref="AttackRequest"/> it is the one judge of its answer.
/// </summary>
public sealed class BlockRequest
{
    private readonly AttackRestrictionRegistry? _costs;

    /// <param name="defender">The defending player who declares.</param>
    /// <param name="attackers">The creatures attacking them or theirs.</param>
    /// <param name="eligible">The creatures they may block with (CR 509.1a).</param>
    /// <param name="effects">The game's continuous effects; null reads each
    /// creature's own.</param>
    /// <param name="costs">The game's costs to block (CR 509.1d); null: none.</param>
    public BlockRequest(Player defender, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligible,
        ContinuousEffectsService? effects = null, AttackRestrictionRegistry? costs = null)
    {
        Defender = defender ?? throw new ArgumentNullException(nameof(defender));
        Attackers = attackers ?? throw new ArgumentNullException(nameof(attackers));
        Eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        Effects = effects;
        _costs = costs;
    }

    public Player Defender { get; }

    public IReadOnlyList<Permanent> Attackers { get; }

    public IReadOnlyList<Permanent> Eligible { get; }

    public ContinuousEffectsService? Effects { get; }

    // CR 509.1c — a block that costs mana is never required.
    private Func<Permanent, Permanent, bool>? Taxed =>
        _costs is null ? null : (blocker, attacker) => _costs.CostToBlock(blocker, attacker) > 0;

    /// <summary>CR 509.1c — how many block requirements a legal declaration obeys.</summary>
    public int RequirementsToObey =>
        CombatDeclarationRules.MaxBlockRequirements(Attackers, Eligible, Effects, Taxed);

    /// <summary>CR 509.1d — the total cost to block with
    /// <paramref name="plan"/>: every declared block's, added up. Null when
    /// there is none.</summary>
    public ManaCost? CostOf(BlockPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_costs is null) return null;
        var generic = plan.Blockers.Sum(d => _costs.CostToBlock(d.Blocker, d.Attacker));
        return generic > 0 ? ManaCost.Zero.AddGenericCost(generic) : null;
    }

    /// <summary>
    /// CR 509.1 — why <paramref name="plan"/> is illegal, or null when it is
    /// legal: it breaks no restriction (509.1b), obeys as many requirements as
    /// the restrictions allow (509.1c), and its total cost can be paid
    /// (509.1d-f). Changes nothing.
    /// </summary>
    public string? Check(BlockPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return CombatDeclarationRules.ValidateBlocks(plan, Attackers, Eligible, Effects, Taxed) ?? Unpayable(plan);
    }

    private string? Unpayable(BlockPlan plan)
    {
        if (CostOf(plan) is not { } cost) return null;
        var total = TotalCost.OfMana(cost, ManaSpendContext.None, what: "blocking");
        return Payment.IsPayable(total, new PaymentContext(Defender, Effects))
            ? null
            : $"You can't pay {cost.ToBraceString()} to block with {Names(plan)} (CR 509.1d, 509.1f).";
    }

    /// <summary>
    /// The nearest legal declaration to <paramref name="plan"/>: see
    /// <see cref="CombatDeclarationRules.RepairBlocks"/>; then blocks that cost
    /// mana are left out, last first, until the total can be paid.
    /// <c>Repair(BlockPlan.None)</c> is the declaration that makes no choice.
    /// </summary>
    public BlockPlan Repair(BlockPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var legal = Settle(plan);
        while (Unpayable(legal) is not null)
        {
            var kept = legal.Blockers.ToList();
            var last = kept.FindLastIndex(d => _costs!.CostToBlock(d.Blocker, d.Attacker) > 0);
            kept.RemoveAt(last);
            legal = Settle(new BlockPlan(kept));
        }
        return legal;
    }

    private BlockPlan Settle(BlockPlan plan)
    {
        var repaired = CombatDeclarationRules.RepairBlocks(plan, Attackers, Eligible, Effects, Taxed);
        return repaired.Blockers.Count == 0 ? BlockPlan.None : repaired;
    }

    internal static string Names(BlockPlan plan) => string.Join(", ", plan.Blockers.Select(d => d.Blocker.Name));
}
