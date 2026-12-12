using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Bolas's Citadel (War of the Spark, {3}{B}{B}{B}).
///
/// Legendary Artifact. Oracle text (verified against Scryfall):
///   "You may look at the top card of your library any time.
///    You may play lands and cast spells from the top of your library. If you
///    cast a spell this way, pay life equal to its mana value rather than pay
///    its mana cost.
///    {T}, Sacrifice ten nonland permanents: Each opponent loses 10 life."
///
/// ## Implemented
/// - <b>Play lands and cast spells from the top of your library</b>
///   (CR 401.5 / 601.3 / 305.1): a permission
///   registered with <see cref="ZonePlayPermissions.WhileOnBattlefield"/>, so it is
///   held while the Citadel is on the battlefield. The grant is
///   <see cref="TopPlayFilter.Any"/> + reveal-top — covering BOTH the land-play
///   half (a land on top is playable as the land for the turn,
///   <see cref="LibraryTopPlayPermissions.MayPlayTopCard"/>) and the nonland
///   cast half (<see cref="LibraryTopPlayPermissions.MayCastTopCard"/>).
/// - <b>"If you cast a spell this way, pay life equal to its mana value rather
///   than pay its mana cost."</b> (CR 118.9): the permission carries a
///   <see cref="PayLifeEqualToManaValueAlternativeCost"/> factory, so the cast
///   the priority offer lists under it pays life, as the spell is cast (CR
///   601.2h). No mana is spent.
/// - <b>{T}, Sacrifice ten nonland permanents: Each opponent loses 10 life</b>
///   (CR 602.1): an <see cref="ActivatedAbility"/> with
///   <see cref="AdditionalCost.Tap"/> +
///   <see cref="SacrificeFilteredCost"/>(10); on resolution every
///   opponent loses 10 life (CR 119.3, routed through
///   <see cref="Player.LoseLife"/> so life-loss triggers fire).
///
/// ## Wiring
/// The permission follows the card itself. The effects-aware overload also
/// gives the sacrifice cost the game's event bus.
///
/// ## Deferred (v1 gaps, isolated)
/// - <b>"Look at the top card any time"</b> as an interactive peek surface is
///   modelled as the reveal-top rider on the registry grant (the top is public
///   to the controller); no separate hidden-peek UI affordance.
/// - <b>X-spell mana value</b>: a top-cast X spell's life cost reads its
///   non-X mana value (X resolves to 0 in the printed cost off the stack). See
///   <see cref="PayLifeEqualToManaValueAlternativeCost"/> xmldoc.
/// </summary>
[CardName("Bolas's Citadel")]
public static class BolassCitadelFactory
{
    public const string CardName = "Bolas's Citadel";
    public const string PrintedManaCost = "{3}{B}{B}{B}";

    public const string LookTopDescription =
        "You may look at the top card of your library any time.";

    public const string PlayCastFromTopDescription =
        "You may play lands and cast spells from the top of your library. If you "
        + "cast a spell this way, pay life equal to its mana value rather than pay "
        + "its mana cost.";

    public const string SacrificeAbilityDescription =
        "{T}, Sacrifice ten nonland permanents: Each opponent loses 10 life.";

    /// <summary>CR 701.16 — the activated ability sacrifices ten nonland permanents.</summary>
    public const int SacrificeCount = 10;

    /// <summary>CR 119.3 — each opponent loses this much life on resolution.</summary>
    public const int LifeLossPerOpponent = 10;

    /// <summary>Build Bolas's Citadel with no event bus.</summary>
    public static Artifact Create(Player owner) =>
        Create(owner, continuousEffects: null);

    /// <summary>
    /// Effects-aware build — the overload the production dispatch invokes. The
    /// drain ability reads "each opponent" from the live resolution context
    /// (<see cref="ContextOpponents"/>).
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="continuousEffects">When non-null, its event bus is given to
    /// the sacrifice cost.</param>
    public static Artifact Create(
        Player owner,
        ContinuousEffectsService? continuousEffects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var citadel = new Artifact(
            name: CardName,
            manaCost: PrintedManaCost,
            supertypes: new[] { CardSupertype.Legendary });
        Permanent abilitySource = citadel;
        citadel.SetOwner(owner);
        citadel.SetController(owner);

        // CR 604.1 — description-only static markers (UI / shape surface). Live
        // behaviour is the LibraryTopPlayPermissions grant wired below.
        citadel.AddAbility(new StaticAbility(
            source: citadel, controller: owner,
            description: LookTopDescription,
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));
        citadel.AddAbility(new StaticAbility(
            source: citadel, controller: owner,
            description: PlayCastFromTopDescription,
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));

        // CR 602.1 — {T}, Sacrifice ten nonland permanents: Each opponent
        // loses 10 life.
        var drainEffect = new Effect(
            $"{CardName}: each opponent loses {LifeLossPerOpponent} life",
            ctx =>
            {
                // "Each opponent" is read from the LIVE resolution context —
                // NOT a captured resolver, which was null on the routed prod
                // build and made the drain INERT in real games (resolver-null
                // bug class; mirrors Stormbreath #2540 / Grist #2549).
                var controller = ctx.You(abilitySource);
                using (Fx.ChangeTogether(controller))
                {
                    foreach (var opponent in ContextOpponents.Of(ctx, controller))
                    {
                        Fx.LoseLife(opponent, LifeLossPerOpponent);
                    }
                }
                return ValueTask.CompletedTask;
            });

        // CR 701.16a — thread the engine bus into the sacrifice cost so each
        // of the ten nonland permanents fires PermanentSacrificedEvent and
        // "whenever you sacrifice …" aristocrat payoffs trigger.
        var bus = continuousEffects?.EventBus;

        citadel.AddAbility(new ActivatedAbility(
            source: citadel,
            controller: owner,
            costs: new ICost[]
            {
                AdditionalCost.Tap(citadel),
                SacrificeFilteredCost.Nonland(SacrificeCount, bus, source: citadel),
            },
            effects: new IEffect[] { drainEffect }));

        // CR 601.3e / 305.1 / 401.5 — lands and spells from the top; a spell cast this way
        // pays life equal to its mana value instead of its mana cost (CR
        // 118.9), while Citadel is on the battlefield.
        ZonePlayPermissions.WhileOnBattlefield(
            citadel, LibraryTopPlayPermissions.Permission(
                TopPlayFilter.Any,
                topCastAltCostFactory: static () => new PayLifeEqualToManaValueAlternativeCost()));

        return citadel;
    }

    /// <summary>
    /// Bolas's Citadel's "look at the top card any time" rider as a
    /// controller-side peek (CR 401.4). Returns the top card of
    /// <paramref name="controller"/>'s library, or null when empty. Pure read.
    /// </summary>
    public static ICard? LookAtTopOfLibrary(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return controller.Zones.Library.GetCards().FirstOrDefault();
    }
}
