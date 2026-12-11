using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Classes;

/// <summary>
/// The one way a Class's "{cost}: Level N" ability is built (CR 716.3, 716.4).
/// Every Class factory routes its level-ups through <see cref="Ability"/>, so the
/// sequential gate is not repeated per card (#5254): the ability can be activated
/// only as a sorcery (CR 716.3) and only while the Class is level N-1 (CR 716.4),
/// and the gate is checked again as it resolves.
/// </summary>
public static class ClassLevelUp
{
    /// <summary>
    /// "{cost}: Level <paramref name="targetLevel"/>". <paramref name="publishOnResolve"/>
    /// publishes <see cref="ClassLevelUpEvent"/> from the resolution (for a Class whose
    /// state has no <see cref="ClassState.OnLevelUp"/> hook); a Class that wires the
    /// hook leaves it false so the event is published once.
    /// </summary>
    public static ActivatedAbility Ability(
        Permanent card, Player owner, ClassState classState, int targetLevel,
        string cardName, bool publishOnResolve = false, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(classState);

        var step = new Step(targetLevel, $"{cardName}: level up to {targetLevel}", publishOnResolve);

        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(classState.CostFor(targetLevel)) },
            effects: new IEffect[] { step },
            sorcerySpeed: true,
            canActivateCheck: () => classState.CanLevelUpTo(targetLevel))
        { Label = label };
    }

    /// <summary>The resolution of "Level N": moves the Class up one level, if it is
    /// still the Class that was activated and is still at level N-1 (CR 716.4, 608.2b).</summary>
    private sealed class Step(int targetLevel, string description, bool publish) : IEffect
    {
        public string Description => description;

        public ValueTask ExecuteAsync(ResolutionContext rc)
        {
            if (rc.Source is not { } self || !rc.SourceIsStillThatPermanent(self)) return ValueTask.CompletedTask;
            if (self.ClassState is not { } state) return ValueTask.CompletedTask;
            var from = state.CurrentLevel;
            // CR 716.4 — LevelUpTo refuses anything but the next level.
            if (!state.LevelUpTo(targetLevel)) return ValueTask.CompletedTask;
            // The abilities of the new level are there now (CR 716.2a).
            self.ActiveEffects?.BumpGeneration();
            if (publish && state.OnLevelUp is null)
                ResolvingGame.EventBus(rc, null)?.Publish(new ClassLevelUpEvent(self, rc.You(self), from, targetLevel));
            return ValueTask.CompletedTask;
        }
    }
}
