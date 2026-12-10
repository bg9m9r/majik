using Majik.Core.Targeting;
using Majik.Core.Cards.Types;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Chromatic Lantern (Guilds of Ravnica, {3} Artifact).
///
/// Oracle text (verified against Scryfall):
///   "Lands you control have "{T}: Add one mana of any color."
///    {T}: Add one mana of any color."
///
/// ## Implementation
///
/// - Artifact body / identity + the lantern's OWN "{T}: Add one mana of any
///   color" — five <see cref="ManaAbility"/> instances (one per WUBRG),
///   carried in <c>Majik.Core/CardData/Cards/chromatic-lantern.json</c> as
///   five <c>{ "kind": "mana" }</c> entries. Same any-colour modelling as
///   Manalith (CR 605.1a — "any color" = five distinct single-colour mana
///   abilities).
///
/// - "Lands you control have '{T}: Add one mana of any color.'" — a
///   CR 613.1f Layer-6 group ability-grant via
///   <see cref="Majik.Core.Effects.AbilityEffects.PermanentsHave"/>, wired by
///   <see cref="GrantAbilityToGroupLifecycle"/>. Scope = every Land the
///   lantern's controller controls; each member is granted five fresh
///   single-colour <see cref="ManaAbility"/> instances. Live membership is
///   recomputed as lands enter / leave (CR 611.2c); the granted abilities
///   surface through <see cref="EffectiveManaAbilities"/> so each land taps
///   for any colour.
///
/// Callers wiring real gameplay should use
/// <see cref="Create(Player, ContinuousEffectsService, IEventBus?)"/> so the
/// group grant is attached to the game's continuous-effects service. The
/// single-argument <see cref="Create(Player)"/> overload produces the card
/// with correct identity + the lantern's own any-colour ability but no live
/// group grant — suitable for pure card-shape tests.
/// </summary>
[CardName("Chromatic Lantern")]
public static class ChromaticLanternFactory
{
    public const string CardName = "Chromatic Lantern";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("chromatic-lantern");

    /// <summary>
    /// Creates a Chromatic Lantern with correct identity + its own any-colour
    /// mana ability (no live group grant). Suitable for factory-shape /
    /// naming tests.
    /// </summary>
    public static Artifact Create(Player owner)
        => Create(owner, effects: null, eventBus: null);

    /// <summary>
    /// Production effects-aware overload matched by the source generator's
    /// instance-swap dispatch (<c>NamedCardFactory.CreateGeneratedWithEffects</c>
    /// requires this exact <c>Create(Player, ContinuousEffectsService)</c>
    /// signature). Wires the Layer-6 "Lands you control" group grant against the
    /// live service, taking the event bus from
    /// <see cref="ContinuousEffectsService.EventBus"/> so the lifecycle tracks
    /// lands entering / leaving / changing control, and deriving the
    /// whole-battlefield candidate gatherer from
    /// <see cref="ContinuousEffectsService.PlayersProvider"/> so a stolen land
    /// you control but an opponent owns (living in the owner's battlefield zone)
    /// is enumerated in a real match (CR 110.2 / 700.6 / 611.2c). Without this
    /// overload the routed build fell back to the single-arg
    /// <see cref="Create(Player)"/> and the lantern's group grant was dropped in
    /// production entirely.
    /// </summary>
    public static Artifact Create(Player owner, ContinuousEffectsService? effects)
        => Create(owner, effects, eventBus: effects?.EventBus, allPlayersProvider: null);

    /// <summary>
    /// Creates a fully-wired Chromatic Lantern. When <paramref name="effects"/>
    /// is supplied, a <see cref="GrantAbilityToGroupLifecycle"/> is attached so
    /// the Layer-6 group grant registers / unregisters as the lantern enters /
    /// leaves the battlefield via <see cref="CardMovedEvent"/> on
    /// <paramref name="eventBus"/>. When <paramref name="effects"/> is null the
    /// lifecycle wiring is silently skipped.
    ///
    /// <para>This overload defaults the candidate set to the lantern
    /// controller's OWN battlefield zone (legacy #2322 behaviour). That set
    /// MISSES a land the controller controls but an opponent owns (a stolen
    /// land lives in the OWNER's battlefield collection — CR 110.2 / 700.6). To
    /// enumerate the group by EFFECTIVE controller across both battlefields,
    /// use <see cref="Create(Player, ContinuousEffectsService?, IEventBus?, System.Func{System.Collections.Generic.IEnumerable{Player}?})"/>.</para>
    /// </summary>
    public static Artifact Create(
        Player owner,
        ContinuousEffectsService? effects,
        IEventBus? eventBus)
        => Create(owner, effects, eventBus, allPlayersProvider: null);

