using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Tamiyo, Inquisitive Student // Tamiyo, Seasoned Scholar (Modern Horizons 3,
/// {U}).
///
/// <para>Front face, Legendary Creature — Moonfolk Wizard 0/3:
/// "Flying
/// Whenever Tamiyo attacks, investigate.
/// When you draw your third card in a turn, exile Tamiyo, then return her to
/// the battlefield transformed under her owner's control."</para>
///
/// <para>Back face, Legendary Planeswalker — Tamiyo, green and blue,
/// loyalty 2:
/// "+2: Until your next turn, whenever a creature attacks you or a
/// planeswalker you control, it gets -1/-0 until end of turn.
/// −3: Return target instant or sorcery card from your graveyard to your hand.
/// If it's a green card, add one mana of any color.
/// −7: Draw cards equal to half the number of cards in your library, rounded
/// up. You get an emblem with "You have no maximum hand size.""</para>
/// </summary>
[CardName("Tamiyo, Inquisitive Student // Tamiyo, Seasoned Scholar")]
public static class TamiyoInquisitiveStudentFactory
{
    public const string FrontName = "Tamiyo, Inquisitive Student";
    public const string BackName = "Tamiyo, Seasoned Scholar";
    public const string FrontCost = "{U}";
    public const int BackLoyalty = 2;

