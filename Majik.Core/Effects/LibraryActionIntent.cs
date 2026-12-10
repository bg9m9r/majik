using Majik.Core.Players;

namespace Majik.Core.Effects;

public enum LibraryOperation { Scry, Surveil, Draw }

/// <summary>CR 614.1, 616.1, 701.22 and 701.25. The instruction before anyone
/// looks. Extra cards seen while surveilling do not change the instructed count.</summary>
public sealed record LibraryActionIntent(Player AffectedPlayer, LibraryOperation Operation, int Count, int ExtraSeen = 0)
    : IReplaceableEvent
{
    public string Outcome => $"{Operation} {Count}" + (ExtraSeen == 0 ? "" : $" (look at {Count + ExtraSeen})");
    public string CancelledOutcome => "Do nothing";
    public int Preference => Count + ExtraSeen;
}
