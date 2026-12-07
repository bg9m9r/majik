using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Ajani, Nacatl Pariah // Ajani, Nacatl Avenger (Modern Horizons 3, {1}{W}).
///
/// <para>Front face, Legendary Creature — Cat Warrior 1/2:
/// "When Ajani enters, create a 2/1 white Cat Warrior creature token.
/// Whenever one or more other Cats you control die, you may exile Ajani, then
/// return him to the battlefield transformed under his owner's control."</para>
///
/// <para>Back face, Legendary Planeswalker — Ajani, red and white, loyalty 3:
/// "+2: Put a +1/+1 counter on each Cat you control.
/// 0: Create a 2/1 white Cat Warrior creature token. When you do, if you
/// control a red permanent other than Ajani, he deals damage equal to the
/// number of creatures you control to any target.
/// −4: Each opponent chooses an artifact, a creature, an enchantment, and a
/// planeswalker from among the nonland permanents they control, then
/// sacrifices the rest."</para>
/// </summary>
[CardName("Ajani, Nacatl Pariah // Ajani, Nacatl Avenger")]
public static class AjaniNacatlPariahFactory
{
    public const string FrontName = "Ajani, Nacatl Pariah";
    public const string BackName = "Ajani, Nacatl Avenger";
    public const string FrontCost = "{1}{W}";
    public const int BackLoyalty = 3;
    private const string TokenName = "Cat Warrior";

    private static readonly CardType[] KeptTypes =
        { CardType.Artifact, CardType.Creature, CardType.Enchantment, CardType.Planeswalker };

