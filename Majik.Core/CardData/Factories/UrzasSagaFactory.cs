using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;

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
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Urzas, CardSubtype.Saga });

        saga.SetOwner(owner);
        saga.SetController(owner);

        // CR 205.2a — additional card types stack on the primary. Add
        // Enchantment so HasType(CardType.Enchantment) matches (the
        // Land base only stamps CardType.Land).
        saga.AddCardType(CardType.Enchantment);

        var entity = new CardEntity
        {
            // PLAN 08 — deterministic (cosmetic) id; reproducible on replay.
            ScryfallId = Majik.Core.Game.DeterministicIdScope.NewId().ToString(),
            Name = CardName,
            TypeLine = "Legendary Enchantment Land — Urza's Saga",
            OracleText = OracleText,
            Colors = "",
            ColorIdentity = "",
            Keywords = "",
        };
        SagaBinder.Bind(saga, entity, effects, zoneService);

        return saga;
    }

    private const string OracleText =
        "I — This Saga gains \"{T}: Add {C}.\"\n" +
        "II — This Saga gains \"{2}, {T}: Create a 0/0 colorless Construct artifact creature token with 'This token gets +1/+1 for each artifact you control.'\"\n" +
        "III — Search your library for an artifact card with mana cost {0} or {1}, put it onto the battlefield, then shuffle.";
}
