using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Ral, Monsoon Mage // Ral, Leyline Prodigy (Modern Horizons 3, {1}{R}).
///
/// <para>Front face, Legendary Creature — Human Wizard 1/3:
/// "Instant and sorcery spells you cast cost {1} less to cast.
/// Whenever you cast an instant or sorcery spell during your turn, flip a coin.
/// If you lose the flip, Ral deals 1 damage to you. If you win the flip, you
/// may exile Ral. If you do, return him to the battlefield transformed under
/// his owner's control."</para>
///
/// <para>Back face, Legendary Planeswalker — Ral, blue and red, loyalty 2:
/// "Ral enters with an additional loyalty counter on him for each instant and
/// sorcery spell you've cast this turn.
/// +1: Until your next turn, instant and sorcery spells you cast cost {1} less
/// to cast.
/// −2: Ral deals 2 damage divided as you choose among one or two targets. Draw
/// a card if you control a blue permanent other than Ral.
/// −8: Exile the top eight cards of your library. You may cast instant and
/// sorcery spells from among them this turn without paying their mana
/// costs."</para>
/// </summary>
[CardName("Ral, Monsoon Mage // Ral, Leyline Prodigy")]
public static class RalMonsoonMageFactory
{
    public const string FrontName = "Ral, Monsoon Mage";
    public const string BackName = "Ral, Leyline Prodigy";
    public const string FrontCost = "{1}{R}";
    public const int BackLoyalty = 2;
    private const int DividedDamage = 2;
    private const int UltimateExileCount = 8;

