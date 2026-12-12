using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Combat.Declarations;

/// <summary>
/// CR 509.1 — the block one defending player proposes (CR 802.4), with what
/// each step has filled in.
/// </summary>
internal sealed record BlockProposal(BlockRequest Request)
{
    /// <summary>CR 509.1a — the blockers chosen and what each blocks.</summary>
    public BlockPlan? Declared { get; init; }

    /// <summary>CR 509.1b-c — the choice passed the check.</summary>
    public bool Checked { get; init; }

    /// <summary>CR 509.1d — the total cost, locked in; null: none.</summary>
    public ManaCost? Cost { get; init; }

    /// <summary>CR 509.1f — the total cost was paid.</summary>
    public bool Paid { get; init; }
}

/// <summary>CR 509.1 — declaring blockers is these steps, in this order, for
/// each defending player, and then <see cref="Commit"/> for all of
/// them.</summary>
internal static class BlockDeclaring
{
    public static IReadOnlyList<IDeclarationStage<BlockProposal>> Stages { get; } =
    [
        new Choose(),     // 509.1a
        new Check(),      // 509.1b-c
        new LockCost(),   // 509.1d
        new Pay(),        // 509.1e-f
    ];

    public static Task<BlockProposal> RunAsync(BlockRequest request, DeclarationContext context, CancellationToken ct) =>
        DeclarationPipeline.RunAsync(
            Stages,
            lastTry => new BlockProposal(request) { Declared = lastTry ? request.Repair(BlockPlan.None) : null },
            context, ct);

    /// <summary>
    /// CR 509.1g-i — the declarations stand: each declared creature is a
    /// blocking creature, its attacker is blocked and every other attacker
    /// unblocked, and the blocks are announced. The only way a declared
    /// blocker enters a combat. With no proposal (no defending player is left
    /// to declare, CR 800.4a) every attacker is unblocked.
    /// </summary>
    public static void Commit(IReadOnlyList<BlockProposal> proposals, CombatState combat, IEventBus events)
    {
        if (proposals.Any(p => p is not { Declared: not null, Checked: true } || (p.Cost is not null && !p.Paid)))
            throw new InvalidOperationException(
                "A block is committed only once it has passed the check and its cost is paid (CR 509.1).");

        // CR 509.1g — each chosen creature still controlled by the defending
        // player who declared it: one sacrificed to pay the cost does not
        // block.
        var declared = proposals
            .SelectMany(p => p.Declared!.Blockers.Where(b =>
                b.Blocker.Zone == ZoneType.Battlefield && ReferenceEquals(b.Blocker.Controller, p.Request.Defender)))
            .ToList();
        combat.DeclareBlockers(declared);
        // CR 509.1i — one event per blocker and attacker pair ("whenever ~
        // blocks a creature", Brimaz, King of Oreskos).
        foreach (var block in declared) events.Publish(new CreatureBlocksEvent(block.Blocker, block.Attacker));
        // CR 509.1i, 509.3c — the declaration as a whole, once, also when no
        // creature blocks: "whenever ~ becomes blocked" triggers on it.
        events.Publish(new BlockersDeclaredEvent(combat));
    }

    private sealed class Choose : IDeclarationStage<BlockProposal>
    {
        public string Rule => "509.1a";

        public Task<BlockProposal> RunAsync(BlockProposal proposal, DeclarationContext context, CancellationToken ct) =>
            ChooseAsync(proposal, context, reviewReason: null, ct);

        public Task<BlockProposal> ReviewAsync(BlockProposal proposal, DeclarationContext context, string reason, CancellationToken ct) =>
            ChooseAsync(proposal, context, reason, ct);

        private static async Task<BlockProposal> ChooseAsync(BlockProposal proposal, DeclarationContext context,
            string? reviewReason, CancellationToken ct)
        {
            if (proposal.Declared is not null) return proposal;
            var question = new DeclareBlockers(
                context.Player,
                new DecisionContext(DecisionReason.Blockers) { View = context.View },
                proposal.Request);
            return proposal with { Declared = await context.ChooseAsync(question, reviewReason, ct).ConfigureAwait(false) };
        }
    }

    private sealed class Check : IDeclarationStage<BlockProposal>
    {
        public string Rule => "509.1b";

        public Task<BlockProposal> RunAsync(BlockProposal proposal, DeclarationContext context, CancellationToken ct)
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

    private sealed class LockCost : IDeclarationStage<BlockProposal>
    {
        public string Rule => "509.1d";

        public Task<BlockProposal> RunAsync(BlockProposal proposal, DeclarationContext context, CancellationToken ct) =>
            Task.FromResult(proposal with { Cost = proposal.Request.CostOf(proposal.Declared!) });
    }

    private sealed class Pay : IDeclarationStage<BlockProposal>
    {
        public string Rule => "509.1f";

        public async Task<BlockProposal> RunAsync(BlockProposal proposal, DeclarationContext context, CancellationToken ct)
        {
            if (proposal.Cost is not { } cost) return proposal;
            var declared = proposal.Declared!;
            var names = BlockRequest.Names(declared);
            await context.PayAsync(cost, $"Pay {cost.ToBraceString()} to block with {names}?", $"block with {names}",
                declared.Blockers[0].Blocker, Rule, ct).ConfigureAwait(false);
            return proposal with { Paid = true };
        }
    }
}
