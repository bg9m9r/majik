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
    private BlockBoard? _board;
    private long? _boardGeneration;
    private int _costVersion;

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

    internal BlockBoard Board
    {
        get
        {
            var effects = Effects ?? Defender.Game?.Services.Effects;
            var costs = _costs?.BlockCostVersion ?? 0;
            if (_board is null || _boardGeneration != effects?.Generation || _costVersion != costs
                || (_costs is { HasBlockCosts: true } && !_board.TaxesMatch(_costs)))
            {
                _board = new BlockBoard(Attackers, Eligible, Effects, _costs is { HasBlockCosts: true } ? _costs.IsTaxed : null,
                    defender: Defender);
                _boardGeneration = effects?.Generation;
                _costVersion = costs;
            }
            return _board;
        }
    }

    /// <summary>CR 509.1c — the maximum number of block requirements obeyed without paying any costs.</summary>
    public int RequirementsToObey => Board.Maximum;

    /// <summary>CR 509.1c — a legal, free answer that obeys the required maximum.</summary>
    public BlockPlan Default => Board.Default;

    /// <summary>CR 509.1d — the total cost to block with
    /// <paramref name="plan"/>, with blocker-wide tolls charged once per
    /// creature. Null when there is no cost.</summary>
    public ManaCost? CostOf(BlockPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_costs is not { HasBlockCosts: true }) return null;
        var generic = _costs.BlockCharges(plan.Blockers).Sum(c => c.Generic);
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
        return Board.Check(plan) ?? Unpayable(plan);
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
    /// <see cref="CombatDeclarationRules.RepairBlocks"/>. Remove charges last
    /// first, keeping all pairs covered by each retained blocker-wide toll.
    /// <c>Repair(BlockPlan.None)</c> is the declaration that makes no choice.
    /// </summary>
    public BlockPlan Repair(BlockPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var board = Board;
        var legal = board.Repair(plan);
        while (Unpayable(legal) is not null)
        {
            var last = _costs!.BlockCharges(legal.Blockers).Last();
            plan = new BlockPlan(plan.Blockers.Where(d => last.PerBlocker
                ? d.Blocker != last.Block.Blocker : d != last.Block).ToArray());
            legal = board.Repair(plan);
        }
        return legal;
    }

    internal static string Names(BlockPlan plan) =>
        string.Join(", ", plan.Blockers.Select(d => d.Blocker).Distinct().Select(b => b.Name));
}