    public static Creature Create(Player owner) => Create(owner, zoneService: null);

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Create(ctx.Owner, ctx.Services.Zones);
    }

    internal static Creature Create(Player owner, ZoneService? zoneService)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: FrontName,
            manaCost: FrontCost,
            power: 0,
            toughness: 3,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Moonfolk, CardSubtype.Wizard });

        card.SetOwner(owner);
        card.SetController(owner);

        card.MdfcState = new MdfcState(FrontName, BackName,
            new BackFaceCharacteristics(
                name: BackName,
                isCreature: false,
                power: 0,
                toughness: 0,
                types: new[] { CardType.Planeswalker },
                subtypes: new[] { CardSubtype.Tamiyo },
                supertypes: new[] { CardSupertype.Legendary },
                colors: new[] { ManaColor.Green, ManaColor.Blue },
                loyalty: BackLoyalty));

        card.AddFrontFaceAbility(new KeywordAbility("Flying", card, owner));
        card.AddFrontFaceAbility(AttackInvestigate(card, owner, zoneService));
        card.AddFrontFaceAbility(ThirdDraw(card, owner));

        card.AddBackFaceAbility(PlusTwo(card));
        card.AddBackFaceAbility(MinusThree(card));
        card.AddBackFaceAbility(MinusSeven(card));

        return card;
    }

    private static TriggeredAbility AttackInvestigate(Creature card, Player owner, ZoneService? zoneService) =>
        new(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[]
            {
                Effect.WithContext($"{FrontName}: investigate", rc =>
                    Majik.Core.Primitives.Fx.Investigate(card.Controller ?? owner, ResolvingGame.Zones(rc, zoneService))),
            },
            activeZones: new[] { ZoneType.Battlefield });

    private static TriggeredAbility ThirdDraw(Creature card, Player owner) =>
        new(
            source: card,
            controller: owner,
            // CR 121.2 — cards are drawn one at a time, so the tally is 3 at
            // exactly one draw a turn.
            condition: new EventTriggerCondition<CardDrawnEvent>((e, _) =>
                ReferenceEquals(e.Player, card.Controller ?? owner) && e.Player.CardsDrawnThisTurn == 3),
            effects: new IEffect[]
            {
                Fx.Inline($"{FrontName}: exile her, then return her transformed", async rc =>
                    await ReturnTransformed.ExileThenReturnAsync(rc, card).ConfigureAwait(false)),
            },
            activeZones: new[] { ZoneType.Battlefield });

    // CR 603.7b, 611.2a — a delayed triggered ability with a duration: it
    // triggers each time, whether or not Tamiyo is still there.
    private static LoyaltyAbility PlusTwo(Creature card) =>
        new(card, +2, (ResolutionContext rc) =>
        {
            if (ResolvingGame.Triggers(rc, null) is not { } triggers
                || ResolvingGame.Effects(rc, null) is not { } effects) return;
            var you = rc.Controller;

            var attacked = new EventTriggerCondition<CreatureAttacksEvent>((e, ability) =>
            {
                var defender = e.DefendingPlayerOrPlaneswalker;
                // A battle you control is attacked by your own creatures
                // (CR 310.8, 506.3), so only a planeswalker counts here.
                if (!ReferenceEquals(defender, you)
                    && !(defender is Permanent walker && walker.IsEffectivePlaneswalker()
                        && ReferenceEquals(walker.Controller, you))) return false;
                ((TriggeredAbility)ability).SetTriggeringObject(e.Attacker);
                return true;
            });

            var watch = new RepeatingDelayedTriggeredAbility(card, you, attacked, About.NoObject, effects: new IEffect[]
            {
                Fx.Inline($"{BackName}: the attacking creature gets -1/-0 until end of turn", r =>
                {
                    if (r.TriggeringObject is { Card: Permanent attacker } seen
                        && attacker.Zone == ZoneType.Battlefield
                        && attacker.Ref == seen.Object
                        && ResolvingGame.Effects(r, effects) is { } live)
                    {
                        live.Register(PtEffects.PumpUntilEndOfTurn(attacker, -1, 0));
                    }
                    return ValueTask.CompletedTask;
                }),
            })
            {
                ExpiresAtCleanup = false,
            };

            triggers.RegisterDelayed(watch);
            effects.Register(new UntilNextTurnTeardownEffect(() => triggers.UnregisterTriggeredAbility(watch))
                .UntilNextTurnOf(you));
        });

    private static LoyaltyAbility MinusThree(Creature card) =>
        TargetedLoyalty.CreateAsync(
            card,
            -3,
            LoyaltyTarget.CardInYourGraveyard(
                "Return target instant or sorcery card from your graveyard to your hand",
                BotIntent.CardAdvantage,
                c => CurrentTypes.HasType(c, CardType.Instant) || CurrentTypes.HasType(c, CardType.Sorcery))
                with { Min = 1 },
            async (rc, legal) =>
            {
                var you = rc.Controller;
                if (ResolvingGame.Zones(rc, null) is not { } zones) return;
                foreach (var spell in legal.OfType<Card>())
                {
                    await zones.MoveCardToAsync(spell, ZoneType.Hand, rc, you).ConfigureAwait(false);
                    if (!CardColors.GetColors(spell).Contains(ManaColor.Green)) continue;
                    var color = rc.Decisions.IsSeated(you)
                        ? await rc.Decisions.ManaColorAsync(you, rc.Game, $"{BackName}: mana colour", ManaColor.Green, rc.Ct)
                            .ConfigureAwait(false)
                        : ManaColor.Green;
                    you.AddManaToPool(ManaCost.Parse(SymbolFor(color)), rc.ManaSource(), Majik.Core.Mana.ManaDuration.Step);
                }
            });

    private static LoyaltyAbility MinusSeven(Creature card) =>
        new(card, -7, (ResolutionContext rc) =>
        {
            var you = rc.Controller;
            Fx.DrawCards(you, (you.Zones.Library.GetCards().Count() + 1) / 2);
            // CR 114, 402.2 — the emblem's ability, for the rest of the game.
            you.AddEmblem(new Emblem(you, BackName, Array.Empty<IAbility>()));
            you.RemoveMaximumHandSizeForRestOfGame();
        });

    private static string SymbolFor(ManaColor color) => color switch
    {
        ManaColor.White => "{W}",
        ManaColor.Blue => "{U}",
        ManaColor.Black => "{B}",
        ManaColor.Red => "{R}",
        _ => "{G}",
    };
}
