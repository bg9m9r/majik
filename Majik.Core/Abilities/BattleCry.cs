using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 702.91a — battle cry: "Whenever this creature attacks, each other
/// attacking creature gets +1/+0 until end of turn." The attacking creatures
/// are read from the game's combat as the trigger resolves (#4218,
/// <see cref="Majik.Core.Combat.CombatState"/>).
/// </summary>
public static class BattleCry
{
    /// <summary>Add the battle cry keyword and its trigger to <paramref name="card"/>.</summary>
    public static TriggeredAbility AddTo(Creature card, Player owner)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        card.AddAbility(new KeywordAbility("Battle cry", card, owner));
        var trigger = Build(card, owner);
        card.AddAbility(trigger);
        return trigger;
    }

    /// <summary>The battle cry trigger of <paramref name="card"/>.</summary>
    public static TriggeredAbility Build(Permanent card, Player owner)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        return new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[]
            {
                Effect.WithContext($"{card.Name}: Battle cry — each other attacking creature +1/+0 EOT", rc =>
                {
                    using var change = Majik.Core.Primitives.Fx.ChangeTogether(rc);
                    foreach (var attacker in Majik.Core.Combat.CombatStatus.AttackingCreatures(rc.You(card)))
                    {
                        // "each OTHER attacking creature" (CR 702.91a).
                        if (ReferenceEquals(attacker, card) || attacker.ActiveEffects is null) continue;
                        attacker.ActiveEffects.Register(PtEffects.PumpUntilEndOfTurn(attacker, 1, 0));
                    }
                }),
            },
            activeZones: new[] { ZoneType.Battlefield }) { KeywordName = "Battle cry" };
    }
}
