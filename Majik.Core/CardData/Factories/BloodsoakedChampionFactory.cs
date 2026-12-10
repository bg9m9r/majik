using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Bloodsoaked Champion (Khans of Tarkir, {B}).
///
/// Creature — Human Warrior 2/1. Oracle text (verified against Scryfall
/// 2026-06-02):
///   "This creature can't block.
///    Raid — {1}{B}: Return this card from your graveyard to the
///    battlefield. Activate only if you attacked this turn."
///
/// Bloodsoaked Champion composes two analogue shapes already in the engine:
/// - <b>"This creature can't block." (CR 509.1c)</b> — the same non-expiring
///   <c>RuleEffects.Cant</c> rider as
///   <see cref="GravecrawlerFactory"/> / Bloodghast / Bloodbraid Marauder.
/// - <b>Graveyard-activated self-return (CR 113.6 / 117.1a)</b> — the
///   <c>{cost}: Return this card from your graveyard to the battlefield</c>
///   shape from <see cref="SqueeDubiousMonarchFactory"/> (mana cost as a
///   <see cref="ManaCostCost"/> on an <see cref="ActivatedAbility"/>; the
///   self-return is performed in the resolution effect via
///   <see cref="ZoneService.MoveCard"/> when available so ETB triggers fire,
///   CR 603.6a). Bloodsoaked Champion's return carries NO additional cost
///   (Squee exiles three other graveyard cards) — only the {1}{B} mana cost.
///
/// The <b>Raid</b> ability word (CR 702 reminder — Raid is purely an ability
/// word, no rules meaning) is realised as "Activate only if you attacked
/// this turn" — a per-activation legality gate (CR 605.1b activation-timing
/// style restriction). It is wired through the
/// <see cref="ActivatedAbility"/>'s <c>canActivateCheck</c> hook, which
/// surfaces the predicate to <see cref="Majik.Core.Rules.ActionValidator"/>
/// so the activation is enumerable only while the controller has attacked
/// this turn. The "attacked this turn" fact is tracked the same way
/// <see cref="BerserkFactory"/> tracks its "if it attacked this turn" clause:
/// a live <see cref="CreatureAttacksEvent"/> listener flips an internal flag
/// when a creature controlled by Bloodsoaked Champion's owner is declared as
/// an attacker. The flag is cleared as every turn starts, whoever's it is
/// ("this turn", CR 500.1), and stays set while the Champion changes zones.
///
/// The base card shape (name / Creature type / Human Warrior subtypes / {B}
/// cost / 2/1 body) is materialised from the embedded JSON definition
/// (<c>bloodsoaked-champion.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>; the can't-block rider and the
/// Raid activated ability are layered on here because the JSON
/// <c>AbilityDefinition</c> schema expresses neither yet (same posture as
/// <see cref="SqueeDubiousMonarchFactory"/> / <see cref="BloodbraidMarauderFactory"/>).
///
/// ## Implemented (v1)
/// - <b>Creature shape</b> Human Warrior 2/1 at printed cost {B}.
/// - <b>"This creature can't block." (CR 509.1b)</b> — a
///   <see cref="CombatRestriction.CannotBlock"/> restriction, made as the
///   Champion enters the battlefield and gone as it leaves (CR 611.3a).
/// - <b>Raid {1}{B} graveyard-return (CR 113.6 / 117.1a)</b>:
///   <see cref="ActivatedAbility"/> carrying a {1}{B}
///   <see cref="ManaCostCost"/>, activated from the graveyard. The
///   <c>canActivateCheck</c> gate enforces "Activate only if you attacked this
///   turn". On resolution the Champion is returned from its owner's graveyard to
///   the battlefield, if it is still there.
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the shape and the return ability; with no
///   game to see an attack its gate stays closed.
/// </summary>
[CardName("Bloodsoaked Champion")]
public static class BloodsoakedChampionFactory
{
    public const string CardName = "Bloodsoaked Champion";

    /// <summary>JSON slug for the embedded base-shape definition.</summary>
    public const string Slug = "bloodsoaked-champion";

    /// <summary>Raid return cost — CR 117.3.</summary>
    public const string RaidReturnCost = "{1}{B}";

    public const int Power = 2;
    public const int Toughness = 1;

    /// <summary>Bloodsoaked Champion as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var owner = ctx.Owner;

        // "Raid — … Activate only if you attacked this turn."
        var attacked = ctx.FlagForThisTurn();
        ctx.Services.EventBus.Subscribe<CreatureAttacksEvent>(e =>
        {
            if (ReferenceEquals(e.Attacker.Controller, owner)) attacked.Set();
        });
        var card = Build(owner, attacked);
        Permanent source = card;

        // "This creature can't block." CR 509.1b, 611.3a.
        ctx.ContinuousEffectWhileOnBattlefield(card, () => RuleEffects.Cant(
            CombatRestriction.CannotBlock,
            target: source,
            untilEndOfTurn: false));
        return card;
    }

    /// <summary>The printed shape and the return ability, with no game to see an
    /// attack or hold the restriction.</summary>
    public static Creature Create(Player owner) => Build(owner, new TurnFlag());

    private static Creature Build(Player owner, TurnFlag attacked)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature, Human
        // Warrior subtypes, {B}, 2/1). The JSON carries no abilities — the
        // can't-block rider + Raid ability are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // Raid activated ability — {1}{B}: Return this card from your
        // graveyard to the battlefield. Activate only if you attacked this
        // turn. (CR 113.6 / 117.1a; gate via canActivateCheck — CR 605.1b
        // style activation legality.)
        // ----------------------------------------------------------------
        var returnEffect = Effect.WithContext(
            $"{CardName}: return self from graveyard to battlefield (Raid)",
            rc =>
            {
                var zoneServiceInPlay = ResolvingGame.Zones(rc, null);
                // Re-check zone at resolution — only returns from the owner's
                // graveyard (printed "from your graveyard").
                if (!rc.SourceIsStillThatCard(abilitySource, ZoneType.Graveyard)) return;
                if (!ReferenceEquals(abilitySource.Owner, owner)) return;
                if (!owner.Zones.Graveyard.GetCards().Contains(abilitySource)) return;

                if (zoneServiceInPlay != null)
                {
                    // ZoneService.MoveCard fires ETB triggers + replacements
                    // (CR 603.6a).
                    zoneServiceInPlay.MoveCard(abilitySource, ZoneType.Graveyard, ZoneType.Battlefield, owner);
                }
                else
                {
                    owner.Zones.Graveyard.RemoveCard(abilitySource);
                    owner.Zones.Battlefield.AddCard(abilitySource);
                    abilitySource.SetZone(ZoneType.Battlefield);
                    abilitySource.SetController(owner);
                }
            });

        var raidAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(RaidReturnCost) },
            effects: new IEffect[] { returnEffect },
            // "Activate only if you attacked this turn."
            canActivateCheck: () => attacked.IsSet)
        {
            ActivatedFrom = ZoneType.Graveyard,
        };

        card.AddAbility(raidAbility);

        return card;
    }
}
