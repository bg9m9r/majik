using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #3998 guard: a triggered or activated ability resolves even if its source
/// has left the battlefield (CR 113.7a, 603.6a). Card factories used to stop
/// an enters ability whose permanent had gone ("if (card.Zone !=
/// ZoneType.Battlefield) return; // CR 603.6c"), so Pia Nalaar killed by the
/// legend rule made no Thopter. An enters effect may check its source only
/// when the effect acts on the source itself; those are listed here with the
/// reason, and the list is shrink-only. A source check citing CR 603.6c is
/// not allowed anywhere (603.6c is about leaves-the-battlefield abilities).
/// </summary>
public class EntersEffectSourceGuardTests
{
    private static readonly Regex EntersEffect = new(@"\b\w*[Ee]tb\w*Effect\s*=\s*(?:new Effect|Fx\.Inline)", RegexOptions.Compiled);
    private static readonly Regex SourceCheck = new(@"\b(?:card|source|self)\.Zone != ZoneType\.Battlefield\)", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> ActsOnTheSource = new(StringComparer.Ordinal)
    {
        ["EngineeredExplosivesFactory.cs"] = "puts charge counters on itself",
        ["SigilOfDistinctionFactory.cs"] = "puts charge counters on itself",
        ["SleepCursedFaerieFactory.cs"] = "taps itself and puts stun counters on itself",
    };

    [Fact]
    public void AnEntersEffect_ChecksItsSource_OnlyWhenItActsOnTheSource()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var cited = new List<string>();
        foreach (var file in Directory.EnumerateFiles(FactoriesRoot(), "*.cs"))
        {
            var name = Path.GetFileName(file);
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i].Trim();
                if (code.StartsWith("//", StringComparison.Ordinal)) continue;
                if (SourceCheck.IsMatch(code) && code.Contains("603.6c", StringComparison.Ordinal)) cited.Add($"{name}:{i + 1}");
                if (!EntersEffect.IsMatch(code)) continue;
                for (var j = i; j < Math.Min(i + 14, lines.Length); j++)
                {
                    var body = lines[j].Trim();
                    if (!body.StartsWith("//", StringComparison.Ordinal) && SourceCheck.IsMatch(body)) found.Add(name);
                }
            }
        }

        cited.Should().BeEmpty("an ability resolves without its source (CR 113.7a); CR 603.6c is about leaves-the-battlefield abilities");
        found.Except(ActsOnTheSource.Keys).Should().BeEmpty(
            "an enters effect resolves even if its permanent has left (CR 603.6a, 113.7a); list a check only for an effect that acts on the permanent itself");
        ActsOnTheSource.Keys.Except(found).Should().BeEmpty("a listed check is gone: remove its entry");
    }

    private static string FactoriesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found"), "Majik.Core", "CardData", "Factories");
    }
}
