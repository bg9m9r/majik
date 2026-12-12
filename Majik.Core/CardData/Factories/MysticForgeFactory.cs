using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Mystic Forge (Modern Horizons, {4}).
///
/// Artifact. Oracle text:
///   "You may look at the top card of your library any time.
///    You may cast artifact spells and colorless spells from the top of your
///    library.
///    {T}, Pay 1 life: Exile the top card of your library."
///
/// ## Implemented
/// - <b>Cast artifact / colorless spells from the top of your library</b>
///   (CR 401.5 / 601.3): two permissions
///   registered with <see cref="ZonePlayPermissions.WhileOnBattlefield"/>, held
///   while Mystic Forge is on the battlefield — one
///   <see cref="TopPlayFilter.Artifacts"/> grant (also reveals the top, the
///   "look at the top card any time" clause, CR 715.4) and one
///   <see cref="TopPlayFilter.Colorless"/> grant. When the controller's top
///   library card is an artifact OR a colorless card they may cast it from the
///   library: the card goes onto the stack via
///   <see cref="Majik.Core.Game.SpellCastFlow"/>, paid with its printed cost.
///   The priority offer lists it (<see cref="PlayPermissions.Casts"/>) and the
///   <see cref="Majik.Core.Players.Agents.HeuristicBotAgent"/> bids it via
///   <see cref="LibraryTopPlayPermissions.CastableSpellFromTop"/>.
/// - <b>{T}, Pay 1 life: Exile the top card of your library</b> (CR 602.1):
///   an <see cref="ActivatedAbility"/> with <see cref="AdditionalCost.Tap"/> +
///   <see cref="PayLifeCost"/>(1); on resolution the top library card is moved
///   to exile through <see cref="ZoneService"/> when one is supplied (raw zone
///   move otherwise).
///
/// ## Wiring
/// The permissions follow the card itself, so every way of building it has
/// them.
///
/// ## Deferred (v1 gaps, isolated)
/// - <b>"Look at the top card any time"</b> as an interactive peek surface is
///   modelled as the reveal-top rider on the registry grant (the top is public
///   to the controller); there is no separate hidden-peek UI affordance.
/// - <b>Sorcery timing</b>: a card cast from the top obeys the normal timing
///   rules — Mystic Forge does not grant flash.
/// </summary>
[CardName("Mystic Forge")]
public static class MysticForgeFactory
{
    public const string CardName = "Mystic Forge";
    public const string PrintedManaCost = "{4}";

    public const string LookTopDescription =
        "You may look at the top card of your library any time.";

    public const string CastFromTopDescription =
        "You may cast artifact spells and colorless spells from the top of your library.";

    public const string ExileTopDescription =
        "{T}, Pay 1 life: Exile the top card of your library.";

    /// <summary>Life paid to activate the exile ability (CR 118.8).</summary>
    public const int ExileLifeCost = 1;

    /// <summary>Build Mystic Forge.</summary>
    public static Artifact Create(Player owner) => Create(owner, continuousEffects: null);

    /// <summary>The overload the production dispatch invokes; the permissions
    /// need no service from <paramref name="continuousEffects"/>.</summary>
    public static Artifact Create(Player owner, ContinuousEffectsService? continuousEffects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var forge = new Artifact(CardName, PrintedManaCost);
        Permanent abilitySource = forge;
        forge.SetOwner(owner);
        forge.SetController(owner);

        // ----------------------------------------------------------------
        // CR 604.1 — description-only static markers (UI / shape surface).
        // Live behaviour is the LibraryTopPlayPermissions grant wired below.
        // ----------------------------------------------------------------
        forge.AddAbility(new StaticAbility(
            source: forge,
            controller: owner,
            description: LookTopDescription,
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));

        forge.AddAbility(new StaticAbility(
            source: forge,
            controller: owner,
            description: CastFromTopDescription,
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));

        // ----------------------------------------------------------------
        // CR 602.1 — {T}, Pay 1 life: Exile the top card of your library.
        // ----------------------------------------------------------------
        var exileEffect = new Effect(
            $"{CardName}: exile the top card of your library",
            () => ExileTopCard(abilitySource));

        var exileAbility = new ActivatedAbility(
            source: forge,
            controller: owner,
            costs: new ICost[]
            {
                AdditionalCost.Tap(forge),
                new PayLifeCost(ExileLifeCost),
            },
            effects: new IEffect[] { exileEffect });

        forge.AddAbility(exileAbility);

        // CR 601.3e / 305.1 / 401.5 — "you may cast artifact spells and colorless spells from
        // the top of your library", which the controller may look at, while
        // Mystic Forge is on the battlefield.
        ZonePlayPermissions.WhileOnBattlefield(
            forge, LibraryTopPlayPermissions.Permission(TopPlayFilter.Artifacts));
        ZonePlayPermissions.WhileOnBattlefield(
            forge, LibraryTopPlayPermissions.Permission(TopPlayFilter.Colorless, LibraryTopVisibility.Hidden));

        return forge;
    }

    /// <summary>
    /// Move the top card of <paramref name="forge"/>'s controller's library to
    /// exile (CR 406). Pure zone move — no replacement / trigger routing beyond
    /// the normal zone-change event.
    /// </summary>
    private static void ExileTopCard(Permanent forge)
    {
        var controller = forge.Controller ?? forge.Owner;
        if (controller == null) return;

        var top = controller.Zones.Library.GetCards().FirstOrDefault();
        if (top == null) return;

        controller.Zones.Library.RemoveCard(top);
        controller.Zones.Exile.AddCard(top);
        top.SetZone(ZoneType.Exile);
    }
}
