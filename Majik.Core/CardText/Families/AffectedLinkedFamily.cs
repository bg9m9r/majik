using Majik.Core.CardData;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardText.Families;

/// <summary>The subject of an effect that reads a choice made by another ability of this object (CR 607.2d).</summary>
public sealed class AffectedLinkedFamily : INodeFamily<Affected.Linked>
{
    public string Id => "affected.linked";
    public NodeKind Kind => NodeKind.Filter;
    public Type NodeType => typeof(Affected.Linked);
    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 607.2d", "CR 400.7", "CR 113.7a"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new(Scenario.Replacement, "CR 614.1: the reference reads an earlier choice; reading it is not an event")],
    };

    public Affected.Linked? Read(Phrase phrase, IGrammar grammar) =>
        SliceInfo.Lower(phrase.Text) == "the chosen creature"
        && phrase.Card is { } card
        && PrintedLines.Of(card).Count(line => ReadSetter(line.Text, card) is not null) == 1
            ? new Affected.Linked(new LinkDef.Chosen(ChoiceSlot.Creature))
            : null;

    public string Render(Affected.Linked node, IRenderer renderer) =>
        node.Link is LinkDef.Chosen { Slot: ChoiceSlot.Creature }
            ? "the chosen creature"
            : throw new InvalidOperationException("Expected a linked creature choice.");

    // CR 614.12: the earlier line makes a choice as this object enters. It has no target.
    internal static AsEntersChoiceDef? ReadSetter(string text, CardEntity card) =>
        SelfReference.Normalise(text, card) == "As ~ enters, choose another creature you control."
            ? new(ChoiceSlot.Creature, ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl & ObjectFilter.Other,
                "Choose another creature you control.")
            : null;
}
