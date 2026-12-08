using Majik.Core.Cards;
using Majik.Core.Combat.Declarations;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

/// <summary>
/// Async combat orchestrator (CR 506-511) covering Phase 14 keyword set:
///
///   1. declare attackers, staged (<see cref="AttackDeclaring"/>, CR 508.1)
///   2. begin the declare blockers step; each attacked defending player
///      declares, staged (<see cref="BlockDeclaring"/>, CR 509.1, 802.4)
///   3. damage steps (CR 510.2/.3):
///       a. first-strike step — only first/double strike creatures deal damage
///       b. SBA cleanup
///       c. regular step — non-first-strike + double-strike again
///       d. SBA cleanup
///   4. publish <see cref="CombatDamageDealtEvent"/> per damage instance
///
/// Keywords honored: First strike, Double strike, Deathtouch, Lifelink,
/// Trample, Indestructible, Vigilance. Deathtouch effect:
/// any non-zero damage dealt to a creature is lethal regardless of toughness.
/// Trample: after lethal-each on blockers, overflow goes to defender.
/// Indestructible: SBA does not destroy (handled in StateBasedActions).
/// </summary>
public sealed class CombatFlow
{
    private readonly IEventBus _bus;
    private readonly StateBasedActions _sba;
    private readonly Majik.Core.Effects.ReplacementBus _replacements;
    private readonly AttackRestrictionRegistry _attackRestrictions;
    private readonly Majik.Core.Effects.ContinuousEffectsService _effects;

