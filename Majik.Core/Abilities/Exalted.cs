using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 702.83a — exalted: "Whenever a creature you control attacks alone, that
/// creature gets +1/+1 until end of turn." Each instance triggers separately
/// (CR 702.83b). The one builder for every exalted source: Noble Hierarch,
/// Ignoble Hierarch, Sublime Archangel (its own and the granted instances),
/// Ardent Plea, Cathedral of War and any card the keyword binder wires
/// (#4218).
///
/// <para>"Attacks alone" (CR 506.5) is decided when attackers are declared:
/// the trigger fires only when exactly one creature of its controller was
/// declared as an attacker, so with two declared there is no trigger at all,
/// even if one of them leaves combat before the trigger resolves. The lone
/// attacker is captured as the trigger fires and gets the bonus at resolution
/// if it is still on the battlefield.</para>
/// </summary>
public static class Exalted
{
    /// <summary>The exalted trigger of <paramref name="source"/> (any permanent:
    /// Cathedral of War is a land). <paramref name="attackingCreatures"/> reads
    /// the creatures declared as attackers; it defaults to the game's combat
    /// (<see cref="Majik.Core.Combat.CombatState"/>).</summary>
    public static TriggeredAbility Build(
        Permanent source,
        Player controller,
        Func<IReadOnlyList<Permanent>>? attackingCreatures = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controller);
        attackingCreatures ??= Majik.Core.Combat.CombatStatus.AttackingCreaturesOf(controller);

        // Exalted triggers once per declaration (CR 508.1m), and the trigger
        // resolves before attackers can be declared again, so one captured
        // creature per instance is enough.
        Permanent? alone = null;
        var condition = new EventTriggerCondition<CreatureAttacksEvent>((e, _) =>
        {
            if (AttacksAlone(e.Attacker, source.Controller ?? controller, attackingCreatures()) is not { } lone)
                return false;
            alone = lone;
            return true;
        });

        return new TriggeredAbility(
            source: source,
            controller: controller,
            condition: condition,
            effects: new IEffect[]
            {
                new Effect($"{source.Name}: Exalted — a creature attacking alone gets +1/+1 EOT", () =>
                {
                    var lone = alone;
                    alone = null;
                    if (lone is null || lone.Zone != ZoneType.Battlefield || lone.ActiveEffects is null) return;
                    lone.ActiveEffects.Register(new PumpUntilEndOfTurnEffect(lone, 1, 1));
                }),
            },
            activeZones: new[] { ZoneType.Battlefield }) { KeywordName = "Exalted" };
    }

    /// <summary>The creature that attacks alone (CR 506.5) when
    /// <paramref name="attacker"/> is declared: it, if it is
    /// <paramref name="controller"/>'s and the only creature of theirs among
    /// <paramref name="declared"/>; otherwise null.</summary>
    internal static Permanent? AttacksAlone(Permanent attacker, Player controller, IReadOnlyList<Permanent>? declared)
    {
        // Every declared attacker is a creature (CR 508.1a), whatever object
        // class it is: a crewed Vehicle, an animated land.
        if (!ReferenceEquals(attacker.Controller, controller)) return null;
        var mine = (declared ?? Array.Empty<Permanent>())
            .Where(c => c is not null && ReferenceEquals(c.Controller, controller))
            .Distinct()
            .ToList();
        return mine.Count == 1 && ReferenceEquals(mine[0], attacker) ? attacker : null;
    }
}
