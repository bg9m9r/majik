using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 614.12 — "As this creature enters, choose another creature you control": a
/// replacement effect that has the permanent make a choice as it enters, which a later
/// ability of the same object reads (<see cref="LinkDef.Chosen"/>, CR 607.2d). "Another"
/// is the filter's other-than-source term. The type is the setter half of the pair rule; its
/// game (the decision, the slot written as the permanent enters) comes with the first card
/// that plays one, and until then <see cref="DefinitionBuild.Build"/> refuses a card that has
/// one.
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

    internal override void Materialize(FrameBuildContext context) =>
        throw new NotSupportedException(
            $"{context.Card.Name}: an as-enters choice has no game yet; the first card that plays one brings it.");
}
