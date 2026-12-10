using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Painful Quandary (Scars of Mirrodin, {3}{B}{B}).
///
/// Enchantment. Oracle text (verified against Scryfall 2026-06-24):
///   "Whenever an opponent casts a spell, that player loses 5 life unless
///    they discard a card."
///
/// ## Shape source
/// The base shape (name, Enchantment, {3}{B}{B}) is materialised from the
/// embedded JSON definition (<c>painful-quandary.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> — same JSON-backed posture as
/// <see cref="SmallpoxFactory"/>. The opponent-cast triggered ability is
/// layered on here (the JSON ability schema does not express an
/// opponent-scoped spell-cast trigger with a per-player "unless you discard"
/// choice).
///
/// ## Implemented (v1)
/// - <b>Enchantment</b> shape, mana cost {3}{B}{B}, black (from JSON).
/// - <b>Opponent-cast trigger (CR 603.1)</b>: an
///   <see cref="EventTriggerCondition{TEvent}"/> over
///   <see cref="SpellCastEvent"/> whose spell's controller is NOT Painful
///   Quandary's controller (CR 109.5 — "an opponent" reads against the
///   trigger's controller). Unlike <see cref="KambalConsulOfAllocationFactory"/>
///   (which gates on a NONcreature spell), Painful Quandary fires on ANY spell
///   the opponent casts — no type gate. The casting opponent's identity is
///   boxed in a single-element array so the resolve body routes the choice to
///   the correct player (Kambal-style closure).
/// - <b>"That player loses 5 life unless they discard a card."</b>: on
///   resolution the AFFECTED OPPONENT (not Painful Quandary's controller —
///   CR 608.2 "they/their" refers back to "that player") decides. Their own
///   agent is prompted whether to discard a card (yes/no, intent
///   <see cref="ResolutionPayment"/>); choosing to discard discards a card of
///   their choice (CR 701.8) and they lose NO life. Declining —
///   OR an empty hand (no card available to discard, so the "unless" cost can't
///   be paid) — makes that player lose 5 life (CR 119.3, via
///   <see cref="Player.LoseLife"/> so <c>LifeLostThisTurn</c> ticks). The
///   discard-or-penalty resolution mirrors
///   <see cref="SolitaryConfinementFactory.ResolveUpkeepAsync"/>, except the chooser
///   is the affected opponent and the penalty is life loss rather than a
///   sacrifice.
///
/// ## Rules citations
/// - CR 603.1 — triggered ability over SpellCastEvent.
/// - CR 109.5 — "an opponent" reads against the trigger's controller.
/// - CR 701.8 — "discard a card."
/// - CR 119.3 — "loses 5 life" (life loss, not damage; no prevention / lifelink).
/// - CR 608.2 — "unless" is a choice for the affected player at resolution; an
///   empty hand cannot pay the discard cost, so the life loss applies.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — shape only. The trigger is attached for
///   shape inspection but not registered with a <see cref="TriggerManager"/>.
///   This is the overload <see cref="NamedCardFactory"/> dispatches to.
/// - <see cref="Create(Player, TriggerManager?, IEventBus?, Func{Player, IPlayerAgent?}?)"/>
///   — fully wired (bus-driven firing + per-player agent override for tests).
/// </summary>
[CardName("Painful Quandary")]
public static class PainfulQuandaryFactory
{
    public const string CardName = "Painful Quandary";
    public const string Slug = "painful-quandary";

    /// <summary>CR 119.3 — the "unless they discard" penalty.</summary>
    public const int LifeLoss = 5;

    /// <summary>
    /// Construct Painful Quandary with no live <see cref="TriggerManager"/>
    /// wiring. The trigger is attached to the card shape so dispatcher tests
    /// see it; pass the wired overload to register it for live
    /// <see cref="SpellCastEvent"/> dispatch. This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, triggers: null, eventBus: null, agentSelector: null);

    /// <summary>
    /// Construct Painful Quandary with optional runtime services. When
    /// <paramref name="triggers"/> is supplied the opponent-cast trigger is
    /// registered for bus-driven firing. <paramref name="eventBus"/> backs the
    /// discard move's zone-change publication. <paramref name="agentSelector"/>
    /// overrides the affected opponent's agent for deterministic tests; null
    /// reads each affected player's live agent from
    /// <see cref="AgentRegistry"/>.
    /// </summary>
    public static Enchantment Create(
        Player owner,
        TriggerManager? triggers,
        IEventBus? eventBus,
        Func<Player, IPlayerAgent?>? agentSelector)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Enchantment,
        // {3}{B}{B}). The JSON carries no abilities — the trigger is layered on.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Enchantment)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // "Whenever an opponent casts a spell, that player loses 5 life
        //  unless they discard a card." CR 603.1.
        // Predicate gates ONLY on caster != Painful Quandary's controller
        // (CR 109.5) — ANY spell qualifies (no type gate, unlike Kambal).
        // The opponent's identity is captured in a single-element array so
        // the resolve body routes the choice to the correct player.
        // ----------------------------------------------------------------
        var condition = new EventTriggerCondition<SpellCastEvent>((e, ability) =>
        {
            var caster = e.Spell.Controller;
            if (caster is null) return false;

            // CR 109.5 — "an opponent" reads against the trigger's controller.
            // Painful Quandary's own casts (the controller's) never fire it.
            if (ReferenceEquals(caster, abilitySource.Controller ?? owner)) return false;

            (ability as TriggeredAbility)?.SetTriggeringPlayer(caster);
            return true;
        });

        var quandaryEffect = new Effect(
            $"{CardName}: that player loses {LifeLoss} life unless they discard a card",
            async rc =>
            {
                var caster = rc.TriggeringPlayer; // this firing's "that player" (CR 603.2c)
                if (caster is null) return;
                // A test's selector answers for the affected player when no
                // seat agent is registered (AgentRegistry wins in a game).
                var ctx = agentSelector?.Invoke(caster) is { } selected
                    ? rc with { Controller = caster, Agent = selected }
                    : rc;
                await ResolveAsync(caster, abilitySource, ctx).ConfigureAwait(false);
            });

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { quandaryEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        return card;
    }

    /// <summary>
    /// CR 608.2 / 118.3 — "that player loses 5 life unless they discard a
    /// card", through the one resolution payment
    /// (<see cref="ResolutionPayment"/>): the affected player (not Painful
    /// Quandary's controller) is asked on their own seat whether to discard
    /// and then which card. An empty hand cannot pay, so nothing is asked and
    /// the life is lost. #4247: this was a bespoke prompt that moved the card
    /// straight to the graveyard, so discard triggers never saw it.
    /// </summary>
    public static async Task ResolveAsync(Player caster, ICard? source, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(ctx);
        var offer = PaymentOffer.LoseLifeUnless(caster, Majik.Core.ValueObjects.ManaCost.Zero, LifeLoss, source,
            otherCosts: new Majik.Core.Costs.ICost[] { new Majik.Core.Costs.DiscardACardCost() });
        if (await ResolutionPayment.TryPayAsync(offer, ctx).ConfigureAwait(false)) return;
        // CR 119.3 — life loss, not damage.
        Fx.LoseLife(caster, LifeLoss);
    }
}
