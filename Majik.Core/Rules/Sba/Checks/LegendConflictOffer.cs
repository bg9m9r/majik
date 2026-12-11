using Majik.Core.Cards;
using Majik.Core.Players.Agents;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>Rule 704.5j. The conflict graph for one controller at the beginning of the SBA pass.</summary>
public sealed class LegendConflictOffer
{
    public sealed record Pair(Permanent First, Permanent Second);

    private LegendConflictOffer(IReadOnlyList<Permanent> candidates, IReadOnlyList<Pair> pairs)
    {
        Candidates = candidates;
        Pairs = pairs;
    }

    public IReadOnlyList<Permanent> Candidates { get; }
    public IReadOnlyList<Pair> Pairs { get; }

    internal static LegendConflictOffer For(IEnumerable<Permanent> legends)
    {
        var ranked = LegendRuleCheck.RankToKeep(legends);
        var pairs = new List<Pair>();
        for (var i = 0; i < ranked.Count; i++)
            for (var j = i + 1; j < ranked.Count; j++)
                if (CardNames.Shared(ranked[i], ranked[j])) pairs.Add(new(ranked[i], ranked[j]));
        var affected = pairs.SelectMany(p => new[] { p.First, p.Second }).ToHashSet();
        return new(ranked.Where(affected.Contains).ToArray(), pairs);
    }

    internal ChoiceRequest Choice()
    {
        var allConflict = Pairs.Count == Candidates.Count * (Candidates.Count - 1) / 2;
        var question = allConflict ? LegendRuleCheck.Question(string.Join(" // ", CardNames.Of(Candidates[0])))
            : "Choose the legendary permanents to keep. Each other highlighted permanent must share a name with one you keep.";
        return new ChoiceRequest(allConflict ? ChoiceKind.PickOne : ChoiceKind.PickN, question,
            1, allConflict ? 1 : Candidates.Count, Candidates) { Legends = this };
    }

    internal bool Resolves(IReadOnlyList<object> answer)
    {
        var kept = answer.ToHashSet();
        if (Pairs.Any(p => kept.Contains(p.First) && kept.Contains(p.Second))) return false;
        return Candidates.All(c => kept.Contains(c) || ConflictsWith(c, kept));
    }

    public IReadOnlyList<object> RankedAnswer()
    {
        var kept = new HashSet<object>();
        foreach (var candidate in Candidates)
            if (!ConflictsWith(candidate, kept)) kept.Add(candidate);
        return Candidates.Where(kept.Contains).ToArray();
    }

    private bool ConflictsWith(Permanent candidate, HashSet<object> kept) => Pairs.Any(p =>
        (p.First == candidate && kept.Contains(p.Second)) || (p.Second == candidate && kept.Contains(p.First)));
}
