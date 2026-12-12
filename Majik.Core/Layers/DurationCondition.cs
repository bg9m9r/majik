namespace Majik.Core.Layers;

/// <summary>Which object a term of a resolving effect's duration tracks (CR 611.2b).</summary>
public enum DurationObject { Source, Affected }

/// <summary>The live state a duration requires of its tracked object.</summary>
public enum DurationState
{
    OnBattlefield,
    Tapped,
    ControlledByYou,
    PowerAtMostOther,
}

public readonly record struct DurationCondition(DurationObject Object, DurationState State);

// CR 611.2b: the period that began with this activation or firing can end
// while it waits on the stack. A new period during its own resolution counts.
internal readonly record struct DurationHistory(bool Tapped, int Untaps, int ControlChanges)
{
    internal static DurationHistory? Of(object? source) => source is Cards.Permanent permanent
        ? new(permanent.IsTapped, permanent.LiveState.UntapCount, permanent.LiveState.ControlChangeCount)
        : null;

    internal bool Allows(DurationDef.Conditional duration, DurationHistory atResolution, DurationHistory now)
    {
        bool continuous = true;
        foreach (var term in duration.Conditions)
        {
            if (term.Object != DurationObject.Source) continue;
            switch (term.State)
            {
                case DurationState.Tapped:
                    if (!atResolution.Tapped || atResolution.Untaps != now.Untaps) return true;
                    continuous &= Tapped && Untaps == now.Untaps;
                    break;
                case DurationState.ControlledByYou:
                    if (atResolution.ControlChanges != now.ControlChanges) return true;
                    continuous &= ControlChanges == now.ControlChanges;
                    break;
            }
        }
        // The live terms must also hold when the service registers the effect.
        return continuous;
    }
}
