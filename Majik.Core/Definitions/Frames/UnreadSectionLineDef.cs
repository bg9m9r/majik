using Majik.Core.Abilities;

namespace Majik.Core.Definitions;

/// <summary>A printed line of a Class or a Case that the grammar does not read, as the card carries it: it does
/// nothing, and it refuses the card.</summary>
internal sealed record UnreadSectionLine(string Text) : IAbility;

/// <summary>The definition of such a line, in the section it is printed in.</summary>
internal sealed record UnreadSectionLineDef(string Text) : FrameDef
{
    internal override void Materialize(FrameBuildContext context) => context.Add(new UnreadSectionLine(Text));
}
