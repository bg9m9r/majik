using Majik.Core.Cards;
using Majik.Core.Costs;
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
///   1. ask attacker's agent for attackers → tap each (Vigilance skip)
///   2. begin the declare blockers step; ask defender's agent for blockers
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
    private readonly Majik.Core.Effects.ReplacementBus? _replacements;
    private readonly AttackRestrictionRegistry? _attackRestrictions;
    private readonly Majik.Core.Effects.ContinuousEffectsService? _effects;

    /// <param name="effects">The game's continuous-effects service, read to
    /// check declarations against "can't attack / block" effects; null reads
    /// each creature's own.</param>
    public CombatFlow(IEventBus bus, StateBasedActions sba,
        Majik.Core.Effects.ReplacementBus? replacements = null,
        AttackRestrictionRegistry? attackRestrictions = null,
        Majik.Core.Effects.ContinuousEffectsService? effects = null)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _sba = sba ?? throw new ArgumentNullException(nameof(sba));
        _replacements = replacements;
        _attackRestrictions = attackRestrictions;
        _effects = effects;
    }

    /// <summary>The attack restrictions this combat reads, when the game gave
    /// it its own; null reads the ambient registry.</summary>
    public AttackRestrictionRegistry? AttackRestrictions => _attackRestrictions;

    /// <summary>CR 511.3 — set by a turn that runs its own end of combat step:
    /// the creatures stay attacking and blocking through that step, and the
    /// turn removes them from combat as it ends. Unset, combat ends with the
    /// damage step.</summary>
    public bool TurnEndsCombat { get; set; }

    /// <summary>
    /// CR 508.1 / 509.1 — a seat's declaration the engine received illegal.
    /// A remote seat's declaration is checked before it reaches the engine
    /// (the prompt stays open with the reason), so this is a bot or scripted
    /// seat's defect: it is reported as a contained fault and the declaration
    /// is replaced by the nearest legal one.
    /// </summary>
    private static void ReportIllegalDeclaration(Player player, string kind, string reason) =>
        Majik.Core.Game.EngineDiagnostics.Report(
            new IllegalCombatDeclarationException(reason),
            $"{player.Name} declared illegal {kind}; the engine corrected the declaration");

    /// <summary>The engine's correction of an illegal declaration is itself
    /// illegal: an engine defect (the corrections are built to be legal). It
    /// is reported and the correction stands, so the game goes on.</summary>
    private static void ReportIllegalCorrection(Player player, string kind, string reason) =>
        Majik.Core.Game.EngineDiagnostics.Report(
            new IllegalCombatDeclarationException(reason),
            $"{player.Name}: the engine's correction of illegal {kind} is still illegal");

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
    public async Task RunCombatAsync(
        Player attacker,
        Player defender,
        IPlayerAgent attackerAgent,
        IPlayerAgent defenderAgent,
        IReadOnlyList<Permanent> attackers,
        GameContext ctx,
        CancellationToken ct = default,
        Func<Majik.Core.StateMachine.StepStateType, CancellationToken, Task>? grantStepPriority = null,
        Action<Majik.Core.StateMachine.StepStateType>? enterStep = null)
    {
        var attackPlan = await attackerAgent.DeclareAttackersAsync(ctx, attackers, ct);

        // CR 508.1 — every seat's declaration obeys the restrictions and as
        // many requirements as they allow ("attacks each combat if able",
        // CR 508.1d). A remote seat's was checked before it got here; a bot or
        // scripted seat's illegal one is reported and replaced by the nearest
        // legal one, which is checked again.
        var restrictions = _attackRestrictions ?? AttackRestrictionRegistryProvider.Current;
        var players = ctx.AllPlayers.Count > 0 ? ctx.AllPlayers : new[] { attacker, defender };
        if (CombatDeclarationRules.ValidateAttacks(
                attackPlan, attackers, attacker, defender, players, _effects, restrictions) is { } badAttack)
        {
            ReportIllegalDeclaration(attacker, "attackers", badAttack);
            attackPlan = CombatDeclarationRules.RepairAttacks(
                attackPlan, attackers, attacker, defender, players, _effects, restrictions);
            if (CombatDeclarationRules.ValidateAttacks(
                    attackPlan, attackers, attacker, defender, players, _effects, restrictions) is { } stillBad)
            {
                ReportIllegalCorrection(attacker, "attackers", stillBad);
            }
        }

        // CR 508.1g — "can't attack [defender] unless its controller pays
        // {cost}" (Ghostly Prison / Propaganda / Sphere of Safety). The cost
        // is part of declaring the attacker; a creature whose tax goes unpaid
        // was never legally declared, so it is removed from the attack before
        // it taps or fires its "attacks" trigger.
        var beforeTaxes = attackPlan;
        attackPlan = await ChargeAttackTaxesAsync(attacker, attackerAgent, attackPlan, ctx, ct);

        // CR 506.5 / 508.1g — an attacker dropped for an unpaid tax can leave
        // the rest breaking a restriction (a creature that can't attack alone,
        // now alone). Check what is left and correct it; this is the rules
        // working, not a seat's mistake, so it is not reported.
        if (!ReferenceEquals(attackPlan, beforeTaxes)
            && CombatDeclarationRules.ValidateAttacks(
                attackPlan, attackers, attacker, defender, players, _effects, restrictions) is not null)
        {
            attackPlan = CombatDeclarationRules.RepairAttacks(
                attackPlan, attackers, attacker, defender, players, _effects, restrictions);
            if (CombatDeclarationRules.ValidateAttacks(
                    attackPlan, attackers, attacker, defender, players, _effects, restrictions) is { } stillBad)
            {
                ReportIllegalCorrection(attacker, "attackers after attack taxes", stillBad);
            }
        }

        // CR 508.1g, 508.1j — the optional costs to attack ("You may exert this
        // creature as it attacks", CR 701.43d) are chosen and paid as part of
        // the declaration. Their linked "When you do" abilities trigger with
        // the abilities that trigger on the declaration (CR 508.1m).
        var whenYouDo = await PayOptionalAttackCostsAsync(attacker, attackerAgent, attackPlan, ctx, ct);

        CombatMembershipRegistryProvider.Current.BeginCombat(attacker, defender, players);

        // CR 508.1k / 506.5 — every declared attacker is an attacking creature
        // before any "attacks" trigger is checked, so a trigger that reads the
        // whole declaration (exalted's "attacks alone", battle cry's "each
        // other attacking creature") sees all of it from the first event on.
        foreach (var decl in attackPlan.Attackers)
        {
            CombatMembershipRegistryProvider.Current.RecordAttacker(decl);
        }

        foreach (var decl in attackPlan.Attackers)
        {
            if (!CombatAbilities.HasVigilance(decl.Attacker))
            {
                Majik.Core.Primitives.Fx.Tap(decl.Attacker, decl.Attacker.Controller);
            }
            // CR 508.1f — per-attacker "attacks" event so triggered abilities
            // ("Whenever ~ attacks, …") can fire on declaration.
            _bus.Publish(new Majik.Core.Domain.DomainEvents.CreatureAttacksEvent(
                decl.Attacker, decl.DefendingPlayerOrPlaneswalker));
        }

        if (attackPlan.Attackers.Count == 0)
        {
            CombatMembershipRegistryProvider.Current.Clear();
            return;
        }

        // CR 508.1m, 603.3 — the linked abilities of the costs paid above wait
        // with the "attacks" triggers for the step's priority.
        if (whenYouDo.Count > 0 && Majik.Core.Abilities.TriggerManagerRegistry.Get() is { } pendingTriggers)
        {
            foreach (var linked in whenYouDo) pendingTriggers.EnqueuePending(linked);
        }

        // CR 508.4 — the declare-attackers step grants priority AFTER attackers
        // are declared and their "whenever ~ attacks" triggers (CR 508.1f) have
        // fired. Run a full priority round here so those pending triggers are put
        // on the stack (CR 603.3), state-based actions are checked (CR 704), the
        // stack resolves, and both players may respond — all BEFORE blockers are
        // declared. Without this, attack triggers (Goblin Guide, etc.) sat
        // pending and only drained after combat damage, far too late.
        // CR 508.1k — the declared attackers were recorded above, so "target
        // attacking creature" (Quicksand) can be used in this step's priority
        // round. The registry is a set; the final record below re-records the
        // narrowed plan.
        if (grantStepPriority != null)
        {
            await grantStepPriority(Majik.Core.StateMachine.StepStateType.DeclareAttackers, ct);
        }

        // CR 506.4 — an attacker that left the battlefield or was removed from
        // combat during the declare-attackers priority round no longer deals
        // or receives combat damage, even one that is back as a new object
        // (CR 400.7, a flickered creature).
        if (grantStepPriority != null
            && attackPlan.Attackers.Any(a => !StillInCombat(a.Attacker)))
        {
            attackPlan = new CombatPlan(attackPlan.Attackers.Where(a => StillInCombat(a.Attacker)).ToList());
        }

        // CR 508.4, 508.8 — creatures put onto the battlefield attacking in
        // this step (an attack trigger's tokens) are attacking too, even when
        // every declared attacker is gone.
        attackPlan = WithPutAttacking(attackPlan);
        if (attackPlan.Attackers.Count == 0)
        {
            CombatMembershipRegistryProvider.Current.Clear();
            return;
        }

        // CR 508 — record the finalized attacker set (after tax pruning and
        // left-battlefield narrowing) into the live combat-membership registry
        // BEFORE the declare-blockers half runs, so an ability activated in a
        // combat priority window reads a faithful "is attacking" membership
        // (Eiganjo's "target attacking or blocking creature" gate). Recorded
        // here rather than in the declare loop above so an un-declared (unpaid
        // tax) or removed attacker is never counted.
        var membership = CombatMembershipRegistryProvider.Current;
        foreach (var decl in attackPlan.Attackers)
        {
            membership.RecordAttacker(decl);
        }

        await RunCombatFromBlocksAsync(
            attacker, defender, defenderAgent, attackPlan, ctx, ct, grantStepPriority, attackerAgent, enterStep);
    }

    /// <summary>
    /// CR 509+ — the post-declaration half of combat: blocker declaration,
    /// block triggers (CR 509.1h), the declare-blockers priority window
    /// (CR 509.4), and the damage steps (CR 510). Called by
    /// <see cref="RunCombatAsync"/> on the normal path and directly by the
    /// sim combat-state resume (root block search) with a rebound attack plan
    /// whose declaration ALREADY happened live (attackers tapped, attack
    /// triggers fired) — re-running the declaration half there would
    /// double-fire CR 508.1f triggers.
    /// </summary>
    public async Task RunCombatFromBlocksAsync(
        Player attacker,
        Player defender,
        IPlayerAgent defenderAgent,
        CombatPlan attackPlan,
        GameContext ctx,
        CancellationToken ct = default,
        Func<Majik.Core.StateMachine.StepStateType, CancellationToken, Task>? grantStepPriority = null,
        IPlayerAgent? attackerAgent = null,
        Action<Majik.Core.StateMachine.StepStateType>? enterStep = null)
    {
        // CR 508 — the sim-resume entry calls this method directly with an
        // attack plan whose declaration already happened live; (re)record the
        // attackers so the membership registry is populated on BOTH entry paths
        // (idempotent — the registry is a set).
        var membership = CombatMembershipRegistryProvider.Current;
        if (membership.Parties is null)
        {
            membership.BeginCombat(
                attacker, defender, ctx.AllPlayers.Count > 0 ? ctx.AllPlayers : new[] { attacker, defender });
        }
        foreach (var decl in attackPlan.Attackers)
        {
            membership.RecordAttacker(decl);
        }

        // CR 509.1 — declaring blockers is the first thing the declare blockers
        // step does, from the creatures as they are then: the candidates, and
        // with them every restriction and requirement checked below.
        enterStep?.Invoke(Majik.Core.StateMachine.StepStateType.DeclareBlockers);
        var blockers = CombatDeclarationRules.EligibleBlockers(defender, _effects);
        var attacking = attackPlan.Attackers.Select(a => a.Attacker).ToList();
        var blockPlan = await defenderAgent.DeclareBlockersAsync(
            ctx.AtStep(Majik.Core.StateMachine.StepStateType.DeclareBlockers), attacking, blockers, ct);

        // CR 509.1 — every seat's declaration obeys the restrictions and
        // requirements (a remote seat's was checked before it got here).
        if (CombatDeclarationRules.ValidateBlocks(blockPlan, attacking, blockers, _effects) is { } badBlock)
        {
            ReportIllegalDeclaration(defender, "blockers", badBlock);
            blockPlan = CombatDeclarationRules.RepairBlocks(blockPlan, attacking, blockers, _effects);
            if (CombatDeclarationRules.ValidateBlocks(blockPlan, attacking, blockers, _effects) is { } stillBad)
            {
                ReportIllegalCorrection(defender, "blockers", stillBad);
            }
        }

        // CR 509 — record declared blockers into the live combat-membership
        // registry BEFORE the declare-blockers priority window runs, so an
        // ability activated in response reads a faithful "is blocking"
        // membership (Eiganjo's "target attacking or blocking creature" gate).
        foreach (var b in blockPlan.Blockers)
        {
            membership.RecordBlock(b);
        }
        // CR 509.1h — from here each attacker is blocked or unblocked, which
        // an ability used in this step reads (ninjutsu, CR 702.49).
        membership.MarkBlockersDeclared();

        // CR 509.1h — per-blocker "blocks" event so "Whenever ~ blocks a
        // creature, …" triggers (Brimaz, King of Oreskos) can fire on
        // declaration. One event per blocker→attacker pairing, naming the
        // blocked attacker so the trigger can act on that specific creature.
        foreach (var b in blockPlan.Blockers)
        {
            _bus.Publish(new Majik.Core.Domain.DomainEvents.CreatureBlocksEvent(
                b.Blocker, b.Attacker));
        }

        // CR 509.4 — the declare-blockers step grants priority AFTER blockers
        // are declared and their "whenever ~ blocks / becomes blocked" triggers
        // (CR 509.1h) have fired. Same priority round as above: pending triggers
        // go on the stack, SBAs run, the stack resolves, players respond — all
        // BEFORE combat damage is dealt.
        if (grantStepPriority != null)
        {
            await grantStepPriority(Majik.Core.StateMachine.StepStateType.DeclareBlockers, ct);
        }

        // CR 508.4, 509.4 — and those put onto the battlefield attacking or
        // blocking since: an attacker that arrives now is unblocked.
        attackPlan = WithPutAttacking(attackPlan);
        blockPlan = new BlockPlan(blockPlan.Blockers.Concat(membership.PutBlocking()).ToList());

        // CR 510.1 — the combat damage step begins; its first action is to
        // assign and deal the damage.
        enterStep?.Invoke(Majik.Core.StateMachine.StepStateType.CombatDamage);

        var blockersByAttacker = blockPlan.Blockers
            .GroupBy(b => b.Attacker)
            .ToDictionary(g => g.Key, g => g.ToList());

        var hasFirstOrDoubleStrike = attackPlan.Attackers.Any(a =>
                CombatAbilities.HasFirstStrike(a.Attacker) || CombatAbilities.HasDoubleStrike(a.Attacker))
            || blockPlan.Blockers.Any(b =>
                CombatAbilities.HasFirstStrike(b.Blocker) || CombatAbilities.HasDoubleStrike(b.Blocker));

        if (hasFirstOrDoubleStrike)
        {
            await AssignAndDealDamage(attackPlan, blockersByAttacker, defender, DamageStep.FirstStrike, attackerAgent, defenderAgent, ctx, ct);
            await CleanupAfterDamageAsync(attacker, defender);
            await AssignAndDealDamage(attackPlan, blockersByAttacker, defender, DamageStep.Regular, attackerAgent, defenderAgent, ctx, ct);
            await CleanupAfterDamageAsync(attacker, defender);
        }
        else
        {
            await AssignAndDealDamage(attackPlan, blockersByAttacker, defender, DamageStep.SingleStep, attackerAgent, defenderAgent, ctx, ct);
            await CleanupAfterDamageAsync(attacker, defender);
        }

        membership.MarkCombatDamageDealt();

        // CR 511.3 — combat is over: drop the combat-state membership so a
        // creature that was attacking / blocking this combat is no longer
        // reported as such in the post-combat main phase (or a later combat).
        // A turn with its own end of combat step does it as that step ends.
        if (!TurnEndsCombat) membership.Clear();
    }

    /// <summary>
    /// CR 508.1g, 508.1j — each declared attacker's optional costs to attack:
    /// "You may exert this creature as it attacks" (CR 701.43d,
    /// <see cref="Majik.Core.Keywords.ExertAsItAttacksAbility"/>). The
    /// attacking player chooses, the cost is paid through
    /// <see cref="Majik.Core.Keywords.ExertAction"/>, and the linked "When you
    /// do" abilities of the costs paid are returned, to trigger with the
    /// declaration's other abilities (CR 508.1m, 607.2h).
    /// </summary>
    private async Task<IReadOnlyList<Majik.Core.Abilities.ITriggeredAbility>> PayOptionalAttackCostsAsync(
        Player attackingPlayer,
        IPlayerAgent attackerAgent,
        CombatPlan plan,
        GameContext ctx,
        CancellationToken ct)
    {
        List<Majik.Core.Abilities.ITriggeredAbility>? linked = null;
        foreach (var decl in plan.Attackers)
        {
            var costs = decl.Attacker.EffectiveAbilities
                .OfType<Majik.Core.Keywords.ExertAsItAttacksAbility>()
                .Where(a => a.MayBePaid(ctx.TurnNumber))
                .ToList();
            foreach (var cost in costs)
            {
                var pays = await attackerAgent.ChooseOptionalAsync(
                    $"Exert {decl.Attacker.Name} as it attacks? {cost.Description}",
                    cost.Intent, decl.Attacker.Name, ct).ConfigureAwait(false);
                if (!pays) continue;
                if (!Majik.Core.Keywords.ExertAction.Exert(decl.Attacker, attackingPlayer, _bus)) continue;
                if (cost.Paid(attackingPlayer, ctx.TurnNumber) is { } trigger) (linked ??= new()).Add(trigger);
            }
        }
        return linked ?? (IReadOnlyList<Majik.Core.Abilities.ITriggeredAbility>)Array.Empty<Majik.Core.Abilities.ITriggeredAbility>();
    }

    /// <summary>
    /// CR 508.1g — charge each declared attacker's "unless its controller
    /// pays {cost}" tax (Ghostly Prison / Propaganda / Sphere of Safety),
    /// returning a pruned <see cref="CombatPlan"/> with the unpaid attackers
    /// removed. An attacker whose declared target is protected by an active
    /// <see cref="PayPerAttackerRestriction"/> must have its per-attacker cost
    /// paid (the controller both CAN pay and CHOOSES to, mirroring
    /// <see cref="Majik.Core.Keywords.WardEffect.Resolve"/>); a creature with
    /// no active tax on its target is untouched.
    ///
    /// The cost is a real mana payment (<see cref="ManaCostCost"/>) charged
    /// against the attacking player's pool via <see cref="ICost.Pay"/>, so the
    /// {2}/{X} comes out of floated mana exactly as a manual declare-attackers
    /// payment would. A creature whose controller can't or won't pay is
    /// "un-declared" (CR 508.1g — the declaration was illegal): it is dropped
    /// from the plan so it never taps, never fires its "attacks" trigger, and
    /// deals no damage. Multiple paywalls on the same defender stack additively
    /// (two Ghostly Prisons → {4} per attacker).
    /// </summary>
    private async Task<CombatPlan> ChargeAttackTaxesAsync(
        Player attackingPlayer,
        IPlayerAgent attackerAgent,
        CombatPlan plan,
        GameContext ctx,
        CancellationToken ct)
    {
        // Prefer the explicitly-injected registry (tests); otherwise consult
        // the per-game ambient registry that Ghostly-Prison-class enchantments
        // register their paywalls onto (production via Game.EnterScope).
        var registry = _attackRestrictions ?? AttackRestrictionRegistryProvider.Current;
        if (plan.Attackers.Count == 0)
        {
            return plan;
        }

        // Reset every paywall's paid-marks before this combat's declaration so a
        // creature paid-for last combat must pay again this combat (the tax is
        // per declare-attackers — CR 508.1g — not a permanent unlock).
        foreach (var r in registry.Active.OfType<PayPerAttackerRestriction>())
        {
            r.ClearForTurn();
        }

        var kept = new List<Majik.Core.Players.Agents.AttackerDeclaration>(plan.Attackers.Count);
        var anyDropped = false;

        foreach (var decl in plan.Attackers)
        {
            // Only attackers whose declared defender is protected by a paywall
            // owe a tax; everything else attacks for free.
            if (registry.MayAttack(decl.Attacker, decl.DefendingPlayerOrPlaneswalker))
            {
                kept.Add(decl);
                continue;
            }

            // Sum the per-attacker cost across every paywall protecting this
            // defender (attack taxes are all generic mana, so total the values
            // and rebuild a single generic cost — CR 508.1g checked per
            // restriction).
            var owed = registry.Active
                .OfType<PayPerAttackerRestriction>()
                .Where(r => r.Protects(decl.DefendingPlayerOrPlaneswalker))
                .ToList();

            if (owed.Count == 0)
            {
                // A non-payment restriction blocks this attacker outright.
                anyDropped = true;
                continue;
            }

            var totalGeneric = owed.Sum(r => r.CostPerAttacker.TotalValue);
            var cost = new ManaCostCost(
                Majik.Core.ValueObjects.ManaCost.Zero.AddGenericCost(totalGeneric));

            // CR 508.1g — the controller pays only if they both CAN and CHOOSE
            // to. Ask the agent (declarative Yes/No) before charging; a
            // decline or an unaffordable cost un-declares the attacker.
            // CR 601.2g / 605.3a — the tax is paid like any mana cost: from the
            // floating pool and the player's untapped mana sources, which the
            // player chooses (or leaves to auto-pay) once they agree to pay.
            var paid = false;
            var resolver = new Majik.Core.Costs.ManaPaymentResolver(_effects, _bus);
            if (Majik.Core.Costs.ActivationMana.CanProduce(attackingPlayer, cost.Cost, resolver))
            {
                var question = totalGeneric > 0
                    ? $"Pay {{{totalGeneric}}} for {decl.Attacker.Name} to attack?"
                    : $"Declare {decl.Attacker.Name} as an attacker?";
                var wantsToPay = await attackerAgent.ChooseYesNoAsync(
                    ctx, question, decl.Attacker.Name, ct).ConfigureAwait(false);
                if (wantsToPay
                    && await Majik.Core.Costs.ActivationMana.EnsureInPoolAsync(
                        attackingPlayer, cost.Cost, decl.Attacker, attackerAgent, ctx, resolver, ct).ConfigureAwait(false)
                    && cost.CanPay(attackingPlayer))
                {
                    cost.Pay(attackingPlayer);
                    paid = true;
                }
            }

            if (paid)
            {
                foreach (var r in owed) r.MarkPaid(decl.Attacker);
                kept.Add(decl);
            }
            else
            {
                anyDropped = true;
            }
        }

        return anyDropped ? new CombatPlan(kept) : plan;
    }

    /// <summary>#4431 — <paramref name="plan"/> with every creature put onto
    /// the battlefield attacking (<see cref="EntersAttacking"/>) added.</summary>
    private static CombatPlan WithPutAttacking(CombatPlan plan)
    {
        var added = CombatMembershipRegistryProvider.Current.PutAttacking()
            .Where(a => a.Attacker.Zone == ZoneType.Battlefield
                && plan.Attackers.All(d => !ReferenceEquals(d.Attacker, a.Attacker)))
            .ToList();
        return added.Count == 0 ? plan : new CombatPlan(plan.Attackers.Concat(added).ToList());
    }

    private enum DamageStep { SingleStep, FirstStrike, Regular }

    /// <summary>
    /// #4125 — CR 510.1, 510.2: every attacking and blocking creature's
    /// combat damage for the step is assigned first, from the creatures as
    /// they are now (<see cref="CombatDamageAssignment"/>), then all of it is
    /// dealt, each through the damage funnel.
    /// </summary>
    private async Task AssignAndDealDamage(
        CombatPlan attackPlan,
        Dictionary<Permanent, List<Majik.Core.Players.Agents.BlockerDeclaration>> blockersByAttacker,
        Player defender,
        DamageStep step,
        IPlayerAgent? attackerAgent,
        IPlayerAgent defenderAgent,
        GameContext ctx,
        CancellationToken ct)
    {
        // CR 506.4 — a creature removed from combat neither deals nor receives
        // combat damage; the attacker it was blocking stays blocked (CR 509.1h).
        var attackers = attackPlan.Attackers
            .Where(decl => StillInCombat(decl.Attacker))
            .Select(decl =>
            {
                var blocked = blockersByAttacker.TryGetValue(decl.Attacker, out var blocks) && blocks.Count > 0;
                return new CombatDamageAssignment.AttackingCreature(
                    decl.Attacker,
                    decl.DefendingPlayerOrPlaneswalker,
                    blocked ? blocks!.Select(b => b.Blocker).Where(StillInCombat).ToList() : Array.Empty<Permanent>(),
                    blocked);
            })
            .ToList();

        // CR 510.1c-d — a division among two or more creatures (or a
        // trampler's excess) is its controller's choice: the attacking
        // player's for attackers, the defending player's for blockers.
        CombatDamageChooser? attackingChooses = attackerAgent is null ? null
            : (choice, c) => attackerAgent.ChooseCombatDamageAssignmentAsync(ctx, choice, c);
        CombatDamageChooser defendingChooses = (choice, c) => defenderAgent.ChooseCombatDamageAssignmentAsync(ctx, choice, c);
        var assigned = await CombatDamageAssignment.AssignAsync(
            attackers, c => CreatureDealsDamageThisStep(c, step), attackingChooses, defendingChooses, ct).ConfigureAwait(false);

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

    /// <summary>CR 506.4 — on the battlefield and not removed from combat.</summary>
    private static bool StillInCombat(Permanent creature) =>
        creature.Zone == ZoneType.Battlefield
        && !CombatMembershipRegistryProvider.Current.WasRemovedFromCombat(creature);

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

        // CR 903.10a — combat damage a commander deals to a player is counted
        // by the game, per commander card and player. Being a commander is the
        // card's (CR 903.3), whatever kind of permanent it is now. The loss is
        // a state-based action (CR 704.6c, CommanderDamageCheck), not flipped
        // here.
        if (target.Game?.Commanders is { } commanders && commanders.IsCommander(source))
        {
            commanders.NoteCombatDamage(source, target, dealt);
        }

    }

    private async Task CleanupAfterDamageAsync(Player attacker, Player defender)
    {
        await _sba.CheckStateBasedActionsAsync(
            new[] { attacker, defender },
            attacker.Zones.Battlefield.GetCards()
                .Concat(defender.Zones.Battlefield.GetCards())
                .ToList()).ConfigureAwait(false);
    }
}