    public static Creature Create(Player owner) => Create(owner, zones: null);

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Create(ctx.Owner, ctx.Services.Zones);
    }

    internal static Creature Create(Player owner, ZoneService? zones)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: FrontName,
            manaCost: FrontCost,
            power: 1,
            toughness: 2,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Cat, CardSubtype.Warrior });

        card.SetOwner(owner);
        card.SetController(owner);

        card.MdfcState = new MdfcState(FrontName, BackName,
            new BackFaceCharacteristics(
                name: BackName,
                isCreature: false,
                power: 0,
                toughness: 0,
                types: new[] { CardType.Planeswalker },
                subtypes: new[] { CardSubtype.Ajani },
                supertypes: new[] { CardSupertype.Legendary },
                colors: new[] { ManaColor.Red, ManaColor.White },
                loyalty: BackLoyalty));

        card.AddFrontFaceAbility(EntersToken(card, owner, zones));
        card.AddFrontFaceAbility(CatsDie(card, owner));

        card.AddBackFaceAbility(PlusTwo(card));
        card.AddBackFaceAbility(Zero(card));
        card.AddBackFaceAbility(MinusFour(card));

        return card;
    }

    private static IReadOnlyList<Creature> CreateCatWarrior(ResolutionContext rc, Player you, ZoneService? built) =>
        TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec(
                Name: TokenName,
                Power: 2,
                Toughness: 1,
                Subtypes: new[] { CardSubtype.Cat, CardSubtype.Warrior },
                Colors: new[] { ManaColor.White }),
            you,
            count: 1,
            ResolvingGame.Zones(rc, built),
            ResolvingGame.Replacements(rc, null));

    private static TriggeredAbility EntersToken(Creature card, Player owner, ZoneService? zones) =>
        new(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[]
            {
                Effect.WithContext($"{FrontName}: create a 2/1 white Cat Warrior creature token",
                    rc => CreateCatWarrior(rc, rc.Controller, zones)),
            },
            activeZones: new[] { ZoneType.Battlefield });

    private static TriggeredAbility CatsDie(Creature card, Player owner) =>
        new(
            source: card,
            controller: owner,
            // CR 603.2c, 603.10a — once per event, read as the Cats last were.
            condition: BatchedTriggerCondition.On<CardMovedEvent>((e, _) =>
                e.FromZone == ZoneType.Battlefield
                && e.ToZone == ZoneType.Graveyard
                && !ReferenceEquals(e.Card, card)
                && e.LkiHasType(CardType.Creature)
                && e.LkiHasSubtype(CardSubtype.Cat)
                && ReferenceEquals(e.LkiController, card.Controller ?? owner)),
            effects: new IEffect[]
            {
                Fx.Inline($"{FrontName}: you may exile him, then return him transformed", async rc =>
                {
                    if (!rc.SourceIsTheObjectThatTriggered(card)) return;
                    if (rc.AgentFor(rc.Controller) is { } agent
                        && !await agent.ChooseOptionalAsync(
                            "Exile Ajani, then return him to the battlefield transformed?",
                            BotIntent.CardAdvantage, FrontName, rc.Ct).ConfigureAwait(false))
                        return;
                    await ReturnTransformed.ExileThenReturnAsync(rc, card).ConfigureAwait(false);
                }),
            },
            activeZones: new[] { ZoneType.Battlefield });

    // CR 108.4 — "you control" / "they control": whoever owns them.
    private static List<Permanent> PermanentsOf(Player player) =>
        SacrificeChoice.Controlled(player).ToList();

    private static LoyaltyAbility PlusTwo(Creature card) =>
        new(card, +2, (ResolutionContext rc) =>
        {
            foreach (var cat in PermanentsOf(rc.Controller)
                .Where(p => CurrentTypes.HasSubtype(p, CardSubtype.Cat)))
            {
                CountersService.Add(cat, CounterType.PlusOnePlusOne, 1,
                    ResolvingGame.Replacements(rc, null), ResolvingGame.EventBus(rc, null));
            }
        });

    private static LoyaltyAbility Zero(Creature card) =>
        new(card, 0, new IEffect[]
        {
            Fx.Inline($"{BackName}: create a 2/1 white Cat Warrior creature token", async rc =>
            {
                var you = rc.Controller;
                // CR 603.12 — "When you do": one reflexive trigger for each Cat
                // Warrior made this way, if the intervening "if" holds.
                var made = CreateCatWarrior(rc, you, null).Count(t => t.Name == TokenName);
                for (var i = 0; i < made; i++)
                {
                    if (!ControlsOtherRedPermanent(you, card)) return;
                    await ReflexiveTrigger.FireAsync(DamageTrigger(card, you), rc).ConfigureAwait(false);
                }
            }),
        });

    private static bool ControlsOtherRedPermanent(Player you, Creature card) =>
        PermanentsOf(you).Any(p => !ReferenceEquals(p, card) && p.GetEffectiveColors().Contains(ManaColor.Red));

    private static TriggeredAbility DamageTrigger(Creature card, Player you) =>
        ReflexiveTrigger.Create(
            card,
            you,
            $"{BackName}: damage equal to the number of creatures you control to any target",
            new IEffect[]
            {
                Fx.Inline($"{BackName}: deal the damage", rc =>
                {
                    // CR 603.4 — the "if" is checked again on resolution.
                    if (!ControlsOtherRedPermanent(rc.Controller, card)) return ValueTask.CompletedTask;
                    var creatures = PermanentsOf(rc.Controller).Count(p => p.IsEffectivelyCreature());
                    foreach (var target in rc.ChosenTargets.SelectMany(slot => slot))
                        Fx.DealDamageFrom(card, target, creatures);
                    return ValueTask.CompletedTask;
                }),
            },
            new[] { LoyaltyTarget.AnyTarget($"{BackName}: deal damage to any target").ToRequest() });

    private static LoyaltyAbility MinusFour(Creature card) =>
        new(card, -4, new IEffect[]
        {
            Fx.Inline($"{BackName}: each opponent keeps one of each type and sacrifices the rest", async rc =>
            {
                if (rc.Game is not { } game) return;
                var sacrificed = new List<(Permanent Permanent, Player By)>();
                foreach (var opponent in game.AllPlayers.Where(p => !ReferenceEquals(p, rc.Controller)))
                {
                    var nonland = PermanentsOf(opponent)
                        .Where(p => !CurrentTypes.HasType(p, CardType.Land)).ToList();
                    var kept = await ChooseKeptAsync(rc, opponent, nonland).ConfigureAwait(false);
                    sacrificed.AddRange(nonland.Where(p => !kept.Contains(p)).Select(p => (p, opponent)));
                }
                // All choices are made before anything is sacrificed.
                var bus = ResolvingGame.EventBus(rc, null);
                foreach (var (permanent, by) in sacrificed)
                {
                    if (bus is null) Fx.Sacrifice(permanent);
                    else Fx.Sacrifice(permanent, by, bus);
                }
            }),
        });

    // A permanent of several types may be chosen for more than one of them.
    private static async ValueTask<HashSet<Permanent>> ChooseKeptAsync(
        ResolutionContext rc, Player opponent, IReadOnlyList<Permanent> nonland)
    {
        var kept = new HashSet<Permanent>();
        foreach (var type in KeptTypes)
        {
            // Most expensive first: the answer a seat with no preference gives.
            var ofType = nonland.Where(p => CurrentTypes.HasType(p, type))
                .OrderByDescending(p => ManaCost.Parse(p.ManaCost ?? "").TotalValue).ToList();
            if (ofType.Count == 0) continue;
            var pick = ofType[0];
            if (ofType.Count > 1 && rc.AgentFor(opponent) is { } agent)
            {
                var chosen = await agent.ChooseAsync(rc.Game!.AsSeenBy(opponent), new ChoiceRequest(
                    ChoiceKind.PickN,
                    $"{BackName}: choose the {type.ToString().ToLowerInvariant()} you keep",
                    Min: 1,
                    Max: 1,
                    Candidates: ofType.Cast<object>().ToList(),
                    Intent: BotIntent.Protection), rc.Ct).ConfigureAwait(false);
                if (chosen.OfType<Permanent>().FirstOrDefault(ofType.Contains) is { } named) pick = named;
            }
            kept.Add(pick);
        }
        return kept;
    }
}
