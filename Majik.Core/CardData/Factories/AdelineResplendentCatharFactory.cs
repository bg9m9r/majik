using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Adeline, Resplendent Cathar (Innistrad: Midnight
/// Hunt, {1}{W}{W}). Legendary Creature — Human Knight, printed power "*" /
/// toughness 4. Oracle text (verified against Scryfall):
///   "Vigilance
///    Adeline's power is equal to the number of creatures you control.
///    Whenever you attack, for each opponent, create a 1/1 white Human
///    creature token that's tapped and attacking that player or a
///    planeswalker they control."
///
/// The base shape (name, Legendary supertype, Creature, Human + Knight
/// subtypes, {1}{W}{W}, toughness 4) is materialised from the embedded JSON
/// definition (<c>adeline-resplendent-cathar.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. Vigilance, the characteristic-
/// defining power, and the attack trigger are layered on here — the JSON
/// <c>AbilityDefinition</c> schema doesn't express CDA P/T or attack triggers
/// (same posture as <see cref="IntiSeneschalOfTheSunFactory"/> /
/// <see cref="HeroOfBladeholdFactory"/>).
///
/// ## Implemented (v1)
///
/// - <b>Vigilance (CR 702.21)</b> — a <see cref="KeywordAbility"/> marker so
///   <c>ICard.Abilities</c> reflects the printed line and Scryfall keyword
///   parsing matches. Combat declaration reads vigilance off the keyword set.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// - <b>"Whenever you attack, for each opponent, create a 1/1 white Human
///   creature token that's tapped and attacking that player" (CR 508.3g)</b>
///   — a <see cref="TriggeredAbility"/> scoped to
///   <see cref="AttackersDeclaredEvent"/> where the attacking player is
///   Adeline's controller ("Whenever you attack", CR 508.1 / 109.5 — the
///   controller-scoped attack trigger, same gate as
///   <see cref="IntiSeneschalOfTheSunFactory"/>). On resolution, for each
///   opponent, a 1/1 white Human token enters tapped and attacking that
///   player or a planeswalker they control, as Adeline's controller
///   chooses (<see cref="EntersAttacking"/>, CR 508.4).
/// </summary>
[CardName("Adeline, Resplendent Cathar")]
public static class AdelineResplendentCatharFactory
{
    public const string CardName = "Adeline, Resplendent Cathar";
    public const string Slug = "adeline-resplendent-cathar";

    /// <summary>Granted keyword — CR 702.21 Vigilance.</summary>
    public const string Vigilance = "Vigilance";

    /// <summary>Printed toughness (power is the CDA "*").</summary>
    public const int Toughness = 4;

    /// <summary>Per-opponent token — 1/1 white Human.</summary>
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Legendary,
        // Creature, Human + Knight, {1}{W}{W}, toughness 4; printed power
        // seeded 0). No abilities in the JSON — all three layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.21 — Vigilance keyword marker.
        card.AddAbility(new KeywordAbility(Vigilance, card, owner));

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => ctx.PermanentsYouControl(CardType.Creature).Count()));

        AddAttackTrigger(card, owner, triggers);

        return card;
    }

    /// <summary>
    /// Count "creatures you control" among the supplied cards. Pure helper
    /// exposed for tests; mirrors the closure baked into the live CDA.
    /// </summary>
    public static int CountCreatures(IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return cards.Count(c => c.HasType(CardType.Creature));
    }

    // -----------------------------------------------------------------------
    // Attack trigger — "Whenever you attack, for each opponent, create a 1/1
    // white Human creature token that's tapped and attacking that player."
    // (CR 508.1 / 508.3g.)
    // -----------------------------------------------------------------------
    private static void AddAttackTrigger(
        Creature card,
        Player owner,
        TriggerManager? triggers)
    {
        var condition = new EventTriggerCondition<AttackersDeclaredEvent>((e, _) =>
            // "Whenever you attack" — only when Adeline's controller is the
            // attacking player (CR 508.1 / 109.5).
            ReferenceEquals(e.Combat.AttackingPlayer, card.Controller ?? owner));

        var effect = new Effect(
            $"{CardName}: on attack, create a 1/1 white Human token tapped & attacking for each opponent",
            ctx => ResolveAttackTriggerAsync(card, owner, ctx));

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { effect },
            // CR 113.6 — functions only from the battlefield.
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);
    }

    private static async ValueTask ResolveAttackTriggerAsync(
        Creature card,
        Player owner,
        ResolutionContext ctx)
    {
        var controller = card.Controller ?? owner;

        // "For each opponent" — read from the LIVE resolution context
        // (ContextOpponents.Of filters to live non-controller players, CR
        // 102.1). No captured resolver, so correct on the routed prod build.
        var opponents = ContextOpponents.Of(ctx, controller).ToList();

        // CR 111.4 — 1/1 white Human creature token.
        var spec = new TokenFactory.TokenSpec(
            Name: "Human",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Human },
            Keywords: null,
            Colors: new[] { ManaColor.White });

        // "for each opponent … attacking that player or a planeswalker they
        // control": its controller chooses which (CR 508.4).
        foreach (var opp in opponents)
        {
            if (opp == null) continue;
            await EntersAttacking.CreateTokensAsync(ctx, controller, spec, against: opp).ConfigureAwait(false);
        }
    }
}
