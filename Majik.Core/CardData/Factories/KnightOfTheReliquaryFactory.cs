using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Knight of the Reliquary — {1}{G}{W} Creature — Human Knight 2/2.
///   "This creature gets +1/+1 for each land card in your graveyard.
///    {T}, Sacrifice a Forest or Plains: Search your library for a land card,
///    put it onto the battlefield, then shuffle."
/// </summary>
[CardName("Knight of the Reliquary")]
public static class KnightOfTheReliquaryFactory
{
    public const string CardName = "Knight of the Reliquary";
    public const string PrintedManaCost = "{1}{G}{W}";

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Build(ctx.Owner, ctx.Services.EventBus);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.ForEach(
            card,
            Quantity.Count(Selector.CardsIn(ZoneType.Graveyard, ObjectFilter.Is(CardType.Land) & ObjectFilter.OwnedByYou)),
            power: 1, toughness: 1));
        return card;
    }

    /// <summary>The card with no game: the static ability applies to nothing.</summary>
    public static Creature Create(Player owner) => Build(owner, eventBus: null);

    private static Creature Build(Player owner, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 2,
            toughness: 2,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Knight });
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        var search = new Effect(
            $"{CardName}: sac Forest/Plains, tutor a land -> battlefield, shuffle",
            async ctx =>
            {
                // "You" is the player who activated the ability, even if the
                // Knight has since left or changed hands (CR 109.5, 113.7a).
                var controller = ctx.You(ctx.Source as ICard ?? abilitySource);
                var lands = controller.Zones.Library.GetCards()
                    .Where(c => CurrentTypes.HasType(c, CardType.Land))
                    .ToList();

                var pick = await LibrarySearch.PromptOnlyAsync(ctx, controller, lands, "land card").ConfigureAwait(false);
                var zones = ResolvingGame.Zones(ctx, null);
                if (pick is not null && zones is not null)
                {
                    await zones.MoveCardToAsync(pick, ZoneType.Battlefield, ctx, controller: controller)
                        .ConfigureAwait(false);
                }

                // CR 701.24a — shuffle whether or not a card was found.
                LibraryShuffle.ShuffleLibrary(controller, "knight-of-the-reliquary");
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                AdditionalCost.Tap(card),
                new SacrificeFilteredCost(
                    p => CurrentTypes.HasSubtype(p, CardSubtype.Forest) || CurrentTypes.HasSubtype(p, CardSubtype.Plains),
                    "sacrifice a Forest or Plains", eventBus),
            },
            effects: new IEffect[] { search },
            rebindSafe: true));

        return card;
    }
}
