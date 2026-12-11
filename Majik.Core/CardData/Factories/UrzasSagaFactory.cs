using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.CardData.Factories;

/// <summary>Urza's Saga. Its printed chapters are installed by <see cref="SagaBinder"/>.</summary>
[CardName("Urza's Saga")]
public static class UrzasSagaFactory
{
    public const string CardName = "Urza's Saga";

    public static Land Create(Player owner) =>
        Create(owner, zoneService: null, effects: null);

    public static Land Create(
        Player owner,
        ZoneService? zoneService,
        ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Primary type Land — matches ScryfallCardFactory.PickPrimaryType
        // ordering (Land > Enchantment). CR 205.4 — subtypes Urza's + Saga.
        var saga = new Land(
            name: CardName,
            subtypes: new[] { CardSubtype.Urzas, CardSubtype.Saga });

        saga.SetOwner(owner);
        saga.SetController(owner);

        // CR 205.2a — additional card types stack on the primary. Add
        // Enchantment so HasType(CardType.Enchantment) matches (the
        // Land base only stamps CardType.Land).
        saga.AddCardType(CardType.Enchantment);

        var entity = EmbeddedCardRepository.Shared.GetByName(CardName)
            ?? throw new InvalidOperationException($"Missing printed card {CardName}.");
        SagaBinder.Bind(saga, entity, effects, zoneService);

        return saga;
    }
}
