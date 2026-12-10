using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Roiling Vortex (Zendikar Rising, {1}{R}).
///
/// Enchantment. Oracle text:
///   "At the beginning of each player's upkeep, this enchantment deals 1
///    damage to them.
///    Whenever a player casts a spell, if no mana was spent to cast that
///    spell, this enchantment deals 5 damage to that player.
///    {R}: Your opponents can't gain life this turn."
///
/// - <b>Upkeep (CR 603.1 / 503.1)</b>: a trigger on every player's upkeep,
///   1 to the active player.
/// - <b>Free cast (CR 603.1)</b>: over <see cref="SpellCastEvent"/> gated on
///   <see cref="Majik.Core.Spells.Spell.WasFreeCast"/>, 5 to the caster.
/// - <b>{R} (CR 602, 119.6, 514.2)</b>: registers a
///   <see cref="CantGainLife"/> covering its controller's opponents on the
///   game's replacement bus, dropped in the cleanup step.
///
/// Both pings are damage from the Vortex through the one damage funnel
/// (#3991), so prevention and "can't be prevented" apply to them.
/// </summary>
[CardName("Roiling Vortex")]
public static class RoilingVortexFactory
{
    public const string CardName = "Roiling Vortex";
    public const string PrintedManaCost = "{1}{R}";
    public const int FreeCastDamage = 5;

    /// <summary>Card shape only: the abilities are attached, nothing is registered.</summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, triggers: null, replacements: null);

    /// <summary>
    /// The live game's build (#3887): the {R} ability registers on the
    /// game's replacement bus, which every player's life gain consults.
    /// </summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Create(ctx.Owner, triggers: null, replacements: ctx.Services.Replacements, eventBus: ctx.Services.EventBus);
    }

    /// <summary>
    /// Construct Roiling Vortex with optional runtime services.
    /// <paramref name="triggers"/> registers both triggers;
    /// <paramref name="replacements"/> is the bus the {R} ability's
    /// "can't gain life this turn" is registered on (without one it does nothing).
    /// </summary>
    internal static Enchantment Create(
        Player owner,
        TriggerManager? triggers,
        ReplacementBus? replacements,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(CardName, PrintedManaCost);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // "At the beginning of each player's upkeep, this enchantment deals 1 damage to them."
        Player? upkeepPlayer = null;
        var upkeepTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<StepStartedEvent>((e, _) =>
            {
                if (e.StepType != StepStateType.Upkeep || e.Player is null) return false;
                upkeepPlayer = e.Player;
                return true;
            }),
            effects: new IEffect[]
            {
                new Effect($"{CardName}: 1 damage to the player whose upkeep it is", () =>
                {
                    var target = upkeepPlayer;
                    upkeepPlayer = null;
                    if (target is null || target.HasLost) return; // CR 113.7a: resolves even if this has left
                    // #3991 — damage from the Vortex, through the one funnel (CR 120.3); by last known information once it has left.
                    Majik.Core.Primitives.Fx.DealDamageFrom(abilitySource, target, 1);
                }),
            },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(upkeepTrigger);
        triggers?.RegisterTriggeredAbility(upkeepTrigger);

        // "Whenever a player casts a spell, if no mana was spent to cast that
        //  spell, this enchantment deals 5 damage to that player."
        Player? freeCastPlayer = null;
        var freeCastTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<SpellCastEvent>((e, _) =>
            {
                if (e.Spell is not Majik.Core.Spells.Spell s || !s.WasFreeCast) return false;
                freeCastPlayer = s.Controller;
                return true;
            }),
            effects: new IEffect[]
            {
                new Effect($"{CardName}: deal {FreeCastDamage} damage to the player who cast a free spell", () =>
                {
                    var target = freeCastPlayer;
                    freeCastPlayer = null;
                    if (target is null || target.HasLost) return; // CR 113.7a: resolves even if this has left
                    Majik.Core.Primitives.Fx.DealDamageFrom(abilitySource, target, FreeCastDamage);
                }),
            },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(freeCastTrigger);
        triggers?.RegisterTriggeredAbility(freeCastTrigger);

        // "{R}: Your opponents can't gain life this turn." (CR 119.6, 514.2)
        var opponentsCantGain = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{R}") },
            effects: new IEffect[]
            {
                new Effect($"{CardName}: your opponents can't gain life this turn", ctx =>
                {
                    // On the bus of the game this resolves in (a simulated
                    // copy has its own), never one captured at build.
                    var controllerId = ctx.Controller.Id;
                    ResolvingGame.Replacements(ctx)?.Register(
                        new CantGainLife(p => p.Id != controllerId, untilEndOfTurn: true, source: abilitySource));
                    return ValueTask.CompletedTask;
                }),
            });
        card.AddAbility(opponentsCantGain);

        return card;
    }
}
