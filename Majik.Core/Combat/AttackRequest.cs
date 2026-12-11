using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Combat;

/// <summary>
/// CR 508.1 — one attack declaration as a question: which creatures attack,
/// and what does each attack? It carries what the answer is judged against and
/// is the one judge of it (<see cref="Check"/>): the decisions channel, the
/// declaration's own check stage, a remote seat's prompt and the bots all ask
/// it, so every seat is held to the same rules.
/// <para>Nothing here is "the defender" of the attack: each declaration names
/// what its creature attacks (CR 508.1b, 802.3), and what a creature may
/// attack is asked per creature (<see cref="DefendersFor"/>).</para>
/// </summary>
public sealed class AttackRequest
{
    private readonly AttackRestrictionRegistry? _costs;

    /// <param name="attacker">The attacking player (CR 506.2).</param>
    /// <param name="eligible">The creatures that may be declared (CR 508.1a).</param>
    /// <param name="players">The players of the game, in turn order.</param>
    /// <param name="effects">The game's continuous effects; null reads each
    /// creature's own.</param>
    /// <param name="costs">The game's restrictions, requirements and costs on
    /// attacking (CR 508.1c-g); null: none.</param>
    public AttackRequest(Player attacker, IReadOnlyList<Permanent> eligible, IReadOnlyList<Player> players,
        ContinuousEffectsService? effects = null, AttackRestrictionRegistry? costs = null)
    {
        Attacker = attacker ?? throw new ArgumentNullException(nameof(attacker));
        Eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        Players = players ?? throw new ArgumentNullException(nameof(players));
        Effects = effects;
        _costs = costs;
    }

    public Player Attacker { get; }

    public IReadOnlyList<Permanent> Eligible { get; }

    public IReadOnlyList<Player> Players { get; }

    public ContinuousEffectsService? Effects { get; }

    /// <summary>CR 508.1b — the players and planeswalkers that may be attacked.</summary>
    public IReadOnlyList<object> Defenders => CombatDeclarationRules.LegalDefenders(Attacker, Players);

    /// <summary>CR 508.1b, 802.3a — what <paramref name="creature"/> may
    /// attack.</summary>
    public IReadOnlyList<object> DefendersFor(Permanent creature) =>
        CombatDeclarationRules.DefendersFor(creature, Defenders, _costs);

    /// <summary>CR 508.1d — how many attack requirements
    /// <paramref name="creature"/> obeys by attacking
    /// <paramref name="defender"/>.</summary>
    public int RequirementsObeyed(Permanent creature, object defender) =>
        CombatDeclarationRules.RequirementsObeyed(creature, defender, _costs);

    /// <summary>CR 508.1d — the creatures that must attack if able.</summary>
    public IReadOnlyList<Permanent> MustAttack =>
        CombatDeclarationRules.MustAttack(Eligible, Attacker, Players, Effects, _costs);

    /// <summary>CR 508.1d — how many attack requirements a legal declaration obeys.</summary>
    public int RequirementsToObey =>
        CombatDeclarationRules.MaxAttackRequirements(Eligible, Attacker, Players, Effects, _costs);

    /// <summary>CR 508.1h — the total cost to attack with
    /// <paramref name="plan"/>: every declared creature's, added up. Null when
    /// there is none.</summary>
    public ManaCost? CostOf(CombatPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_costs is null) return null;
        var generic = plan.Attackers.Sum(d => _costs.CostToAttack(d.Attacker, d.DefendingPlayerOrPlaneswalker));
        return generic > 0 ? ManaCost.Zero.AddGenericCost(generic) : null;
    }

    /// <summary>
    /// CR 508.1 — why <paramref name="plan"/> is illegal, or null when it is
    /// legal: it breaks no restriction (508.1c), obeys as many requirements as
    /// the restrictions allow (508.1d), and its total cost can be paid
    /// (508.1h-j) once the attackers that tap have tapped (508.1f). Changes
    /// nothing.
    /// </summary>
    public string? Check(CombatPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return CombatDeclarationRules.ValidateAttacks(plan, Eligible, Attacker, Players, Effects, _costs)
            ?? (plan.Attackers.Any(a => a.Band is not null)
                && plan.Attackers.Where(a => a.Band is not null).GroupBy(a => a.Band).Any(b => !Banding.Legal(b))
                ? "Each band must have compatible banding abilities and attack the same player, planeswalker or battle (CR 702.22c-d)."
                : Unpayable(plan));
    }

    private string? Unpayable(CombatPlan plan)
    {
        if (CostOf(plan) is not { } cost) return null;
        // CR 508.1f, 508.1i — a creature that taps to attack is tapped before
        // mana abilities are activated, so it makes no mana for the attack.
        var tapping = plan.Attackers.Select(d => d.Attacker)
            .Where(c => !CombatAbilities.HasVigilance(c)).Cast<ICard>().ToList();
        var total = TotalCost.OfMana(cost, ManaSpendContext.None.TappedByDeclaring(tapping), what: "attacking");
        return Payment.IsPayable(total, new PaymentContext(Attacker, Effects))
            ? null
            : $"You can't pay {cost.ToBraceString()} to attack with {Names(plan)} (CR 508.1h, 508.1j).";
    }

    /// <summary>
    /// The nearest legal declaration to <paramref name="plan"/>, for a seat
    /// whose declaration was illegal: see
    /// <see cref="CombatDeclarationRules.RepairAttacks"/>; then attackers that
    /// cost mana are left out, last first, until the total can be paid (no
    /// player is required to pay a cost, CR 508.1d).
    /// <c>Repair(CombatPlan.None)</c> is the declaration that makes no choice.
    /// </summary>
    public CombatPlan Repair(CombatPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var legal = Settle(plan);
        while (Unpayable(legal) is not null)
        {
            var kept = legal.Attackers.ToList();
            var last = kept.FindLastIndex(d => _costs!.CostToAttack(d.Attacker, d.DefendingPlayerOrPlaneswalker) > 0);
            kept.RemoveAt(last);
            legal = Settle(new CombatPlan(kept));
        }
        return legal;
    }

    private CombatPlan Settle(CombatPlan plan)
    {
        var repaired = CombatDeclarationRules.RepairAttacks(plan, Eligible, Attacker, Players, Effects, _costs);
        if (repaired.Attackers.Count == 0) return CombatPlan.None;
        if (!repaired.Attackers.Any(a => a.Band is not null)) return repaired;
        var invalid = repaired.Attackers.Where(a => a.Band is not null).GroupBy(a => a.Band)
            .Where(b => !Banding.Legal(b)).Select(b => b.Key).ToHashSet();
        return invalid.Count == 0 ? repaired
            : new CombatPlan(repaired.Attackers.Select(a => invalid.Contains(a.Band) ? a with { Band = null } : a).ToArray());
    }

    internal static string Names(CombatPlan plan) => string.Join(", ", plan.Attackers.Select(d => d.Attacker.Name));
}
