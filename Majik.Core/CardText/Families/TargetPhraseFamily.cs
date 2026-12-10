using Majik.Core.Targeting;

namespace Majik.Core.CardText.Families;

/// <summary>
/// "target creature", "another target creature you control", "target attacking Zombie": one requirement of an ability's
/// targets (CR 115.1, 601.2c, 602.2b). A target phrase is data the engine already reads (<see cref="TargetSpec.Target"/>); the
/// family takes a phrase only when that reading leaves no word of it unread, so a restriction the engine would not
/// apply is never read as if it were (<see cref="TargetCandidateService.UnreadRestriction"/>). The spec keeps the
/// phrase as printed, its first letter lower case.
/// </summary>
public sealed class TargetPhraseFamily : INodeFamily<TargetSpec>
{
    public string Id => "filter.target";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(TargetSpec);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 115.1", "CR 601.2c", "CR 602.2b", "CR 608.2b"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 115.1, 614.1: choosing a target is the controller's choice as the ability is put on the stack, not an event a replacement effect modifies")],
    };

    public TargetSpec? Read(Phrase phrase, IGrammar grammar)
    {
        var text = SliceInfo.Lower(phrase.Text);
        if (!text.StartsWith("target ", StringComparison.Ordinal) && !text.StartsWith("another target ", StringComparison.Ordinal)) return null;
        if (text.Contains(" gets ") || text.Contains(" gains ") || text.Contains('.') || text.Contains(',')) return null;
        // The engine's target reader reads words; the card's own mark is no word to it, so "target green creature blocking ~"
        // would offer every blocking green creature and "target ~ creature" (Assembly-Worker) every creature (CR 115.1).
        var references = phrase.Card is null ? text : SelfReference.Normalise(phrase.Text, phrase.Card);
        if (references.Contains(SelfReference.Mark, StringComparison.Ordinal)) return null;
        if (TargetCandidateService.UnreadRestriction(text) is not null) return null;
        if (StatusOfTheFirstOfAList(text)) return null;
        return TargetSpec.Target(text);
    }

    private static readonly string[] StatusWords = ["attacking", "blocking", "tapped", "untapped"];

    /// <summary>"target attacking Wolf or Werewolf" (Ulrich's Kindred): a status word on the first noun of a list. The printed words
    /// mean the status holds for each alternative, and the engine's reader applies it to the first alone (a Werewolf that is not
    /// attacking is offered), so the family does not take the phrase (CR 115.1, 506.4, 110.5).</summary>
    private static bool StatusOfTheFirstOfAList(string text)
    {
        var parts = text.Split(" or ", StringSplitOptions.None);
        if (parts.Length < 2) return false;
        var first = parts[0].Split(' ');
        var status = first.Where(w => StatusWords.Contains(w)).ToList();
        // "attacking or blocking creature" shares its noun: the first part has no noun of its own.
        if (status.Count == 0 || first[^1] == status[^1]) return false;
        return parts.Skip(1).Any(part => !status.All(part.Split(' ').Contains));
    }

    public string Render(TargetSpec node, IRenderer renderer)
    {
        if (node.Filter is not DescribedSelector filter || node.Min != 1 || node.Max != 1
            || node.Rules != TargetRules.FromPhrase(filter.Description) || node.Description != filter.Description)
            throw new InvalidOperationException("The target selector, cardinality, rules and prompt do not describe the same printed target.");
        return filter.Description;
    }
}
