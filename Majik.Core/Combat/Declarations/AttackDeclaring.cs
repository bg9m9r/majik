using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Keywords;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Combat.Declarations;

/// <summary>
/// CR 508.1 — an attack the active player proposes, with what each step has
/// filled in. Each declared creature names what it attacks (CR 508.1b): there
/// is no defender of the proposal.
/// </summary>
internal sealed record AttackProposal(AttackRequest Request)
{
    /// <summary>CR 508.1a-b — the creatures chosen and what each attacks.</summary>
    public CombatPlan? Declared { get; init; }

    /// <summary>CR 508.1c-d — the choice passed the check.</summary>
    public bool Checked { get; init; }

    /// <summary>CR 508.1g — the optional costs to attack the player chose to
    /// pay (exert, CR 701.43d), paid when the declaration stands.</summary>
    public IReadOnlyList<(Permanent Creature, ExertAsItAttacksAbility Cost)> OptionalCosts { get; init; } = [];

    /// <summary>CR 508.1h — the total cost, locked in; null: none.</summary>
    public ManaCost? Cost { get; init; }

    /// <summary>CR 508.1j — the total cost was paid.</summary>
    public bool Paid { get; init; }
}

/// <summary>CR 508.1 — declaring attackers is these steps, in this order, and
/// then <see cref="Commit"/>.</summary>
internal static class AttackDeclaring
{
    public static IReadOnlyList<IDeclarationStage<AttackProposal>> Stages { get; } =
    [
        new Choose(),     // 508.1a-b
        new Check(),      // 508.1c-d
        new Tap(),        // 508.1f
        new ChooseCosts(),// 508.1g
        new LockCost(),   // 508.1h
        new Pay(),        // 508.1i-j
    ];

    public static Task<AttackProposal> RunAsync(AttackRequest request, DeclarationContext context, CancellationToken ct) =>
        DeclarationPipeline.RunAsync(
            Stages,
            lastTry => new AttackProposal(request) { Declared = lastTry ? request.Repair(CombatPlan.None) : null },
            context, ct);

    /// <summary>
    /// CR 508.1k-m — the declaration stands: every declared creature is an
    /// attacking creature before anything triggers on the attack, the ones
    /// without vigilance are tapped, and the attack is announced. The only way
    /// a declared attacker enters a combat.
    /// </summary>
    public static void Commit(AttackProposal proposal, CombatState combat, DeclarationContext context)
    {
        if (proposal is not { Declared: { } declared, Checked: true } || (proposal.Cost is not null && !proposal.Paid))
            throw new InvalidOperationException(
                "An attack is committed only once it has passed the check and its cost is paid (CR 508.1).");

        // CR 508.1k — each chosen creature still controlled by the attacking
        // player: one sacrificed to pay the cost does not attack.
        var attacking = declared.Attackers
            .Where(a => a.Attacker.Zone == ZoneType.Battlefield && ReferenceEquals(a.Attacker.Controller, context.Player))
            .ToList();
        // CR 508.1j — the optional costs are paid; their linked "When you do"
        // abilities trigger with the abilities that trigger on the declaration
        // (CR 508.1m, 607.2h).
        var whenYouDo = new List<ITriggeredAbility>();
        foreach (var (creature, cost) in proposal.OptionalCosts)
        {
            if (!ExertAction.Exert(creature, context.Player, context.Events)) continue;
            if (cost.Paid(creature, context.Player) is { } linked) whenYouDo.Add(linked);
        }

        combat.DeclareAttackers(attacking);
        context.ReleaseHeld();
        using var change = Majik.Core.Primitives.Fx.ChangeTogether(context.Effects);
        foreach (var attack in attacking)
        {
            if (!CombatAbilities.HasVigilance(attack.Attacker))
                Majik.Core.Primitives.Fx.Tap(attack.Attacker, attack.Attacker.Controller);
            // CR 508.1m — "whenever ~ attacks".
            context.Events.Publish(new CreatureAttacksEvent(attack.Attacker, attack.DefendingPlayerOrPlaneswalker));
        }
        // CR 508.1m, 508.3 — the declaration as a whole, once: "whenever you
        // attack" and "whenever you attack with ..." trigger on it.
        if (attacking.Count > 0) context.Events.Publish(new AttackersDeclaredEvent(combat));

        // CR 508.1m, 603.3 — the linked abilities wait with the "attacks"
        // triggers for the step's priority.
        if (whenYouDo.Count > 0 && TriggerManagerRegistry.Get() is { } pending)
        {
            foreach (var linked in whenYouDo) pending.EnqueuePending(linked);
        }
    }

