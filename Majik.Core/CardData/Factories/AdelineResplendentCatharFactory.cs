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
/// - <b>"Adeline's power is equal to the number of creatures you control"
///   (CR 604.3 / 613.2 Layer 7a)</b> — a characteristic-defining ability
///   implemented via <see cref="CdaPowerToughnessEffect"/> whose power
///   evaluator counts every <see cref="CardType.Creature"/> on the battlefield
///   under Adeline's controller (read fresh on every Compute, so it tracks
///   creatures entering / leaving live — same evaluator-closure posture as
///   <see cref="TarmogoyfFactory"/>). The toughness evaluator returns the
///   printed 4 unchanged. Layer 7a SETS power; 7c counters / anthems stack on
///   top (CR 613.7). The CDA registers when Adeline enters the battlefield and
///   unregisters when she leaves, via a <see cref="CardMovedEvent"/>-driven
///   lifecycle mirroring Tarmogoyf's. Printed power is seeded 0 (CR 208.2c —
///   "*" is treated as the CDA-defined value; Layer 7a overwrites the seed).
///   Adeline counts herself among creatures you control (she is a creature on
///   the battlefield), so her minimum power on the battlefield is 1.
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

    /// <summary>
    /// Construct Adeline with no live runtime wiring (the dispatcher / shape
    /// path). Vigilance and the attack trigger are attached for shape
    /// observability; the CDA is not registered (no effects service) and the
    /// attack trigger is not registered. This
    /// is the overload <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, effects: null, eventBus: null, creaturesYouControlSource: null,
            triggers: null);

    /// <summary>
    /// Construct Adeline with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="effects">Continuous-effects service the CDA power
    /// (<see cref="CdaPowerToughnessEffect"/>) registers against. May be null —
    /// the CDA is then not wired and power falls back to the printed seed.</param>
    /// <param name="eventBus">Event bus for the CDA's ETB/LTB lifecycle
    /// (<see cref="CardMovedEvent"/>). May be null — the CDA's battlefield gate
    /// still covers correctness, but no explicit unregister fires.</param>
    /// <param name="creaturesYouControlSource">Closure returning the cards to
    /// count for "creatures you control" — typically
    /// <c>() =&gt; controller.Zones.Battlefield.GetCards()</c>. The CDA filters
    /// to <see cref="CardType.Creature"/>. Read fresh on every Compute. May be
    /// null (CDA not wired).</param>
    /// <param name="triggers">TriggerManager the attack trigger is registered
    /// with so an <see cref="AttackersDeclaredEvent"/> by the controller lands
    /// it on the stack. May be null.</param>
    public static Creature Create(
        Player owner,
        ContinuousEffectsService? effects,
        IEventBus? eventBus,
        Func<IEnumerable<ICard>>? creaturesYouControlSource,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Legendary,
        // Creature, Human + Knight, {1}{W}{W}, toughness 4; printed power
        // seeded 0). No abilities in the JSON — all three layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.21 — Vigilance keyword marker.
        card.AddAbility(new KeywordAbility(Vigilance, card, owner));

        // CR 604.3 / 613.2 Layer 7a — "Adeline's power is equal to the number
        // of creatures you control." Toughness stays the printed 4.
        if (effects != null && creaturesYouControlSource != null)
        {
            var lifecycle = new AdelineCdaLifecycle(card, owner, effects, eventBus, creaturesYouControlSource);
            lifecycle.Attach();
        }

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

    private sealed class AdelineCdaLifecycle
    {
        private readonly Creature _source;
        private readonly Player _owner;
        private readonly ContinuousEffectsService _effects;
        private readonly IEventBus? _eventBus;
        private readonly Func<IEnumerable<ICard>> _creaturesSource;
        private readonly Action<CardMovedEvent> _handler;
        private CdaPowerToughnessEffect? _registered;
        private bool _attached;

        public AdelineCdaLifecycle(
            Creature source,
            Player owner,
            ContinuousEffectsService effects,
            IEventBus? eventBus,
            Func<IEnumerable<ICard>> creaturesSource)
        {
            _source = source;
            _owner = owner;
            _effects = effects;
            _eventBus = eventBus;
            _creaturesSource = creaturesSource;
            _handler = OnEvent;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _eventBus?.Subscribe(_handler);
            Sync();
        }

        private void OnEvent(CardMovedEvent e)
        {
            if (!ReferenceEquals(e.Card, _source)) return;
            Sync();
        }

        private void Sync()
        {
            var shouldBeActive = _source.Zone == ZoneType.Battlefield;
            if (shouldBeActive && _registered == null)
            {
                _registered = new CdaPowerToughnessEffect(
                    _source,
                    // CR 604.3 — "number of creatures you control"; toughness
                    // stays the printed 4 (CR 208.2c only the power is "*").
                    powerOf: _ => CountCreatures(_creaturesSource()),
                    toughnessOf: _ => Toughness);
                _effects.Register(_registered);
            }
            else if (!shouldBeActive && _registered != null)
            {
                _effects.Unregister(_registered);
                _registered = null;
            }
        }
    }
}
