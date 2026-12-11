using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Tests.Helpers;

/// <summary>
/// #4050 — "enters [tapped] with N counters" is a replacement the game's card
/// builder registers from the oracle text (<see cref="EntersWithCountersBinder"/>,
/// <see cref="EntersTappedBinder"/>), not a trigger on the card. This puts a
/// factory-built card through those binders and moves it onto the battlefield
/// through a <see cref="ZoneService"/>, the way the spell resolving does (from
/// the stack, CR 608.3), so a unit test sees what it enters with.
/// </summary>
public static class EntersWithCountersHarness
{
    private static readonly EmbeddedCardRepository Repo = new();

    public static T Enter<T>(T card, Action<Card>? cast = null, ZoneType from = ZoneType.Stack, int? castX = null) where T : ICard
    {
        // The cast stamps (X, colours spent) the spell carries as it resolves.
        cast?.Invoke((Card)(ICard)card);
        var entity = Repo.GetByName(card.Name)
            ?? throw new InvalidOperationException($"not in the card data: {card.Name}");
        var bus = new ReplacementBus();
        EntersTappedBinder.Bind(card, entity, bus);
        EntersWithCountersBinder.Bind(card, entity, bus);

        var owner = card.Owner ?? throw new InvalidOperationException($"{card.Name} has no owner");
        owner.Zones.GetZone(from).AddCard(card);
        ((Card)(ICard)card).SetZone(from);
        var zones = new ZoneService(eventBus: null, replacements: bus);
        if (from == ZoneType.Stack) zones.EnterFromSpell(card, owner, castX);
        else zones.MoveCard(card, from, ZoneType.Battlefield, owner);
        return card;
    }
}
