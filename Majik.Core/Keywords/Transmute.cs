using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.53 — transmute, one mechanism for every card that prints it
/// (<see cref="ZoneKeywords"/> adds it from the keyword line).
/// <para>"Transmute [cost]" means "[Cost], Discard this card: Search your
/// library for a card with the same mana value as this card, reveal it, put
/// it into your hand, then shuffle. Activate only as a sorcery"
/// (CR 702.53a). It works only while the card is in a player's hand
/// (CR 113.6) and is offered there with the priority actions
/// (<see cref="ActivationZone"/>). The mana value is the discarded card's
/// (CR 202.3; an {X} in its cost is 0 there, CR 107.3g).</para>
/// </summary>
public static class Transmute
{
    /// <summary>The printed name of the ability.</summary>
    public const string Keyword = "Transmute";

    /// <summary>The transmute ability of <paramref name="card"/> for
    /// <paramref name="costs"/> and discarding the card.
    /// <paramref name="label"/> is the keyword as printed.</summary>
    public static ActivatedAbility Build(ICard card, Player owner, IReadOnlyList<ICost> costs, string label)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(costs);

        // The card may be an instant or a sorcery: a resolving ability names
        // only a permanent source, so the effect keeps the card itself.
        var searches = new Effect(
            $"{label}: search your library for a card with the same mana value, reveal it, put it into your hand, then shuffle",
            ctx => SearchAsync(ctx, card));
        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: [.. costs, new DiscardSelfCost(card)],
            effects: [searches],
            // CR 702.53a — "Activate only as a sorcery."
            sorcerySpeed: true)
        {
            Label = label,
            KeywordName = Keyword,
            ActivatedFrom = ZoneType.Hand,
        };
    }

    private static async ValueTask SearchAsync(ResolutionContext ctx, ICard card)
    {
        if (ctx.Controller is not { } controller) return;
        var player = ResolvingGame.PlayerFor(ctx, controller);
        var manaValue = SpellManaValue.Of(card);
        await TypedCyclingFactory.TutorTypedCardAsync(
            ctx, player,
            c => SpellManaValue.Of(c) == manaValue,
            kindLabel: $"card with mana value {manaValue}",
            shuffleReason: card.Name,
            revealReason: $"{card.Name} ({Keyword.ToLowerInvariant()})").ConfigureAwait(false);
    }
}
