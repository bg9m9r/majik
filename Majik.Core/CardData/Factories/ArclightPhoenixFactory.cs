using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Arclight Phoenix (Guilds of Ravnica, {3}{R}).
///
/// Creature — Phoenix 3/2. Oracle text:
///   "Flying, haste
///    At the beginning of combat on your turn, if you've cast three or more
///    instant and sorcery spells this turn, return this card from your
///    graveyard to the battlefield."
///
/// ## Implemented (v1)
/// - 3/2 Phoenix creature with mana cost {3}{R}.
/// - <see cref="KeywordAbility"/> markers for Flying (CR 702.9) and Haste
///   (CR 702.10).
/// - Triggered ability scoped to <see cref="ZoneType.Graveyard"/>
///   (CR 603.6d — abilities that function only from a non-battlefield zone),
///   firing on <see cref="StepStartedEvent"/> for
///   <see cref="Majik.Core.StateMachine.StepStateType.BeginningOfCombat"/>
///   filtered to the controller's own turns, with the printed intervening "if"
///   (CR 603.4): three or more instant and sorcery spells this turn, checked as
///   the ability would trigger and again as it resolves. It returns the Phoenix
///   from its owner's graveyard if it is still there.
/// - Per-turn instant+sorcery count is held per card instance, incremented on
///   every <see cref="SpellCastEvent"/> whose spell is controlled by the
///   Phoenix's owner and whose card has <see cref="CardType.Instant"/> or
///   <see cref="CardType.Sorcery"/>, and reset on each
///   <see cref="TurnStartedEvent"/> (CR 500.1).
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the shape; with no game nothing is counted,
///   so the "if" is never true.
/// </summary>
[CardName("Arclight Phoenix")]
public static class ArclightPhoenixFactory
{
    public const string CardName = "Arclight Phoenix";
    public const string PrintedManaCost = "{3}{R}";

    /// <summary>Instant and sorcery spells the "if" asks for.</summary>
    public const int SpellsRequired = 3;

    /// <summary>Arclight Phoenix as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var owner = ctx.Owner;
        var casts = new int[] { 0 };
        ctx.Services.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (!ReferenceEquals(e.Spell.Controller, owner)) return;
            var spellCard = e.Spell.Card;
            if (spellCard.HasType(CardType.Instant) || spellCard.HasType(CardType.Sorcery)) casts[0]++;
        });
        // CR 500.1 — "this turn".
        ctx.Services.EventBus.Subscribe<TurnStartedEvent>(_ => casts[0] = 0);
        return Build(owner, () => casts[0]);
    }

    /// <summary>The printed shape, with no game to count casts in.</summary>
    public static Creature Create(Player owner) => Build(owner, static () => 0);

    private static Creature Build(Player owner, Func<int> castsThisTurn)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 3,
            toughness: 2,
            subtypes: new[] { CardSubtype.Phoenix });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.9 — Flying. CR 702.10 — Haste.
        card.AddAbility(new KeywordAbility("Flying", card, owner));
        card.AddAbility(new KeywordAbility("Haste", card, owner));

        // ----------------------------------------------------------------
        // Begin-combat trigger — CR 603.1 / CR 603.6d / CR 500.4.
        //   "At the beginning of combat on your turn, if you've cast three
        //    or more instant and sorcery spells this turn, return this card
        //    from your graveyard to the battlefield."
        // ----------------------------------------------------------------
        var returnEffect = new Effect(
            $"{CardName}: return from graveyard to battlefield",
            ctx =>
            {
                // CR 603.6d — the ability functions from the graveyard. The
                // Phoenix may have left it since the ability triggered.
                if (!ctx.SourceIsStillThatCard(abilitySource, ZoneType.Graveyard)) return ValueTask.CompletedTask;
                ResolvingGame.Zones(ctx, null)?.MoveCard(abilitySource, ZoneType.Graveyard, ZoneType.Battlefield, ctx.You(abilitySource));
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(
                owner, Majik.Core.StateMachine.StepStateType.BeginningOfCombat),
            effects: new IEffect[] { returnEffect },
            // CR 603.4 — checked as it would trigger and again as it resolves.
            interveningIf: () => castsThisTurn() >= SpellsRequired,
            activeZones: new[] { ZoneType.Graveyard }));

        return card;
    }
}