    private sealed class Choose : IDeclarationStage<AttackProposal>
    {
        public string Rule => "508.1a";

        public Task<AttackProposal> RunAsync(AttackProposal proposal, DeclarationContext context, CancellationToken ct) =>
            ChooseAsync(proposal, context, reviewReason: null, ct);

        public Task<AttackProposal> ReviewAsync(AttackProposal proposal, DeclarationContext context, string reason, CancellationToken ct) =>
            ChooseAsync(proposal, context, reason, ct);

        private static async Task<AttackProposal> ChooseAsync(AttackProposal proposal, DeclarationContext context,
            string? reviewReason, CancellationToken ct)
        {
            if (proposal.Declared is not null) return proposal;
            var question = new DeclareAttackers(
                context.Player,
                new DecisionContext(DecisionReason.Attackers) { View = context.View },
                proposal.Request);
            return proposal with { Declared = await context.ChooseAsync(question, reviewReason, ct).ConfigureAwait(false) };
        }
    }

    private sealed class Check : IDeclarationStage<AttackProposal>
    {
        public string Rule => "508.1c";

        public Task<AttackProposal> RunAsync(AttackProposal proposal, DeclarationContext context, CancellationToken ct)
        {
            var declared = proposal.Declared!;
            if (proposal.Request.Check(declared) is { } reason)
            {
                DeclarationPipeline.ReportDefect(context.Player, reason);
                declared = proposal.Request.Repair(declared);
            }
            return Task.FromResult(proposal with { Declared = declared, Checked = true });
        }
    }

    private sealed class Tap : IDeclarationStage<AttackProposal>
    {
        public string Rule => "508.1f";

        public Task<AttackProposal> RunAsync(AttackProposal proposal, DeclarationContext context, CancellationToken ct)
        {
            foreach (var attack in proposal.Declared!.Attackers)
            {
                if (!CombatAbilities.HasVigilance(attack.Attacker)) context.HoldTapped(attack.Attacker);
            }
            return Task.FromResult(proposal);
        }
    }

    private sealed class ChooseCosts : IDeclarationStage<AttackProposal>
    {
        public string Rule => "508.1g";

        public async Task<AttackProposal> RunAsync(AttackProposal proposal, DeclarationContext context, CancellationToken ct)
        {
            // "You may exert this creature as it attacks" (CR 701.43d).
            var chosen = new List<(Permanent, ExertAsItAttacksAbility)>();
            foreach (var attack in proposal.Declared!.Attackers)
            {
                var costs = attack.Attacker.EffectiveAbilities
                    .OfType<ExertAsItAttacksAbility>()
                    .Where(a => a.MayBePaid(attack.Attacker))
                    .ToList();
                foreach (var cost in costs)
                {
                    var pays = await AgentDecisions.Of(context.Agent).Ask(new YesNo(
                        context.Player,
                        new DecisionContext(DecisionReason.May, $"Exert {attack.Attacker.Name} as it attacks? {cost.Description}")
                        {
                            View = context.View,
                            Intent = cost.Intent,
                            SourceName = attack.Attacker.Name,
                        }), ct).ConfigureAwait(false);
                    if (pays) chosen.Add((attack.Attacker, cost));
                }
            }
            return proposal with { OptionalCosts = chosen };
        }
    }

    private sealed class LockCost : IDeclarationStage<AttackProposal>
    {
        public string Rule => "508.1h";

        public Task<AttackProposal> RunAsync(AttackProposal proposal, DeclarationContext context, CancellationToken ct) =>
            Task.FromResult(proposal with { Cost = proposal.Request.CostOf(proposal.Declared!) });
    }

    private sealed class Pay : IDeclarationStage<AttackProposal>
    {
        public string Rule => "508.1j";

        public async Task<AttackProposal> RunAsync(AttackProposal proposal, DeclarationContext context, CancellationToken ct)
        {
            if (proposal.Cost is not { } cost) return proposal;
            var declared = proposal.Declared!;
            var names = AttackRequest.Names(declared);
            var question = declared.Attackers.Count == 1
                ? $"Pay {cost.ToBraceString()} for {names} to attack?"
                : $"Pay {cost.ToBraceString()} to attack with {names}?";
            await context.PayAsync(cost, question, $"attack with {names}", declared.Attackers[0].Attacker, Rule, ct)
                .ConfigureAwait(false);
            return proposal with { Paid = true };
        }
    }
}
