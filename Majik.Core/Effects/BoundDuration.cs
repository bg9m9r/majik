using Majik.Core.Cards;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>CR 611.2b, 400.7: a condition refers to the objects as they existed
/// when the effect resolved and the player who controlled that resolution.</summary>
internal sealed class BoundDuration(
    DurationDef.Conditional definition, ICard? source, Permanent? affected, Player? you)
{
    private readonly TrackedObject? _source = TrackedObject.Of(source);
    private readonly TrackedObject? _affected = TrackedObject.Of(affected);

    public bool Ended { get; private set; }

    public bool ReadsPower { get; } = definition.Conditions.Any(t => t.State == DurationState.PowerAtMostOther);

    public void Observe() => Ended |= !Holds(checkPower: true);

    // CR 732.1: a rolled-back action never changed the condition.
    public void Resume() => Ended = false;

    public bool Holds(bool checkPower = false)
    {
        if (Ended) return false;
        for (var i = 0; i < definition.Conditions.Count; i++)
        {
            var term = definition.Conditions[i];
            var tracked = term.Object == DurationObject.Source ? _source : _affected;
            if (tracked?.Current is not { Zone: ZoneType.Battlefield } card) return false;
            if (term.State == DurationState.Tapped && card is not Permanent { IsTapped: true }) return false;
            if (term.State == DurationState.ControlledByYou && (you is null || card.Controller != you)) return false;
            if (checkPower && term.State == DurationState.PowerAtMostOther)
            {
                // CR 208.3: a noncreature permanent has no power to compare.
                var other = term.Object == DurationObject.Source ? _affected : _source;
                if (card is not Permanent left || other?.Current is not Permanent { Zone: ZoneType.Battlefield } right
                    || !left.IsEffectivelyCreature() || !right.IsEffectivelyCreature()
                    || left.GetEffectivePower() > right.GetEffectivePower()) return false;
            }
        }
        return true;
    }
}
