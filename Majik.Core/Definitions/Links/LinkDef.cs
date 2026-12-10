namespace Majik.Core.Definitions;

/// <summary>
/// CR 607.2d — a link between abilities of one object: a later ability reads
/// what an earlier one chose or did. A link is typed: the setter
/// (<see cref="AsEntersChoiceDef"/>) and the reader name the same
/// <see cref="ChoiceSlot"/>, and a face holds a reader only with its setter
/// (CR 607.1). The read goes through the source's last-known information
/// (CR 113.7a), so a source sacrificed as a cost still finds its choice. The other
/// kinds ("that much", "if you do", "the exiled card") come with the slice that
/// needs them.
/// </summary>
public abstract partial record LinkDef : IDefinitionData
{
    private protected LinkDef() { }

    /// <summary>The slot this link reads.</summary>
    internal abstract ChoiceSlot ReadsSlot { get; }

    /// <summary>What was chosen, or null when nothing was.</summary>
    internal abstract object? Read(EffectContext context);
}
