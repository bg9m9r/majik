using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #3998 / #4089 guard: a triggered or activated ability resolves even if its
/// source has left the battlefield (CR 113.7a, 603.6a). Card factories used to
/// stop such an ability when its permanent had gone ("if (card.Zone !=
/// ZoneType.Battlefield) return; // CR 603.6c"): Pia Nalaar killed by the
/// legend rule made no Thopter, and Gibbering Descent destroyed in response to
/// its upkeep trigger did nothing.
/// <para>Every check, in any form (<c>.Zone != ZoneType.Battlefield</c>,
/// <c>.Zone is not ZoneType.Battlefield</c>,
/// <c>!…Battlefield.Contains(x)</c>, <c>!…Battlefield.ContainsCard(x)</c>; the
/// stop on the same line or the next), of a factory's own permanent (a variable
/// it builds, or one named as an ability's <c>source:</c>) that stops the code
/// that follows is counted per file. Each file with such checks is listed in
/// <c>source-zone-checks.tsv</c> with the reason (the effect acts only on the
/// permanent itself; an "until this leaves" exile asks the shared
/// mechanism instead, #4120); the list is
/// shrink-only. A predicate (<c>return false</c>) is not counted. No such check
/// may cite CR 603.6c on its line or in the comment above it (603.6c is about
/// leaves-the-battlefield abilities).</para>
/// </summary>
[Trait("Category", "Guard")]
public class EntersEffectSourceGuardTests
{
    private static readonly string CardTypes =
        "(?:Creature|Land|Artifact|Enchantment|Planeswalker|Permanent|ArtifactCreature|Battle|Card|EnchantmentCreature|LandCreature|Vehicle|Equipment|Aura|Saga)";
    private static readonly Regex Declared = new(@"\bvar\s+(\w+)\s*=\s*new\s+" + CardTypes + @"\s*\(", RegexOptions.Compiled);
    private static readonly Regex Typed = new(@"\b(?:Creature|Land|Artifact|Enchantment|Permanent|Planeswalker|ICard)\s+(\w+)\s*=\s*new\s+\w+\s*\(", RegexOptions.Compiled);
    private static readonly Regex NamedSource = new(@"\bsource:\s*(\w+)\b", RegexOptions.Compiled);
    private static readonly Regex Stops = new(@"(?:return\s*;|continue\s*;|return\s+ValueTask\.CompletedTask\s*;)", RegexOptions.Compiled);

    private static Regex CheckOf(string v) => new(
        @"(?:\b" + v + @"\.Zone\s*(?:!=|is\s+not)\s*ZoneType\.Battlefield"
        + @"|!\s*[\w.?]+\.Battlefield\.(?:GetCards\(\)\.)?(?:Contains|ContainsCard)\(" + v + @"\))");

    [Fact]
    public void AnEffect_ChecksItsOwnPermanent_OnlyWhenItActsOnThatPermanent()
    {
        var counted = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var cited = new List<string>();
        foreach (var file in Directory.EnumerateFiles(FactoriesRoot(), "*.cs"))
        {
            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file);
            var lines = text.Split('\n');
            var sources = Declared.Matches(text).Concat(Typed.Matches(text)).Concat(NamedSource.Matches(text))
                .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            foreach (Match alias in Regex.Matches(text, @"\bPermanent\s+(\w+)\s*=\s*(\w+)\s*;"))
                if (sources.Contains(alias.Groups[2].Value)) sources.Add(alias.Groups[1].Value);
            if (Regex.IsMatch(text, @"\b_source\.Zone")) sources.Add("_source");
            var checks = sources.Select(CheckOf).ToList();
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i].Trim();
                if (code.StartsWith("//", StringComparison.Ordinal) || !checks.Any(c => c.IsMatch(code))) continue;
                var above = string.Join("\n", lines.Skip(Math.Max(0, i - 4)).Take(Math.Min(4, i)).Where(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
                if (code.Contains("603.6c", StringComparison.Ordinal) || above.Contains("603.6c", StringComparison.Ordinal)) cited.Add($"{name}:{i + 1}");
                // The stop may sit on the next line ("if (...)", then "{" and "return;").
                var next = string.Join(" ", lines.Skip(i + 1).Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal)).Take(2));
                var stopsNext = !code.Contains('{') && !code.Contains(';') && Regex.IsMatch(next, @"^(?:\{\s*)?" + Stops);
                if (!Stops.IsMatch(code) && !stopsNext) continue;
                counted[name] = counted.GetValueOrDefault(name) + 1;
            }
        }

        var listed = File.ReadAllLines(Path.Combine(TestsRoot(), "Abilities", "source-zone-checks.tsv")).Skip(1)
            .Where(l => l.Length > 0).Select(l => l.Split('\t'))
            .ToDictionary(c => c[0], c => (Count: int.Parse(c[1]), Why: c[2]), StringComparer.Ordinal);

        cited.Should().BeEmpty("an ability resolves without its source (CR 113.7a); CR 603.6c is about leaves-the-battlefield abilities");
        counted.Where(kv => kv.Value > (listed.TryGetValue(kv.Key, out var l) ? l.Count : 0)).Select(kv => kv.Key).Should().BeEmpty(
            "an effect resolves even if its permanent has left (CR 113.7a, 603.6a); list a check only for an effect that acts on the permanent itself");
        listed.Where(kv => kv.Value.Count > counted.GetValueOrDefault(kv.Key)).Select(kv => kv.Key).Should().BeEmpty(
            "a listed check is gone: lower its count (the list only shrinks)");
        listed.Values.Should().OnlyContain(v => v.Why.Length > 0 && v.Why != "?", "every listed check says why");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }

    private static string FactoriesRoot() => Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");

    private static string TestsRoot() => Path.Combine(RepoRoot(), "Majik.Core.Tests");
}
