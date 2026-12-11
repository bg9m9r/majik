using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.CardData.SpellTemplates.Templates.Bespoke;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Cabal Therapist (Modern Horizons, {B}).
///
/// Creature — Horror 1/1. Oracle text (verified against Scryfall 2026-06-02):
///   "Menace
///    At the beginning of your first main phase, you may sacrifice a creature.
///    When you do, choose a nonland card name, then target player reveals their
///    hand and discards all cards with that name."
///
/// ## The reflexive "you may [do X]; when you do, …" trigger (CR 603.2.2)
///
/// This is the SACRIFICE-cost sibling of the mana-rider reflexive trigger
/// ("you may pay {1}{C}. If you do, …" — Eldrazi Obligator, closed earlier).
/// The shape is: an OPTIONAL non-mana action (sacrifice a creature) on a
/// turn-based trigger whose <i>later clause</i> ("When you do, …") only fires
/// when the optional action is actually performed. We model it as a single
/// first-main-phase <see cref="TriggeredAbility"/>; at resolution the
/// controller's agent is prompted yes/no, and only on "yes" (and an actual
/// sacrifice) does the reflexive reveal-and-discard run.
///
/// ## Implemented (v1)
/// - Identity ({B} Creature — Horror 1/1) materialised from the embedded JSON
///   definition (<c>cabal-therapist.json</c>) via
///   <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
///   <see cref="CardDefinitionFactory.Build"/> — same posture as
///   <see cref="WeddingAnnouncementFactory"/> / <see cref="FlamebladeAdeptFactory"/>.
/// - <b>Menace</b> (CR 702.110) — a <see cref="KeywordAbility"/> marker consumed
///   by <see cref="Majik.Core.Combat.CombatAbilities.HasMenace"/> at
///   block-declaration time.
/// - <b>First-main-phase trigger (CR 603.1)</b> scoped to the controller's own
///   pre-combat main step via <see cref="Triggers.OnStepBegin"/> with
///   <see cref="Majik.Core.StateMachine.StepStateType.PreCombatMain"/>.
///   Battlefield-only (CR 113.6). At resolution:
///     1. <b>"you may sacrifice a creature"</b> — prompt the controller's agent
///        yes/no. On "yes", pick a creature they control (their own creatures
///        only, including the Therapist itself — CR 701.16) via
///        <see cref="IPlayerAgent.ChooseFromBattlefieldAsync"/> and sacrifice it
///        through <see cref="Fx.Sacrifice(ICard,Player,IEventBus)"/> (publishes
///        the CR 701.16 <see cref="PermanentSacrificedEvent"/>). A decline OR no
///        creatures to sacrifice skips the reflexive clause entirely.
///     2. <b>"When you do, choose a nonland card name, then target player
///        reveals their hand and discards all cards with that name."</b> Only
///        runs when a creature was actually sacrificed (CR 603.2.2). The chosen
///        target player (read off <see cref="TriggeredAbility.ChosenTargets"/>,
///        slot 0) reveals their hand (one <see cref="CardRevealedEvent"/> per
///        card via <see cref="RevealHelper.RevealHand"/>, CR 701.16), then every
///        card matching the chosen name is moved hand → graveyard (CR 701.16a).
///
/// ## Deferred (v1 gaps)
/// - <b>Reflexive trigger as a separate stack object</b>: CR 603.2.2 puts the
///   "When you do, …" clause on the stack as its OWN triggered ability the next
///   time a player would receive priority — so an opponent gets a response
///   window between the sacrifice and the reveal/discard. v1 resolves both in
///   the same trigger resolution (no intervening window). This is the same
///   posture the mana-rider sibling (Eldrazi Obligator) takes for its "If you
///   do, …" continuation, and is faithful for the common line (no opponent has
///   a relevant instant-speed response that changes the reveal/discard outcome).
/// - <b>"Choose a nonland card name" agent prompt</b>: the engine has no
///   card-name picker on <see cref="IPlayerAgent"/> (same queue as Pithing
///   Needle, Cavern of Souls, Cabal Therapy). The chosen name is supplied by a
///   caller-threaded <see cref="Func{Player, String}"/> <c>nameSelector</c>;
///   the single-arg dispatcher path leaves it empty (a null / empty name
///   matches nothing, so the discard is a defensive no-op rather than sweeping
///   nameless tokens). The "nonland" restriction is likewise the selector's
///   responsibility (matches the Cabal Therapy / Pithing Needle posture).
/// - <b>Target-player choice</b>: "target player" is chosen as the trigger goes
///   on the stack (CR 603.3d). The fully-wired overload threads a
///   <c>targetResolver</c> + the controller picks via the normal target system;
///   in tests the chosen player is set directly on
///   <see cref="TriggeredAbility.ChosenTargets"/>. The single-arg shape path
///   wires no resolver (pure-shape), like <see cref="CabalTherapyFactory"/>.
/// </summary>
[CardName("Cabal Therapist")]
public static class CabalTherapistFactory
{
    public const string CardName = "Cabal Therapist";
    public const string Slug = "cabal-therapist";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Construct Cabal Therapist with no live wiring — Menace + the
    /// first-main-phase trigger are attached for shape / dispatcher tests, but
    /// the trigger is not registered with a <see cref="TriggerManager"/> and no
    /// event bus / name selector is threaded (the reflexive discard no-ops at
    /// resolution without them). Identical posture to
    /// <see cref="WeddingAnnouncementFactory.Create(Player)"/>.
    /// </summary>
    public static Creature Create(Player owner)
        => Create(owner, eventBus: null, triggers: null, targetResolver: null);

