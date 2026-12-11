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
