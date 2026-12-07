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
///   opponent the supplied <paramref name="opponentResolver"/> returns, a 1/1
///   white Human token is created via
///   <see cref="TokenFactory.CreateOnBattlefield"/> and spliced into the
///   in-progress combat as a token that is already tapped and attacking the
///   same defender as the combat, via
///   <see cref="CombatManager.AddTappedAndAttackingToken"/> (CR 508.3 — enters
///   tapped; CR 508.4 — attacking the defending player). Because the tokens
///   are "put onto the battlefield attacking" rather than declared, they do
///   not re-trigger attack triggers (CR 508.3g).
///
/// - <b>Per-opponent planeswalker band (CR 508.4)</b> — "that player OR a
///   planeswalker they control": the optional
///   <c>planeswalkerChoiceForOpponent</c> resolver may return, per opponent, a
///   planeswalker that opponent controls; the opponent's token is then spliced
///   in tapped and attacking that planeswalker via the
///   <see cref="CombatManager.AddTappedAndAttackingToken(Creature, Planeswalker?)"/>
///   overload (validated by <see cref="Combat.AddAttackerInProgress"/> — the
///   planeswalker must belong to the combat's defending player). A null choice
///   (or null resolver) keeps the token attacking the opponent directly, the
///   existing 2-player behaviour. The distinct attacked-defender set is exposed
///   off <see cref="Combat.AttackedDefenders"/>.
///
/// ## Deferred (v1 gaps)
///
/// - <b>Multiplayer per-opponent defenders</b>: the printed token attacks
///   "that player or a planeswalker they control" — i.e. each token attacks
///   ITS opponent. In 2-player (the engine's combat model) there is exactly
///   one opponent and the in-progress combat already targets that opponent, so
///   <see cref="CombatManager.AddTappedAndAttackingToken(Creature)"/> (which
///   mirrors the combat's single defender) is exact. A true multiplayer combat
///   with simultaneous per-opponent attacking-bands (one combat against several
///   distinct defending players at once) is still deferred behind the
///   single-DefendingPlayer storage model; the
///   <see cref="Combat.AttackedDefenders"/> projection enumerates the defenders
///   the model can already represent.
/// - <b>No-combat fallback</b>: when no combat is live the token enters
///   untapped, not attacking (the "tapped and attacking" fidelity requires a
///   combat to splice into — same no-combat fallback as Hero of Bladehold).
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
        TriggerManager? triggers = null,
        CombatManager? combat = null,
        Func<Player, Planeswalker?>? planeswalkerChoiceForOpponent = null)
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

        AddAttackTrigger(card, owner, triggers, combat, planeswalkerChoiceForOpponent);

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
        TriggerManager? triggers,
        CombatManager? combat,
        Func<Player, Planeswalker?>? planeswalkerChoiceForOpponent)
    {
        var condition = new EventTriggerCondition<AttackersDeclaredEvent>((e, _) =>
            // "Whenever you attack" — only when Adeline's controller is the
            // attacking player (CR 508.1 / 109.5).
            ReferenceEquals(e.Combat.AttackingPlayer, card.Controller ?? owner));

        var effect = new Effect(
            $"{CardName}: on attack, create a 1/1 white Human token tapped & attacking for each opponent",
            ctx =>
            {
                ResolveAttackTrigger(card, owner, ctx, combat, planeswalkerChoiceForOpponent);
                return ValueTask.CompletedTask;
            });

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

    private static void ResolveAttackTrigger(
        Creature card,
        Player owner,
        ResolutionContext ctx,
        CombatManager? combat,
        Func<Player, Planeswalker?>? planeswalkerChoiceForOpponent)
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

        // "for each opponent" — one token per opponent (CR 508.3g).
        foreach (var opp in opponents)
        {
            if (opp == null) continue;

            var token = TokenFactory.CreateOnBattlefield(spec, controller);

            // CR 508.4 — "that player OR a planeswalker they control". If the
            // choice resolver returns a planeswalker that opponent controls, the
            // token attacks it; otherwise the token attacks the opponent (the
            // player). In 2-player the combat's single defender IS the opponent,
            // so a null choice yields a token attacking "that player". When no
            // combat is live the token stays on the battlefield untapped
            // (no-combat fallback, same as Hero of Bladehold).
            var chosenWalker = planeswalkerChoiceForOpponent?.Invoke(opp);
            if (chosenWalker != null && ReferenceEquals(chosenWalker.Controller, opp))
            {
                combat?.AddTappedAndAttackingToken(token, chosenWalker);
            }
            else
            {
                combat?.AddTappedAndAttackingToken(token);
            }
        }
    }

}