    public static Creature Create(Player owner) =>
        Create(owner, effects: null, replacements: null, coinLoses: null);

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Create(ctx.Owner, ctx.Services.Effects, ctx.Services.Replacements);
    }

    /// <summary>Build Ral against whatever services are supplied.
    /// <paramref name="coinLoses"/> stands in for the game's seeded coin
    /// (true: you lose the flip).</summary>
    internal static Creature Create(
        Player owner,
        ContinuousEffectsService? effects,
        ReplacementBus? replacements,
        Func<bool>? coinLoses = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: FrontName,
            manaCost: FrontCost,
            power: 1,
            toughness: 3,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Human, CardSubtype.Wizard });
        Permanent source = card;

        card.SetOwner(owner);
        card.SetController(owner);

        card.MdfcState = new MdfcState(
            FrontName,
            BackName,
            new BackFaceCharacteristics(
                name: BackName,
                isCreature: false,
                power: 0,
                toughness: 0,
                types: new[] { CardType.Planeswalker },
                subtypes: new[] { CardSubtype.Ral },
                supertypes: new[] { CardSupertype.Legendary },
                colors: new[] { ManaColor.Blue, ManaColor.Red },
                loyalty: BackLoyalty));

        card.AddFrontFaceAbility(InstantAndSorceryReduction());
        card.AddFrontFaceAbility(CoinFlipTrigger(card, owner, effects, coinLoses));

        // CR 614.1c, 614.12 — the back face's "enters with": on top of the
        // printed loyalty (CR 306.5b), when he enters with that face up.
        replacements?.Register(new EntersWithCountersReplacement(
            card,
            _ => CounterType.Loyalty,
            intent => source.UpBackFace is null
                ? 0
                : (intent.Controller ?? source.Owner ?? owner).InstantAndSorcerySpellsCastThisTurn));

        card.AddBackFaceAbility(PlusOne(card, effects));
        card.AddBackFaceAbility(MinusTwo(card));
        card.AddBackFaceAbility(MinusEight(card));

        return card;
    }

    private static bool IsInstantOrSorcery(ICard card) =>
        CurrentTypes.HasType(card, CardType.Instant) || CurrentTypes.HasType(card, CardType.Sorcery);

    private static SpellCostReductionAbility InstantAndSorceryReduction() => new(
        predicate: IsInstantOrSorcery,
        reduction: (_, _) => 1,
        description: "Instant and sorcery spells you cast cost {1} less to cast.");

    private static TriggeredAbility CoinFlipTrigger(
        Permanent card, Player owner, ContinuousEffectsService? effects, Func<bool>? coinLoses)
    {
        var condition = new EventTriggerCondition<SpellCastEvent>((e, _) =>
        {
            var you = card.Controller ?? owner;
            // "during your turn": the live game's active player.
            return ReferenceEquals(e.Spell.Controller, you)
                && IsInstantOrSorcery(e.Spell.Card)
                && (effects?.ActivePlayer is not { } active || ReferenceEquals(active, you));
        });

        var flip = Fx.Inline(
            $"{FrontName}: flip a coin (lose: 1 damage to you; win: you may return him transformed)",
            async rc =>
            {
                // CR 113.7a — the coin is flipped even if Ral has left, or
                // come back as another object; only the win needs him.
                var you = rc.Controller;
                var loses = coinLoses?.Invoke() ?? Majik.Core.Random.GameRandomRegistry.Get(you).Next(2) == 0;
                if (loses)
                {
                    Fx.DealDamageFrom(card, you, 1);
                    return;
                }
                if (!rc.SourceIsStillThatPermanent(card)) return;
                if (rc.Decisions.IsSeated(you)
                    && !await rc.Decisions.MayAsync(
                        you, rc.Game,
                        "You won the flip. Exile Ral, then return him to the battlefield transformed?",
                        BotIntent.CardAdvantage, FrontName, rc.Ct).ConfigureAwait(false))
                    return;
                await ReturnTransformed.ExileThenReturnAsync(rc, card).ConfigureAwait(false);
            });

        return new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { flip },
            activeZones: new[] { ZoneType.Battlefield });
    }

    private static LoyaltyAbility PlusOne(Creature card, ContinuousEffectsService? effects) =>
        new(card, +1, (ResolutionContext rc) =>
        {
            if (ResolvingGame.Effects(rc, effects) is not { } game) return;
            // CR 611.2a — it lasts though Ral leaves; each activation stacks.
            var end = rc.Controller.AddSpellCostReduction(InstantAndSorceryReduction());
            game.Register(RuleEffects.WhenItEnds(end).UntilNextTurnOf(rc.Controller));
        });

    private static LoyaltyAbility MinusTwo(Permanent card) =>
        TargetedLoyalty.CreateAsync(
            card,
            -2,
            LoyaltyTarget.AnyTarget("Ral deals 2 damage divided as you choose among one or two targets")
                with { Max = DividedDamage },
            (rc, legal) =>
            {
                // CR 601.2d, 608.2b — the division was announced with the
                // targets; the share of a target no longer legal is lost.
                var chosen = rc.ChosenTargets[0];
                var division = rc.DamageDivisionOrEmpty;
                using (Fx.ChangeTogether(rc))
                {
                    for (var i = 0; i < chosen.Count; i++)
                    {
                        if (!legal.Contains(chosen[i])) continue;
                        var share = division.FirstOrDefault(a => a.TargetSlotPosition == i)?.Amount
                            ?? DividedDamage / chosen.Count;
                        Fx.DealDamageFrom(card, chosen[i], share);
                    }
                }
                // CR 108.4 — "if you control": whoever owns it.
                if (SacrificeChoice.Controlled(rc.Controller)
                    .Any(p => !ReferenceEquals(p, card) && p.GetEffectiveColors().Contains(ManaColor.Blue)))
                {
                    Fx.DrawCards(rc.Controller, 1);
                }
                return ValueTask.CompletedTask;
            },
            new DamageDivisionSpec(DividedDamage));

    private static LoyaltyAbility MinusEight(Creature card) =>
        new(card, -8, new IEffect[]
        {
            Fx.Inline($"{BackName}: exile the top eight; cast the instants and sorceries free this turn", async rc =>
            {
                var you = rc.Controller;
                if (ResolvingGame.Zones(rc, null) is not { } zones) return;
                var exiled = you.Zones.Library.GetCards().Take(UltimateExileCount).OfType<Card>().ToList();
                foreach (var top in exiled)
                    await zones.MoveCardToAsync(top, ZoneType.Exile, rc, you).ConfigureAwait(false);

                // CR 118.9, 601.3 — "may cast": only the instants and sorceries,
                // at their normal timing, until this turn's cleanup (CR 514.2).
                var castable = exiled.Where(c => c.Zone == ZoneType.Exile && IsInstantOrSorcery(c)).ToList();
                if (castable.Count == 0) return;
                foreach (var spell in castable) spell.GrantRuntimeExileCast(you, ManaCost.Zero);
                ExilePlayPermission.ScheduleRevocation(you, ExilePlayExpiry.EndOfTurn, ResolvingGame.EventBus(rc, null), () =>
                {
                    foreach (var spell in castable) spell.ClearRuntimeExileCast();
                });
            }),
        });
}