    /// <summary>
    /// Construct a fully-wired Cabal Therapist.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="eventBus">Bus used to publish the
    /// <see cref="PermanentSacrificedEvent"/> on a real sacrifice and the
    /// per-card <see cref="CardRevealedEvent"/> on the reveal. May be null — the
    /// sacrifice still moves the creature to the graveyard, just without the
    /// reveal/sacrifice events.</param>
    /// <param name="triggers">When supplied, the first-main-phase trigger is
    /// registered so a PreCombatMain <see cref="Majik.Core.Events.StepStartedEvent"/>
    /// for the controller queues it on the stack.</param>
    /// <param name="nameSelector">Resolves the chosen nonland card name at
    /// resolution (CR 700.2). Returning null / empty matches nothing.</param>
    /// <param name="targetResolver">Maps a chosen target object (off
    /// <see cref="TriggeredAbility.ChosenTargets"/>) to the live game object —
    /// supplied by the caller's <see cref="Majik.Core.Game.GameContext"/>. When
    /// null the chosen slot is read as-is (tests set the live Player directly).</param>
    public static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers,
        Func<object, object>? targetResolver)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape (name, Creature — Horror, {B}, 1/1) from the embedded JSON
        // def. The JSON carries no abilities — Menace + the reflexive trigger
        // are layered on here (the JSON AbilityDefinition schema expresses
        // neither the Menace keyword line nor the reflexive sacrifice rider).
        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.110 — Menace keyword marker.
        card.AddAbility(new KeywordAbility("Menace", card, owner));

        // ----------------------------------------------------------------
        // First-main-phase reflexive trigger — CR 603.1 / CR 603.2.2.
        //   "At the beginning of your first main phase, you may sacrifice a
        //    creature. When you do, choose a nonland card name, then target
        //    player reveals their hand and discards all cards with that name."
        // ----------------------------------------------------------------
        // CR 603.12 — the sacrifice is taken as the first trigger resolves; only
        // then does "when you do" trigger, as its own ability. Its target
        // player is chosen when it is put on the stack, and the name as it
        // resolves (CR 608.2).
        var triggerEffect = new Effect(
            $"{CardName}: may sacrifice a creature; when you do, name + discard",
            async ctx =>
            {
                var eventBusInPlay = ResolvingGame.EventBus(ctx, eventBus);
                // CR 113.7a, 603.6a — the ability resolves even if its source has left the battlefield.
                // CR 603.3a (#4225): "you" is the ability's controller.
                var controller = ctx.You(abilitySource);
                if (SacrificeChoice.Eligible(controller, SacrificeChoice.IsCreature).Count == 0) return;
                if (ctx.DecisionsOf(controller) is null) return; // no decision-maker: "you may" declines.

                await ReflexiveTrigger.WhenYouDoAsync(ctx, controller, may: true,
                    question: "Sacrifice a creature? When you do, name a nonland card; target player reveals their hand and discards all cards with that name (Cabal Therapist)",
                    intent: BotIntent.Discard,
                    givesUp: () => SacrificeChoice.Eligible(controller, SacrificeChoice.IsCreature),
                    action: async () =>
                    {
                        var sacrificed = await SacrificeChoice.ChooseAsync(ctx, controller, SacrificeChoice.IsCreature,
                            "Choose a creature to sacrifice (Cabal Therapist)").ConfigureAwait(false);
                        if (sacrificed is null) return false;
                        // CR 701.21 — the event-publishing overload so the
                        // PermanentSacrificedEvent fires (aristocrat payoffs).
                        if (eventBusInPlay != null) await Fx.SacrificeAsync(sacrificed, ctx).ConfigureAwait(false);
                        else await Fx.SacrificeAsync(sacrificed, ctx).ConfigureAwait(false);
                        return true;
                    },
                    trigger: () => ReflexiveTrigger.Create(abilitySource, controller,
                        "Choose a nonland card name; target player reveals their hand and discards all cards with that name",
                        new IEffect[] { new Effect("name + discard", rc => NameAndDiscardAsync(rc, controller)) },
                        new[] { TargetFilters.ToTargetRequest("player", "reveal their hand and discard from", BotIntent.Discard) })).ConfigureAwait(false);
            });

        async ValueTask NameAndDiscardAsync(ResolutionContext rc, Player controller)
        {
            if (rc.ChosenTargets.Count == 0 || rc.ChosenTargets[0].Count == 0) return;
            var rawTarget = rc.ChosenTargets[0][0];
            var resolved = targetResolver != null ? targetResolver(rawTarget) : rawTarget;
            if (resolved is not Player victim) return;
            // #3983 — CR 201.3, 608.2d: "choose a nonland card name" first, asked
            // of the controller's seat (any nonland card; a bot names one it has seen).
            var name = await CardNameChoice.AskAsync(rc, controller, nonlandOnly: true, CardName).ConfigureAwait(false);
            var bus = ResolvingGame.EventBus(rc, eventBus);
            // CR 701.20 — "then target player reveals their hand."
            using var revealedHand = RevealHelper.RevealHand(bus, victim, CardName);
            // CR 701.9 — "discards all cards with that name." No name matches nothing.
            if (string.IsNullOrEmpty(name)) return;
            var matches = victim.Zones.Hand.GetCards()
                .Where(c => CardNames.Has(c, name))
                .ToList();
            foreach (var match in matches)
                Fx.DiscardCard(victim, match, wasCost: false, bus);
        }

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(
                owner, Majik.Core.StateMachine.StepStateType.PreCombatMain),
            effects: new IEffect[] { triggerEffect },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        return card;
    }
}