    /// <summary>
    /// Fully-wired Chromatic Lantern whose "Lands you control" group grant
    /// enumerates the WHOLE battlefield (every player's battlefield zone via
    /// <paramref name="allPlayersProvider"/>) and filters by EFFECTIVE
    /// controller. This is the controlled-but-not-owned-correct path: a land
    /// the lantern's controller controls but an opponent OWNS (stolen via
    /// Threaten / Mindslaver / Persuasion) lives in the opponent's battlefield
    /// collection yet has <see cref="Permanent.Controller"/> pointing at the
    /// lantern's controller, so the whole-board gatherer +
    /// <c>ReferenceEquals(p.Controller, lantern.Controller)</c> scope picks it
    /// up (CR 611.2c / 109.5). When <paramref name="allPlayersProvider"/> is
    /// null the candidate set falls back to the controller's own battlefield.
    /// </summary>
    public static Artifact Create(
        Player owner,
        ContinuousEffectsService? effects,
        IEventBus? eventBus,
        System.Func<System.Collections.Generic.IEnumerable<Player>?>? allPlayersProvider)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var lantern = (Artifact)CardDefinitionFactory.Build(Definition, owner);
        Permanent source = lantern;

        if (effects != null)
        {
            // CR 613.1f — "Lands you control have '{T}: Add one mana of any
            // color.'" Grant five single-colour mana abilities to every Land
            // the lantern's controller controls; live membership. The candidate
            // set is the whole battlefield (all players) when a players
            // provider is supplied, so a stolen land you control but an opponent
            // owns is enumerated and filtered in by the effective-controller
            // scope (CR 110.2 / 700.6).
            // CR 110.2 / 700.6 / 611.2c — prefer an explicit players provider;
            // otherwise fall back to the one the live game graph wired onto the
            // effects service (production path — GameFacade / Game). Only when
            // NEITHER is available (pure card-shape tests) do we walk just the
            // controller's own battlefield zone, which misses a stolen land you
            // control but an opponent owns.
            var players = allPlayersProvider ?? effects.PlayersProvider;
            var membership = players != null
                ? BattlefieldGroupGatherer.WholeBattlefield(players)
                : (System.Func<System.Collections.Generic.IEnumerable<Permanent>>)(() => ControllerBattlefield(source));

            var lifecycle = new GrantAbilityToGroupLifecycle(
                lantern,
                effects,
                eventBus,
                ObjectFilter.Is(CardType.Land) & ObjectFilter.YouControl,
                GrantedAbility.ActivatedSet("{T}: Add one mana of any color.", member => BuildAnyColorMana(member, source)),
                membership);
            lifecycle.Attach();
        }

        return lantern;
    }

    /// <summary>
    /// CR 605.1a — "Add one mana of any color" modelled as five single-colour
    /// <see cref="ManaAbility"/> instances. Each is sourced on the granting
    /// land <paramref name="member"/> and controlled by the lantern's current
    /// controller, with the implicit {T} self-tap baked into the cost.
    /// </summary>
    private static IReadOnlyList<IAbility> BuildAnyColorMana(Permanent member, Permanent lantern)
    {
        var controller = member.Controller ?? lantern.Controller
            ?? throw new InvalidOperationException(
                "Cannot grant any-colour mana ability: no controller set.");
        return new IAbility[]
        {
            new ManaAbility(member, controller, ManaCost.Parse("W")),
            new ManaAbility(member, controller, ManaCost.Parse("U")),
            new ManaAbility(member, controller, ManaCost.Parse("B")),
            new ManaAbility(member, controller, ManaCost.Parse("R")),
            new ManaAbility(member, controller, ManaCost.Parse("G")),
        };
    }

    /// <summary>
    /// Live candidate set for the group grant: every permanent on the
    /// lantern controller's battlefield. The <c>scope</c> predicate further
    /// filters to lands the controller controls.
    /// </summary>
    private static IEnumerable<Permanent> ControllerBattlefield(Permanent lantern)
    {
        var controller = lantern.Controller;
        if (controller == null) return Array.Empty<Permanent>();
        return controller.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Where(p => p.Zone == ZoneType.Battlefield);
    }
}
