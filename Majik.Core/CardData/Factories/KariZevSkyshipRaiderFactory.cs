using System;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Kari Zev, Skyship Raider (Aether Revolt, {1}{R}).
///
/// Legendary Creature — Human Pirate, 1/3. Oracle text (verified against
/// Scryfall 2026-06-01):
///   "First strike, menace
///    Whenever Kari Zev attacks, create Ragavan, a legendary 2/1 red Monkey
///    creature token. Ragavan enters tapped and attacking. Exile that token at
///    end of combat."
///
/// ## Implemented (v1)
/// - 1/3 red Legendary Human Pirate at {1}{R}, owner / controller wired. Base
///   shape materialised from the embedded JSON definition
///   (<c>kari-zev-skyship-raider.json</c>) via
///   <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
///   <see cref="CardDefinitionFactory.Build"/> (same posture as
///   <see cref="LegionWarbossFactory"/>).
/// - <b>First strike (CR 702.7) + menace (CR 702.111)</b> — attached as
///   <see cref="KeywordAbility"/> markers consumed by CombatValidator /
///   CombatAbilities (same posture as <see cref="SireOfSevenDeathsFactory"/>;
///   these evergreen combat keywords are not expressible in the JSON
///   AbilityDefinition schema).
/// - <b>"Whenever Kari Zev attacks, create Ragavan … tapped and attacking"
///   (CR 508.4)</b> — an <see cref="Triggers.OnAttackSelf"/>
///   <see cref="TriggeredAbility"/> that creates one legendary 2/1 red Monkey
///   token named "Ragavan", tapped and attacking
///   (<see cref="EntersAttacking"/>). It was never declared, so it does not
///   trigger "whenever a creature attacks".
/// - <b>"Exile that token at end of combat"</b> — a delayed triggered ability
///   (<see cref="EntersAttacking.ExileAtEndOfCombat"/>, CR 511.2, 603.7).
/// </summary>
[CardName("Kari Zev, Skyship Raider")]
public static class KariZevSkyshipRaiderFactory
{
    public const string CardName = "Kari Zev, Skyship Raider";
    public const string Slug = "kari-zev-skyship-raider";

    /// <summary>Ragavan token — legendary 2/1 red Monkey.</summary>
    public const string TokenName = "Ragavan";
    public const int TokenPower = 2;
    public const int TokenToughness = 1;

    /// <summary>
    /// Construct Kari Zev with no live runtime wiring. The first-strike /
    /// menace keyword markers and the attack trigger are attached to the card
    /// shape but not registered. Suitable for dispatcher / shape tests.
    /// This is the overload <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner)
        => Create(owner, triggers: null);

    /// <summary>
    /// Construct Kari Zev with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, the attack trigger is registered
    /// so a <see cref="CreatureAttacksEvent"/> for Kari Zev lands it on the
    /// stack automatically.</param>
    /// <param name="eventBus">When supplied, the "exile that token at end of
    /// combat" delayed effect is scheduled as a one-shot end-of-combat
    /// subscription.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature type,
        // Legendary supertype, Human + Pirate subtypes, {1}{R}, 1/3). The
        // keyword markers and the attack trigger are layered on below — neither
        // is expressible in the current JSON AbilityDefinition schema.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // CR 702.7 — First strike. CR 702.111 — Menace. Marker abilities
        // consumed by CombatValidator / CombatAbilities (same posture as
        // Sire of Seven Deaths' combat-keyword markers).
        card.AddAbility(new KeywordAbility("First Strike", card, owner));
        card.AddAbility(new KeywordAbility("Menace", card, owner));

        // ----------------------------------------------------------------
        // CR 508.3g — "Whenever Kari Zev attacks, create Ragavan, a legendary
        // 2/1 red Monkey creature token. Ragavan enters tapped and attacking.
        // Exile that token at end of combat."
        // ----------------------------------------------------------------
        var tokenEffect = new Effect(
            $"{CardName}: create Ragavan (legendary 2/1 red Monkey) tapped & attacking, exile EOC",
            ctx => ResolveRagavanRiderAsync(ctx, abilitySource, owner, ResolvingGame.Triggers(ctx, triggers)));

        var tokenTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { tokenEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(tokenTrigger);
        triggers?.RegisterTriggeredAbility(tokenTrigger);

        return card;
    }

    /// <summary>Ragavan enters tapped and attacking (CR 508.4) and is exiled at
    /// end of combat (CR 511.2).</summary>
    private static async ValueTask ResolveRagavanRiderAsync(
        ResolutionContext ctx, Permanent source, Player owner, TriggerManager? triggers)
    {
        var controller = ctx.You(source);

        // CR 111.4 — one 2/1 red Monkey creature token named "Ragavan".
        var spec = new TokenFactory.TokenSpec(
            Name: TokenName,
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Monkey },
            Keywords: null,
            Colors: new[] { ManaColor.Red });

        var tokens = await EntersAttacking.CreateTokensAsync(ctx, controller, spec).ConfigureAwait(false);

        // "a legendary … token" (CR 205.4): TokenSpec carries no supertype.
        foreach (var token in tokens) token.AddSupertype(CardSupertype.Legendary);

        EntersAttacking.ExileAtEndOfCombat(ctx, source, controller, tokens, triggers);
    }
}
