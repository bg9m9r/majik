namespace Majik.Core.Definitions;

/// <summary>When an activated ability may be activated: any time its controller has
/// priority (CR 602.5a), or only as a sorcery (CR 602.5d). Further restrictions ("only once
/// each turn") are added when a slice needs them.</summary>
public sealed record TimingDef : IDefinitionData
{
    private TimingDef(bool sorcerySpeed) => SorcerySpeed = sorcerySpeed;

    public bool SorcerySpeed { get; }

    public static TimingDef AnyTime { get; } = new(false);

    public static TimingDef Sorcery { get; } = new(true);
}
