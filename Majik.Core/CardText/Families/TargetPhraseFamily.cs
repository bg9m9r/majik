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
        Form = ProofForm.PerCardGames,
    };

    public TargetSpec? Read(Phrase phrase, IGrammar grammar)
    {
        var text = SliceInfo.Lower(phrase.Text);
        if (!text.StartsWith("target ", StringComparison.Ordinal) && !text.StartsWith("another target ", StringComparison.Ordinal)) return null;
        if (text.Contains(" gets ") || text.Contains(" gains ") || text.Contains('.') || text.Contains(',')) return null;
        // The engine's target reader reads words; the card's own mark is no word to it, so "target green creature blocking ~"
        // would offer every blocking green creature and "target ~ creature" (Assembly-Worker) every creature (CR 115.1).
        if (text.Contains(SelfReference.Mark, StringComparison.Ordinal)) return null;
        if (TargetCandidateService.UnreadRestriction(text) is not null) return null;
        return TargetSpec.Target(text);
    }

    public string Render(TargetSpec node, IRenderer renderer) => node.Description;
}
