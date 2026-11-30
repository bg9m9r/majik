using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 702.83a — exalted: "Whenever a creature you control attacks alone, that
/// creature gets +1/+1 until end of turn." Each instance triggers separately
/// (CR 702.83b). The attacking creatures are read from the game's combat as
/// the trigger resolves (#4218, <see cref="Majik.Core.Combat.LiveCombat"/>).
/// </summary>
public static class Exalted
{
    /// <summary>The exalted trigger of <paramref name="source"/> (any permanent:
    /// Cathedral of War is a land).</summary>
    public static TriggeredAbility Build(Permanent source, Player controller)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controller);
        return new TriggeredAbility(
            source: source,
            controller: controller,
            condition: new EventTriggerCondition<CreatureAttacksEvent>(
                (e, _) => ReferenceEquals(e.Attacker.Controller, source.Controller)),
            effects: new IEffect[]
            {
                new Effect($"{source.Name}: Exalted — a creature attacking alone gets +1/+1 EOT", () =>
                {
                    var mine = Majik.Core.Combat.LiveCombat.AttackingCreatures()
                        .Where(c => ReferenceEquals(c.Controller, source.Controller))
                        .ToList();
                    // "attacks alone" (CR 506.5): it is the only creature declared as an attacker.
                    if (mine.Count != 1 || mine[0].ActiveEffects is null) return;
                    mine[0].ActiveEffects!.Register(new PumpUntilEndOfTurnEffect(mine[0], 1, 1));
                }),
            },
            activeZones: new[] { ZoneType.Battlefield }) { KeywordName = "Exalted" };
    }
}
