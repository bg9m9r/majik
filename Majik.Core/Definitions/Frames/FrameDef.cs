using Majik.Core.Layers;

namespace Majik.Core.Definitions;

/// <summary>
/// An ability of a definition card that the engine plays as an object of its own: an
/// activated ability, an as-enters choice, and later a trigger, a replacement. It extends
/// <see cref="AbilityDef"/>, the ability as the view holds it, so a definition card's
/// abilities are these records and need no translation. The behaviour is a member of the
/// record: it makes the runtime object the card carries. <see cref="DefinitionBuild.Build"/>
/// handles the layer engine's own kinds (<see cref="AbilityDef.Keyword"/> and
/// <see cref="AbilityDef.Static"/>) and gives every other ability to its frame, so a new
/// frame never edits it.
/// </summary>
public abstract record FrameDef : AbilityDef, IDefinitionData
{
    private protected FrameDef() { }

    // Where the reader found this frame. Only the objects it registers can account for those words.
    internal FaceParagraph? SourceParagraph { get; init; }

    /// <summary>Make the runtime ability on the card being built.</summary>
    internal abstract void Materialize(FrameBuildContext context);

    /// <summary>The links this ability reads (CR 607.2d).</summary>
    internal virtual IEnumerable<LinkDef> Reads => [];

    /// <summary>The choice this ability writes as the permanent enters (CR 614.12).</summary>
    internal virtual ChoiceSlot? Sets => null;
}

internal readonly record struct FaceParagraph(int Number, string Text);
