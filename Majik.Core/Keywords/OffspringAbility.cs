using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.169 — Offspring. "Offspring {cost}" is a keyword on a creature card
/// representing two abilities (CR 702.169a):
///
/// <list type="number">
/// <item>A static ability of the creature spell: "You may pay an additional
/// {cost} as you cast this spell." — modelled by
/// <see cref="Majik.Core.Costs.OffspringAdditionalCost"/>, which stamps
/// <see cref="Card.WasOffspringPaid"/> when the optional cost is paid.</item>
/// <item>A triggered ability of the permanent the spell becomes (CR 702.169b):
/// "When this permanent enters, if its Offspring cost was paid, its controller
/// creates a token that's a copy of it, except it's 1/1." — built here.</item>
/// </list>
///
/// <para>The paid spell's trigger copies the permanent as it exists on resolution, or as
/// it last existed if it left. Each offspring inherits the printed abilities (Rules 608.2h, 707.2).</para>
/// </summary>
public static class OffspringAbility
{
    /// <summary>The 1/1 power/toughness of an Offspring token copy (CR 702.169b).</summary>
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    /// <summary>
    /// Build and attach the Offspring ETB triggered ability (CR 702.169b) to
    /// <paramref name="creature"/>. The trigger fires when the creature enters
    /// the battlefield; if its Offspring cost was paid at cast time
    /// (<see cref="Card.WasOffspringPaid"/>), the creature's controller creates
    /// a 1/1 token copy of it. Registers the trigger on
    /// <paramref name="triggers"/> when supplied so the centralised ETB event
    /// queues it automatically in a real match; otherwise the ability is
    /// attached for shape / direct-call observability.
    /// </summary>
    public static TriggeredAbility Attach(Permanent creature, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(creature);

        var etbEffect = new Effect(
            $"{creature.Name}: Offspring — create a 1/1 token copy if its cost was paid",
            async rc =>
            {
                if (rc.SourceView(creature).Cast.WasOffspringPaid)
                    await TokenFactory.CreateCopiesAsync(creature, rc.You(creature), rc, except: new CopyExceptions(PowerToughness: (TokenPower, TokenToughness)),
                        sourceObject: rc.SourceObject).ConfigureAwait(false);
            });

        var trigger = new TriggeredAbility(
            source: creature,
            controller: creature.Controller ?? creature.Owner!,
            condition: Triggers.OnEnterBattlefieldSelf(creature),
            effects: new IEffect[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield }) { KeywordName = "Offspring" };

        creature.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);
        return trigger;
    }
}