    public CombatFlow(IEventBus bus, StateBasedActions sba,
        Majik.Core.Effects.ReplacementBus replacements,
        AttackRestrictionRegistry attackRestrictions,
        Majik.Core.Effects.ContinuousEffectsService effects)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _sba = sba ?? throw new ArgumentNullException(nameof(sba));
        _replacements = replacements ?? throw new ArgumentNullException(nameof(replacements));
        _attackRestrictions = attackRestrictions ?? throw new ArgumentNullException(nameof(attackRestrictions));
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
    }

    /// <summary>The costs to attack and to block this combat reads.</summary>
    public AttackRestrictionRegistry AttackRestrictions => _attackRestrictions;

    /// <summary>CR 511.3 — set by a turn that runs its own end of combat step:
    /// the creatures stay attacking and blocking through that step, and the
    /// turn removes them from combat as it ends. Unset, combat ends with the
    /// damage step.</summary>
    public bool TurnEndsCombat { get; set; }

    /// <summary>The game <paramref name="attacker"/> fights the combat in:
    /// its <see cref="Majik.Core.Game.Game.Combat"/> is the combat.</summary>
    private static Majik.Core.Game.Game GameOf(Player attacker) =>
        attacker.Game ?? throw new InvalidOperationException(
            $"{attacker.Name} is seated in no game, and a combat is a game's (Game.Combat): build the game with GameBuilder.");

    /// <param name="grantStepPriority">
    /// CR 508.4 / 509.4 — invoked at the end of the declare-attackers step
    /// (after attackers are declared and each <see cref="CreatureAttacksEvent"/>
    /// has published) and again at the end of the declare-blockers step (after
    /// blockers are declared and each <see cref="CreatureBlocksEvent"/> has
    /// published). Players get priority in each of these steps, so the engine
    /// runs a full priority round here: pending "attacks"/"blocks" triggers
    /// (CR 508.1f / 509.1h) are put on the stack (CR 603.3), state-based actions
    /// are checked (CR 704), the stack resolves, and players may respond — all
    /// BEFORE combat proceeds to the next step. <see cref="TurnDriver"/> supplies
    /// its real priority round here. Null (direct unit-test callers with no
    /// priority/stack infrastructure) skips the windows, preserving the legacy
    /// "declare → declare → damage" shape those tests assert against.
    /// </param>
    /// <param name="enterStep">CR 509.1 — begins a later combat step, before
    /// its turn-based action. Null (direct unit-test callers) has no steps.</param>
    /// <param name="agents">Who answers for each seat.</param>
    public async Task RunCombatAsync(
        Player attacker,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        IReadOnlyList<Permanent> attackers,
        GameContext ctx,
        CancellationToken ct = default,
        Func<Majik.Core.StateMachine.StepStateType, CancellationToken, Task>? grantStepPriority = null,
        Action<Majik.Core.StateMachine.StepStateType>? enterStep = null)
    {
        ArgumentNullException.ThrowIfNull(agents);

        // CR 508.1 — the declaration, staged: nothing is attacking until it has
        // passed the check and its costs are paid.
        var request = new AttackRequest(attacker, attackers, ctx.AllPlayers, _effects, _attackRestrictions);
        var declaring = new DeclarationContext(attacker, agents[attacker], ctx, _effects, _bus);
        var proposal = await AttackDeclaring.RunAsync(request, declaring, ct);

        // CR 508.8 — no creature is declared: nothing attacks, and there are
        // no declare blockers and combat damage steps.
        if (proposal.Declared!.Attackers.Count == 0)
        {
            attacker.Game?.EndCombat();
            return;
        }

        // CR 508.1k — from here the game's combat is the only record of who
        // attacks what.
        var game = GameOf(attacker);
        var combat = game.BeginCombat(attacker);
        AttackDeclaring.Commit(proposal, combat, declaring);

        // CR 508.4 — the declare-attackers step grants priority AFTER attackers
        // are declared and their "whenever ~ attacks" triggers (CR 508.1f) have
        // fired. Run a full priority round here so those pending triggers are put
        // on the stack (CR 603.3), state-based actions are checked (CR 704), the
        // stack resolves, and both players may respond — all BEFORE blockers are
        // declared. Without this, attack triggers (Goblin Guide, etc.) sat
        // pending and only drained after combat damage, far too late.
        if (grantStepPriority != null)
        {
            await grantStepPriority(Majik.Core.StateMachine.StepStateType.DeclareAttackers, ct);
        }

        // CR 508.8 — with no attacking creature left there are no declare
        // blockers and combat damage steps. An attacker that left the
        // battlefield or was removed from combat in the priority round is not
        // attacking (CR 506.4), even one that is back as a new object (CR
        // 400.7, a flickered creature); a creature put onto the battlefield
        // attacking in this step is (CR 508.4), even when every declared
        // attacker is gone.
        if (combat.AttackingCreatures().Count == 0)
        {
            EndCombat(game, _bus);
            return;
        }

        await RunCombatFromBlocksAsync(attacker, agents, ctx, ct, grantStepPriority, enterStep);
    }

    /// <summary>
    /// CR 509+ — the post-declaration half of combat: blocker declaration,
    /// block triggers (CR 509.1h), the declare-blockers priority window
    /// (CR 509.4), and the damage steps (CR 510), for the attack the game's
    /// combat records (<see cref="Majik.Core.Game.Game.Combat"/>). Called by
    /// <see cref="RunCombatAsync"/> on the normal path and directly for a
    /// simulated copy made in the declare blockers step (root block search):
    /// the copy has the live game's combat, whose declaration ALREADY happened
    /// live (attackers tapped, attack triggers fired) — re-running the
    /// declaration half there would double-fire CR 508.1f triggers. With no
    /// combat, nothing happens.
    /// </summary>
    public async Task RunCombatFromBlocksAsync(
        Player attacker,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        GameContext ctx,
        CancellationToken ct = default,
        Func<Majik.Core.StateMachine.StepStateType, CancellationToken, Task>? grantStepPriority = null,
        Action<Majik.Core.StateMachine.StepStateType>? enterStep = null)
    {
        ArgumentNullException.ThrowIfNull(agents);
        if (attacker.Game is not { Combat: { } combat } game) return;

        // CR 509.1 — declaring blockers is the first thing the declare blockers
        // step does, from the creatures as they are then: the candidates, and
        // with them every restriction and requirement.
        enterStep?.Invoke(Majik.Core.StateMachine.StepStateType.DeclareBlockers);
        var step = ctx.AtStep(Majik.Core.StateMachine.StepStateType.DeclareBlockers);

        // CR 802.4 — each attacked defending player declares, in APNAP order,
        // against the creatures attacking them or theirs. CR 800.4a — one who
        // has left the game has no creatures and declares nothing; the
        // creatures attacking them stay attacking, unblocked.
        var blocks = new List<BlockProposal>();
        foreach (var defender in Majik.Core.Services.ApnapOrdering.Players(combat.AttackedPlayers, attacker))
        {
            if (defender.HasLost) continue;
            var request = new BlockRequest(
                defender, combat.AttackingCreatures(defender),
                CombatDeclarationRules.EligibleBlockers(defender, _effects), _effects, _attackRestrictions);
            var declaring = new DeclarationContext(defender, agents[defender], step.AsSeenBy(defender), _effects, _bus);
            blocks.Add(await BlockDeclaring.RunAsync(request, declaring, ct));
        }

        // CR 509.1g, 509.1h — committed BEFORE the declare-blockers priority
        // window runs: an ability used in this step reads who blocks what
        // (Eiganjo's "target attacking or blocking creature"; ninjutsu, CR
        // 702.49).
        BlockDeclaring.Commit(blocks, combat, _bus);

        // CR 509.4 — the declare-blockers step grants priority AFTER blockers
        // are declared and their "whenever ~ blocks / becomes blocked" triggers
        // (CR 509.1h) have fired. Same priority round as above: pending triggers
        // go on the stack, SBAs run, the stack resolves, players respond — all
        // BEFORE combat damage is dealt.
        if (grantStepPriority != null)
        {
            await grantStepPriority(Majik.Core.StateMachine.StepStateType.DeclareBlockers, ct);
        }

        // CR 510.1 — the combat damage step begins; its first action is to
        // assign and deal the damage. Who deals and receives it is read from
        // the combat as it is now: a creature put onto the battlefield
        // attacking or blocking since is in (CR 508.4, 509.4; one that arrived
        // attacking after blockers were declared is unblocked), one that left
        // is out (CR 506.4).
        enterStep?.Invoke(Majik.Core.StateMachine.StepStateType.CombatDamage);

        // CR 510.4 — two combat damage steps when an attacking or blocking
        // creature has first strike or double strike as the first one begins.
        var hasFirstOrDoubleStrike = combat.AttackingOrBlocking().Any(c =>
            CombatAbilities.HasFirstStrike(c) || CombatAbilities.HasDoubleStrike(c));

        if (hasFirstOrDoubleStrike)
        {
            await AssignAndDealDamage(combat, DamageStep.FirstStrike, agents, ctx, ct);
            await CleanupAfterDamageAsync(game);
            await AssignAndDealDamage(combat, DamageStep.Regular, agents, ctx, ct);
            await CleanupAfterDamageAsync(game);
        }
        else
        {
            await AssignAndDealDamage(combat, DamageStep.SingleStep, agents, ctx, ct);
            await CleanupAfterDamageAsync(game);
        }

        combat.MarkCombatDamageDealt();

        // CR 511.3 — combat is over: every creature is removed from combat, so
        // one that was attacking or blocking is no longer reported as such in
        // the post-combat main phase (or a later combat). A turn with its own
        // end of combat step does it as that step ends.
        if (!TurnEndsCombat) EndCombat(game, _bus);
    }

    /// <summary>
    /// CR 511.3 — the game's combat ends: <see cref="Majik.Core.Domain.DomainEvents.CombatEndedEvent"/>
    /// while it is still as it was, then every creature is removed from
    /// combat. Nothing happens in a game that is in no combat.
    /// </summary>
    internal static void EndCombat(Majik.Core.Game.Game game, IEventBus? events)
    {
        if (game.Combat is not { } combat) return;
        events?.Publish(new Majik.Core.Domain.DomainEvents.CombatEndedEvent(combat));
        game.EndCombat();
    }

    private enum DamageStep { SingleStep, FirstStrike, Regular }

    /// <summary>
    /// #4125 — CR 510.1, 510.2: every attacking and blocking creature's
    /// combat damage for the step is assigned first, from the creatures as
    /// they are now (<see cref="CombatDamageAssignment"/>), then all of it is
    /// dealt, each through the damage funnel.
    /// </summary>
    private async Task AssignAndDealDamage(
        CombatState combat,
        DamageStep step,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        GameContext ctx,
        CancellationToken ct)
    {
        // CR 506.4 — only the creatures in combat now deal and receive combat
        // damage. An attacker that became blocked stays blocked when every
        // creature blocking it has left combat (CR 509.1h), and one attacking
        // a planeswalker that has left attacks nothing (CR 506.4c).
        var attackers = combat.AttackingCreatures()
            // CR 800.4e — combat damage that would be assigned to a player who
            // has left the game is not assigned. The creature attacking them is
            // still an attacking creature; it deals no combat damage.
            .Where(attacker => combat.DefenderOf(attacker) is not Player { HasLost: true })
            .Select(attacker => new CombatDamageAssignment.AttackingCreature(
                attacker,
                combat.DefenderOf(attacker),
                combat.BlockersOf(attacker),
                combat.IsBlocked(attacker)))
            .ToList();

        // CR 510.1c-d — a division among two or more creatures (or a
        // trampler's excess) is its controller's choice: the attacking
        // player's for attackers, each blocker's controller's for blockers
        // (CR 802.5).
        var attackingAgent = agents[combat.AttackingPlayer];
        CombatDamageChooser attackingChooses = (choice, c) => attackingAgent.ChooseCombatDamageAssignmentAsync(ctx, choice, c);
        CombatDamageChooser defendingChooses = (choice, c) =>
            agents[((Permanent)choice.Source).Controller!].ChooseCombatDamageAssignmentAsync(ctx, choice, c);
        var assigned = await CombatDamageAssignment.AssignAsync(
            attackers, c => CreatureDealsDamageThisStep(c, step), attackingChooses, defendingChooses, ct,
            combat.DefendingPlayers).ConfigureAwait(false);

        // CR 510.2 — all combat damage of the step is dealt at once: one
        // lifelink gain per source (CR 119.9, 702.15b).
        using var simultaneous = Majik.Core.Effects.DamageFunnel.Simultaneously();
        foreach (var damage in assigned)
        {
            switch (damage.Target)
            {
                case Player p:
                    DealDamageToPlayer(damage.Source, p, damage.Amount);
                    break;
                case Permanent pw when pw.IsEffectivePlaneswalker() && !pw.IsEffectivelyCreature():
                    DealDamageToPlaneswalker(damage.Source, pw, damage.Amount);
                    break;
                case Permanent creature:
                    DealDamageToCreature(damage.Source, creature, damage.Amount);
                    break;
            }
        }
    }

    private static bool CreatureDealsDamageThisStep(Permanent c, DamageStep step) => step switch
    {
        DamageStep.SingleStep => true,
        DamageStep.FirstStrike => CombatAbilities.HasFirstStrike(c) || CombatAbilities.HasDoubleStrike(c),
        DamageStep.Regular => !CombatAbilities.HasFirstStrike(c) || CombatAbilities.HasDoubleStrike(c),
        _ => true,
    };

    private void DealDamageToCreature(Permanent source, Permanent target, int amount)
    {
        // CR 702.16e — protection's prevention is a rule effect on the bus
        // (ProtectionDamagePrevention, #3892), applied inside the funnel.
        // #3991 — the one damage funnel: the bus applies once (a creature
        // target keys creature replacements; an animated non-creature land is
        // dealt the raw amount), then wither / infect counters, deathtouch and
        // lifelink are read from the source.
        var dealt = Majik.Core.Effects.DamageFunnel.Deal(target, amount, source, combat: true, bus: _replacements, events: _bus);
        if (dealt <= 0) return;
    }

    private void DealDamageToPlaneswalker(Permanent source, Permanent target, int amount)
    {
        // #3991 — through the funnel (CR 120.3c loyalty removal, lifelink).
        var dealt = Majik.Core.Effects.DamageFunnel.Deal(target, amount, source, combat: true, bus: _replacements, events: _bus);
        if (dealt <= 0) return;
    }

    private void DealDamageToPlayer(Permanent source, Player target, int amount)
    {
        if (target.HasLost) return; // CR 104.2 — game over for this player

        // #3991 — through the funnel: life loss or infect poison (CR 702.90c),
        // and lifelink (CR 702.15b).
        var dealt = Majik.Core.Effects.DamageFunnel.Deal(target, amount, source, combat: true, bus: _replacements, events: _bus);
        if (dealt <= 0) return;
        // CR 702.180b — Toxic N. A creature with toxic N that deals combat
        // damage to a player causes that player to ALSO get N poison counters,
        // in addition to (not instead of) the normal effect of the damage. This
        // is independent of infect: an infect+toxic source deals its damage as
        // poison (infect form) AND adds the toxic N poison on top. The toxic
        // value is the cumulative sum of every toxic marker (CR 702.180c). The
        // 10-poison loss is picked up by the next SBA pass (CR 704.5c).
        var toxic = CombatAbilities.GetToxic(source);
        if (toxic > 0)
        {
            target.AddPoisonCounters(toxic);
        }
    }

    private async Task CleanupAfterDamageAsync(Majik.Core.Game.Game game)
    {
        await _sba.CheckStateBasedActionsAsync(
            game.Players,
            game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList()).ConfigureAwait(false);
    }
}
