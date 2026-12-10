using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Demilich — {U}{U}{U}{U} Creature — Skeleton Wizard 4/3.
///   "This spell costs {U} less to cast for each instant and sorcery spell
///    you've cast this turn.
///    Whenever this creature attacks, exile up to one target instant or
///    sorcery card from your graveyard. Copy it. You may cast the copy.
///    You may cast this card from your graveyard by exiling four instant
///    and/or sorcery cards from your graveyard in addition to paying its
///    other costs."
///
/// The last line is read from the card's text when it is built
/// (<see cref="Card.PrintedGraveyardCastCost"/>), so it has nothing here.
/// </summary>
[CardName("Demilich")]
public static class DemilichFactory
{
    public const string CardName = "Demilich";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{U}{U}{U}{U}",
            power: 4,
            toughness: 3,
            subtypes: new[] { CardSubtype.Skeleton, CardSubtype.Wizard });
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 601.2f, 118.7 — {U} less for each instant and sorcery spell cast
        // this turn, countered ones included.
        card.AddAbility(new CostReductionAbility(
            totalReducer: static caster => caster.InstantAndSorcerySpellsCastThisTurn,
            description: "This spell costs {U} less to cast for each instant and sorcery spell you've cast this turn.")
        {
            Color = ManaColor.Blue,
        });

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[]
            {
                new Effect(
                    $"{CardName}: exile up to one target instant or sorcery card from your graveyard, copy it, you may cast the copy",
                    static async ctx => await ExileCopyAndMayCastAsync(ctx).ConfigureAwait(false)),
            },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Target("up to one target instant or sorcery card in your graveyard", min: 0, max: 1),
                    BotIntent.CardAdvantage),
            }));

        return card;
    }

    private static async Task ExileCopyAndMayCastAsync(ResolutionContext ctx)
    {
        if (ctx.ChosenTargets is not [[Card target, ..], ..]) return;
        if (ResolvingGame.Zones(ctx, null) is not { } zones) return;

        await zones.MoveCardToAsync(target, ZoneType.Exile, ctx).ConfigureAwait(false);
        await CardCopies.MayCastCopyAsync(ctx, ctx.Controller, target).ConfigureAwait(false);
    }
}
