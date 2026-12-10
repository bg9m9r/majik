using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Charming Prince (Throne of Eldraine / Wilds of
/// Eldraine, {1}{W}).
///
/// Creature — Human Noble 2/2. Oracle text:
///   "When this creature enters, choose one —
///    • Scry 2.
///    • You gain 3 life.
///    • Exile another target creature you own. Return it to the
///      battlefield under your control at the beginning of the next
///      end step."
///
/// ## Implemented (v1)
/// - 2/2 Creature — Human Noble, mana cost {1}{W}. Color identity white
///   (derived from {W} pip per CR 202.2c). Mana value 2 (CR 202.3).
/// - <b>ETB modal triggered ability</b> (CR 700.2d — "Choose one —",
///   CR 603.1 / CR 603.6a): three modes, one chosen at resolve time via
///   <see cref="IPlayerAgent.ChooseModeAsync"/> (same sync-over-async
///   posture as <see cref="TirelessProvisionerFactory"/>). A per-card mode
///   selector is captured at factory time (mirrors
///   <see cref="PlagueEngineerFactory"/>'s <c>typeChooser</c>) so tests can
///   supply a deterministic mode without registering a full agent.
///
/// ## Modes
/// - <b>Mode 0 — Scry 2</b> (CR 701.20): runs the standard
///   <see cref="ScryAction"/> pipeline for N=2 (same as
///   <see cref="PreordainFactory"/>). Agent's
///   <see cref="IPlayerAgent.ChooseScryDecisionAsync"/> is consulted when
///   an agent is registered; otherwise falls back to all-bottom.
/// - <b>Mode 1 — You gain 3 life</b> (CR 119.3): identical to
///   <see cref="HealerOfTheGladeFactory"/>'s ETB — controller calls
///   <c>controller.GainLife(3)</c>.
/// - <b>Mode 2 — Blink: exile another target creature you own, return at
///   next end step</b> (CR 603.7 / CR 701.21):
///   - "creature you own" = <c>target.Owner == caster</c> checked at
///     resolve time (CR 608.2b). "Another" = distinct object from the
///     Prince itself (CR 115.5b).
///   - Exile: owner-routed zone moves (Battlefield → Exile).
///   - Delayed return: <see cref="DelayedTriggeredAbility"/> registered on
///     the supplied <see cref="TriggerManager"/> fires on the first
///     <see cref="StepStartedEvent"/> with <c>StepType == End</c> after
///     the ETB resolved. Return is "under your control" (the caster's
///     control — not necessarily the owner, but for the "you own"
///     predicate caster and owner are the same at this resolution).
///   - Same delayed-end-step pattern as
///     <see cref="PheliaExuberantShepherdFactory"/>.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — shape only, no agent, no
///   TriggerManager. Defaults to mode 1 (gain 3 life) for the shape-only
///   path (no-target, safest default). Suitable for dispatcher / structural
///   tests.
/// - <see cref="Create(Player, int, TriggerManager?)"/> — sets the
///   mode index at factory time via a captured closure. Mode 2
///   requires a non-null <paramref name="triggers"/> for the delayed-return
///   rider; without one the blink fires but no return is registered.
///
/// ## Deferred (v1 gaps)
/// - <b>True agent-driven mode prompt</b>: the mode is captured at factory
///   time for test convenience. When the engine's "mode choice on stack
///   entry" infrastructure ships (CR 700.2d prompt surface), the captured
///   <c>mode</c> closure becomes the wiring point for the agent call.
/// - <b>Token blink</b>: CR 111.8 — if a token is the blink target it
///   ceases to exist on exile; the return guard on <c>Zone == Exile</c>
///   cleanly no-ops (same posture as <see cref="PheliaExuberantShepherdFactory"/>).
/// </summary>
[CardName("Charming Prince")]
public static class CharmingPrinceFactory
{
    public const string CardName = "Charming Prince";
    public const string PrintedManaCost = "{1}{W}";
    public const int Power = 2;
    public const int Toughness = 2;

    /// <summary>Mode index for "Scry 2."</summary>
    public const int ModeScry = 0;
    /// <summary>Mode index for "You gain 3 life."</summary>
    public const int ModeGainLife = 1;
    /// <summary>Mode index for "Exile target creature you own; return next end step."</summary>
    public const int ModeBlink = 2;
    private const int LifeGainAmount = 3;
    private const int ScryAmount = 2;

    /// <summary>Printed mode labels, in oracle order (CR 700.2d).</summary>
    public static IReadOnlyList<string> Modes => new[]
    {
        "Scry 2.",
        "You gain 3 life.",
        "Exile another target creature you own. Return it to the battlefield under your control at the beginning of the next end step.",
    };

    private static readonly IReadOnlyList<BotIntent> ModeIntents = new[]
    {
        BotIntent.Draw,         // Scry 2 — card quality.
        BotIntent.Heal,         // Gain 3 life.
        BotIntent.Protection,   // Blink a creature — ETB value / protection.
    };

    /// <summary>
    /// Construct Charming Prince. The ETB trigger is attached for shape
    /// inspection; supplying a <see cref="TriggerManager"/> additionally
    /// registers it (and mode 2's delayed end-step return) on the bus.
    /// </summary>
    /// <remarks>
    /// <paramref name="mode"/> defaults to <see cref="ModeGainLife"/>
    /// since mode 2 (blink) requires a target to be useful — the bare
    /// <c>Create(owner)</c> call is suitable for dispatcher / structural
    /// tests. The mode is captured into the ETB effect closure so tests
    /// can exercise each arm without a full agent.
    /// </remarks>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="mode">Pre-selected mode (0=scry, 1=gain life, 2=blink).
    /// Overridden by a registered <see cref="IPlayerAgent"/> if one is
    /// present in <see cref="AgentRegistry"/>.</param>
    /// <param name="triggers">TriggerManager — required for bus-driven ETB
    /// and for mode 2's delayed end-step return. May be null.</param>
    public static Creature Create(Player owner, int mode = ModeGainLife, TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Noble });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // ETB triggered ability (CR 603.1 / CR 603.6a).
        //   "When this creature enters, choose one —
        //    • Scry 2.
        //    • You gain 3 life.
        //    • Exile another target creature you own. Return it to the
        //      battlefield under your control at the beginning of the next
        //      end step."
        // Modal body — mode is resolved via AgentRegistry (when an agent is
        // registered) or the supplied mode parameter.
        // Mode 2 declares a 0..1 target request (MinTargets=0 so modes 0/1
        // don't gate ETB when the unchosen mode 2 carries a target slot).
        // CR 700.2d — "choose one" pick count is 1.
        // ----------------------------------------------------------------
        TriggeredAbility? etbTrigger = null;
        var etbCondition = Triggers.OnEnterBattlefieldSelf(card);

        var etbEffect = new Effect(
            $"{CardName}: choose one — scry 2; you gain 3 life; blink creature you own",
            async ctx =>
            {
                if (etbTrigger == null) return;

                // CR 109.5, 603.3a — "you" is the ability's controller, as in the target spec.
                var controller = ctx.You(abilitySource);
                var chosenMode = await PickModeAsync(controller, mode, ctx).ConfigureAwait(false);

                switch (chosenMode)
                {
                    case ModeScry:
                        await ExecuteScryAsync(controller, ctx).ConfigureAwait(false);
                        break;

                    case ModeGainLife:
                        ExecuteGainLife(controller);
                        break;

                    case ModeBlink:
                        ExecuteBlink(etbTrigger, abilitySource, controller, ResolvingGame.Triggers(ctx, triggers));
                        break;
                }
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new IEffect[] { etbEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            // CR 700.2d — declare the "choose one —" mode request so the engine
            // prompts the controller's agent at stack entry (Rule 603.3) and
            // records the chosen mode on the ability; PickModeAsync reads it off
            // ResolutionContext.ChosenModes at resolve time (true agent-driven
            // mode prompt), falling back to the captured `mode` only when no
            // mode was recorded (the no-agent dispatcher path).
            modeRequest: new ModeRequest(
                Modes: Modes,
                MinModes: 1,
                MaxModes: 1,
                ModeIntents: ModeIntents),
            targetRequests: new[]
            {
                // Mode 2 target slot. MinTargets=0 so modes 0 and 1 don't
                // require a target to be chosen (CR 700.2d — only the
                // chosen mode's targeting is relevant).
                TargetRequest.For(
                    TargetSpec.Matching(
                        "another target creature you own",
                        static view => view.Game.AllPlayers
                            .SelectMany(p => p.Zones.Battlefield.GetCards())
                            .Creatures()
                            .Where(c => ReferenceEquals(c.Owner, view.Viewer))
                            .Where(c => !ReferenceEquals(c, view.SourceCard))
                            .Cast<object>()
                            .ToList(),
                        min: 0, max: 1),
                    BotIntent.Protection,
                    printedMinTargets: 1,
                    modeIndex: 2),
            });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        return card;
    }

    // ------------------------------------------------------------------
    // Mode helpers
    // ------------------------------------------------------------------

    /// <summary>
    /// Resolve the mode to execute. PREFERS the engine-recorded mode the
    /// controller's agent chose at STACK ENTRY (CR 700.2d / CR 603.3 — surfaced
    /// on <see cref="ResolutionContext.ChosenMode"/> by the
    /// <see cref="ModeRequest"/> the ETB declares); this is the true
    /// agent-driven mode prompt. Falls back to consulting a registered agent at
    /// resolve time (legacy posture), then to the captured
    /// <paramref name="defaultMode"/> (the factory-time mode parameter / no-agent
    /// dispatcher path).
    /// </summary>
    private static async ValueTask<int> PickModeAsync(Player controller, int defaultMode, ResolutionContext ctx)
    {
        // CR 700.2d — the engine prompted the agent at stack entry and recorded
        // the chosen mode on the trigger; honour it.
        if (ctx.ChosenMode is { } recorded && recorded >= 0 && recorded < Modes.Count)
        {
            return recorded;
        }

        if (!ctx.Decisions.IsSeated(controller)) return defaultMode;

        try
        {
            var pick = await ctx.Decisions.ModeAsync(
                    controller, ctx.Game,
                    modes: Modes,
                    intents: ModeIntents)
                .ConfigureAwait(false);

            return pick;
        }
        catch
        {
            // Agent hard-requires a non-null context or throws — fall back
            // to the deterministic default (same pattern as
            // TirelessProvisionerFactory).
        }

        return defaultMode;
    }

    /// <summary>
    /// Mode 0 — Scry 2 (CR 701.20). Identical to
    /// <see cref="PreordainFactory"/>'s scry body (N=2) without the draw.
    /// </summary>
    private static async ValueTask ExecuteScryAsync(Player controller, ResolutionContext ctx)
    {
        var peeked = ScryAction.Peek(controller, ScryAmount);
        if (ScryAction.NothingToSee(controller, ScryAmount, peeked)) return;

        ScryAction.ScryDecision decision;
        if (ctx.Decisions.IsSeated(controller))
        {
            decision = await ctx.Decisions.ScryAsync(controller, ctx.Game, peeked)
                .ConfigureAwait(false);
        }
        else
        {
            // Pre-agent default: all peeked cards to bottom.
            decision = new ScryAction.ScryDecision(
                ToBottom: peeked.ToList(),
                TopOrder: Array.Empty<ICard>());
        }

        ScryAction.Apply(controller, ScryAmount, decision);
    }

    /// <summary>
    /// Mode 1 — You gain 3 life (CR 119.3). Identical to
    /// <see cref="HealerOfTheGladeFactory"/>'s ETB body.
    /// </summary>
    private static void ExecuteGainLife(Player controller)
    {
        Fx.GainLife(controller, LifeGainAmount);
    }

    /// <summary>
    /// Mode 2 — Exile another target creature you own. Return it to the
    /// battlefield under your control at the beginning of the next end step
    /// (CR 603.7 / CR 701.21).
    ///
    /// "You own" = <c>target.Owner == controller</c> checked at resolution
    /// (CR 608.2b — illegal-at-resolve target → no-op). Same delayed
    /// end-step pattern as <see cref="PheliaExuberantShepherdFactory"/>.
    /// </summary>
    private static void ExecuteBlink(
        TriggeredAbility trigger,
        Permanent source,
        Player controller,
        TriggerManager? triggers)
    {
        var chosen = trigger.ChosenTargets;
        if (chosen.Count == 0 || chosen[0].Count == 0) return;
        if (chosen[0][0] is not Creature target) return;
        Permanent abilitySource = target;

        // CR 608.2b — resolution-time legality re-checks.
        if (target.Zone != ZoneType.Battlefield) return;
        if (ReferenceEquals(target, source)) return;           // "another"

        // "creature you own" — ownership check (not just control).
        // CR 108.3 — ownership is set at game start; for the purpose of
        // mode 2 the caster must OWN the target (distinct from Cloudshift's
        // "you control" predicate).
        if (!ReferenceEquals(target.Owner, controller)) return;

        var targetOwner = target.Owner!;

        // CR 701.21 — Exile. Owner-routed zone moves so LTB events fire.
        targetOwner.Zones.Battlefield.RemoveCard(target);
        targetOwner.Zones.Exile.AddCard(target);
        target.SetZone(ZoneType.Exile);

        // CR 603.7 — register a delayed end-step return.
        // Skipped when no TriggerManager is wired (shape-only tests).
        if (triggers == null) return;

        var resolvedAt = Majik.Core.Game.LogicalClockScope.Current.NextTimestamp();
        var returnEffect = new Effect(
            $"{CardName}: return exiled creature at next end step (CR 603.7)",
            () =>
            {
                // CR 111.8 — tokens cease to exist when they leave the
                // battlefield; defensively skip if the card has already
                // moved out of exile (e.g. second exile, SBA token cleanup).
                if (abilitySource.Zone != ZoneType.Exile) return;

                // "under your control" — return routes through the
                // controller (caster's) zone. Because "you own" was
                // enforced at exile time, controller == owner here.
                targetOwner.Zones.Exile.RemoveCard(abilitySource);
                targetOwner.Zones.Battlefield.AddCard(abilitySource);
                abilitySource.SetZone(ZoneType.Battlefield);
                abilitySource.SetController(controller);
            });

        var delayed = new DelayedTriggeredAbility(
            source: source,
            controller: controller,
            about: About.Objects(target),
            condition: new EventTriggerCondition<StepStartedEvent>(
                (e, _) => e.StepType == StepStateType.End
                          && e.Timestamp > resolvedAt),
            effects: new IEffect[] { returnEffect });

        triggers.RegisterDelayed(delayed);
    }
}
