using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Augur of Autumn (Innistrad: Midnight Hunt, {1}{G}{G}).
///
/// Creature — Human Druid 2/3. Oracle text:
///   "You may look at the top card of your library any time.
///    You may play lands from the top of your library.
///    Coven — As long as you control three or more creatures with different
///    powers, you may cast creature spells from the top of your library."
///
/// ## Shape source
/// Card identity (name, {1}{G}{G}, 2/3, Creature — Human Druid) is loaded from
/// <c>Majik.Core/CardData/Cards/augur-of-autumn.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/>. The three oracle riders are attached in
/// code below as description-only <see cref="StaticAbility"/> entries.
///
/// ## Implemented
/// - <b>Play lands from the top of your library</b> (CR 601.3 / 305.1): a
///   <see cref="TopPlayFilter.Lands"/> + reveal-top permission
///   registered with <see cref="ZonePlayPermissions.WhileOnBattlefield"/>, so it is
///   held while Augur is on the battlefield. Same surface as Courser of Kruphix — when
///   the controller's top library card is a land they may play it as their land
///   for the turn (still consuming the CR 305.2 land drop).
/// - <b>Card shape</b> with three <see cref="StaticAbility"/> riders carrying
///   their printed descriptions (audit / dispatch / bot surfaces) plus
///   controller-side helpers:
///   - <see cref="LookAtTopOfLibrary"/> — the "look at the top card any time"
///     peek (CR 401.4). Returns the top card or null when the library is empty.
///   - <see cref="HasCoven"/> — the Coven condition (control three or more
///     creatures with different powers).
///
/// - <b>Coven — cast creature spells from the top</b> (CR 601.3): a second
///   <see cref="TopPlayFilter.Creatures"/> permission that holds only while
///   <see cref="HasCoven"/> does, asked each time the permission is.
///
/// ## Deferred (v1 gaps — documented)
/// - <b>"Look at the top card any time"</b> is modelled as the registry's
///   reveal-top rider (controller-side peek), not a separate hidden-peek UI.
/// </summary>
[CardName("Augur of Autumn")]
public static class AugurOfAutumnFactory
{
    public const string CardName = "Augur of Autumn";

    public const string LookAtTopDescription =
        "You may look at the top card of your library any time.";

    public const string PlayLandsFromTopDescription =
        "You may play lands from the top of your library.";

    public const string CovenCastFromTopDescription =
        "Coven — As long as you control three or more creatures with different powers, you may cast creature spells from the top of your library.";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("augur-of-autumn");

    /// <summary>Build Augur of Autumn.</summary>
    public static Creature Create(Player owner) => Create(owner, eventBus: null);

    /// <summary>The overload the production dispatch invokes; the permissions
    /// need no service from <paramref name="continuousEffects"/>.</summary>
    public static Creature Create(Player owner, ContinuousEffectsService? continuousEffects)
        => Create(owner, continuousEffects?.EventBus);

    /// <summary>
    /// Construct Augur of Autumn. Identity comes from the embedded JSON
    /// definition; the three oracle riders are attached as description-only
    /// <see cref="StaticAbility"/> entries (CR 604.1) and the two permissions
    /// follow the card. <paramref name="eventBus"/> is not used.
    /// </summary>
    public static Creature Create(Player owner, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.1 — static abilities. Three riders, each carrying its printed
        // description for audit / bot-surface visibility.
        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description: LookAtTopDescription));

        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description: PlayLandsFromTopDescription));

        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description: CovenCastFromTopDescription));

        // CR 601.3e / 305.1 / 401.5 — "you may play lands from the top of your library"
        // while Augur is on the battlefield.
        ZonePlayPermissions.WhileOnBattlefield(
            card, LibraryTopPlayPermissions.Permission(TopPlayFilter.Lands));

        // Coven — "you may cast creature spells from the top of your library"
        // while you control three or more creatures with different powers,
        // asked each time.
        ZonePlayPermissions.WhileOnBattlefield(
            card, LibraryTopPlayPermissions.Permission(
                TopPlayFilter.Creatures, LibraryTopVisibility.Hidden,
                activeWhile: static player => HasCoven(player)));

        return card;
    }

    /// <summary>
    /// Augur's "look at the top card of your library any time" rider as a
    /// controller-side peek (CR 401.4). Returns the top card of
    /// <paramref name="controller"/>'s library, or null when the library is
    /// empty. Pure read — no zone mutation, no event publish.
    /// </summary>
    public static ICard? LookAtTopOfLibrary(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return controller.Zones.Library.GetCards().FirstOrDefault();
    }

    /// <summary>
    /// The Coven condition: <paramref name="controller"/> controls three or
    /// more creatures with different powers (the printed Coven definition).
    /// Counts the distinct effective <see cref="Creature.Power"/> values among
    /// creatures the player controls on the battlefield; Coven is active when
    /// that count is three or more. Returns false when fewer than three
    /// distinct powers are present.
    /// </summary>
    public static bool HasCoven(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);

        var distinctPowers = controller.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => ReferenceEquals(c.Controller, controller))
            .Select(c => c.Power)
            .Distinct()
            .Count();

        return distinctPowers >= 3;
    }
}
