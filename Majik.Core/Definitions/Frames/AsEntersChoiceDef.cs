using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 614.12 — "As this creature enters, choose another creature you control": a
/// replacement effect that has the permanent make a choice as it enters, which a later
/// ability of the same object reads (<see cref="LinkDef.Chosen"/>, CR 607.2d). "Another"
/// is the filter's other-than-source term. It is the setter half of the pair rule. The
/// replacement it makes (<see cref="AsEntersChoiceReplacement"/>) asks the controller through the
/// existing pick-one decision, and only a choice of a creature is built yet.
/// </summary>
public sealed record AsEntersChoiceDef : FrameDef
{
    public AsEntersChoiceDef(ChoiceSlot slot, ObjectFilter among, string prompt)
    {
        ArgumentNullException.ThrowIfNull(among);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        Slot = slot;
        Among = among;
        Prompt = prompt;
    }

    public ChoiceSlot Slot { get; }

    public ObjectFilter Among { get; }

    public string Prompt { get; }

    internal override ChoiceSlot? Sets => Slot;

    internal override void Materialize(FrameBuildContext context)
    {
        // Fail closed: only a choice of a creature is built; the other slots offer other
        // candidates (types, names, colours) and come with the first card that needs one.
        if (Slot != ChoiceSlot.Creature)
            throw new NotSupportedException($"{context.Card.Name}: an as-enters choice of {Slot} is not built yet.");
        context.Build.Services.Replacements.Register(
            new AsEntersChoiceReplacement((Cards.Card)context.Card, this, context.Build.Services.Zones));
    }
}
