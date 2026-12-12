using Majik.Core.Targeting;
using Xunit;

namespace Majik.Core.Tests.Targeting;

public class TargetMatchingTests
{
    [Fact]
    public void OffersAgreeWithTheCompleteAssignmentsOfEveryThreeByThreePool()
    {
        // All 512 edge sets, including empty pools, unequal pools, and forced
        // reassignments through multiple positions. Use only six arrangements
        // as an independent oracle for mandatory and optional target changes.
        int[][] permutations = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        for (int mask = 0; mask < 512; mask++)
        {
            var rows = Enumerable.Range(0, 3).Select(i => Enumerable.Range(0, 3)
                .Where(j => (mask & (1 << (3 * i + j))) != 0).ToArray()).ToArray();
            var legal = permutations.Where(p => p.Select((target, i) => rows[i].Contains(target)).All(x => x)).ToArray();
            if (legal.Length == 0)
            {
                Assert.Null(TargetMatching.Create(rows, 3, held: null));
                continue;
            }

            foreach (var answer in legal)
            {
                CheckOffers(TargetMatching.Create(rows, 3, held: null)!);
                CheckOffers(TargetMatching.Create(rows, 3, held: legal[0])!);

                void CheckOffers(TargetMatching match)
                {
                    var completions = legal.AsEnumerable();
                    for (int i = 0; i < 3; i++)
                    {
                        match.FindOffers(i);
                        Assert.Equal(completions.Select(p => p[i]).Distinct().Order(), rows[i].Where(match.Available));
                        int pick = answer[i];
                        match.Take(i, pick);
                        completions = completions.Where(p => p[i] == pick).ToArray();
                    }
                }
            }
        }
    }
}
