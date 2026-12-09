using Majik.TestSupport;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #3929 — the source shapes that go around the zone funnel
/// (<see cref="Majik.Core.Zones.Zone"/>), counted per file in
/// <c>Majik.Core</c> against the checked-in, shrink-only list
/// <c>Zones/zone-funnel-sites.tsv</c>. A new site fails; a listed file whose
/// count drops must lower its entry, so the list cannot go stale.
/// <list type="bullet">
///   <item><c>set-before-add</c> / <c>set-after-add</c>: a card's zone set by
///   hand next to its add to a graveyard, exile, battlefield or library. The funnel
///   makes both harmless (the set is not a zone change), but they are dead
///   code that reads as if it moved the card: write the add alone. The
///   existing ones go in one mechanical sweep.</item>
///   <item><c>set-unpaired</c>: a card's zone set to a graveyard, exile,
///   battlefield or library with no add of that card next to it. In a live game that set
///   is not a zone change, so a card in no list keeps its old zone: it must be
///   a zone-service move or commit (the face-down stash and flip were two,
///   CR 708.8). Listed are sets through another name for an added card and
///   branches that run with no zone service, where the set still applies.</item>
///   <item><c>hand-add</c>: a direct add to a hand, not yet funnelled
///   (#3932). Library adds are funnelled (#3933): the <c>library-add</c>
///   entries are gone and none may come back as a set beside the add.</item>
/// </list>
/// Only the zone service may mark a card as being committed
/// (<c>BeginCommit</c>): anywhere else it would hide a move.
/// Regenerate the list with <c>MAJIK_UPDATE_ZONE_FUNNEL_SITES=1</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ZoneFunnelScanTests
{
    private static readonly string[] Funnelled = { "Graveyard", "Exile", "Battlefield", "Library" };

    private static readonly Regex Add = new(
        @"(?:\.(?<zone>Graveyard|Exile|Battlefield|Hand|Library)|GetZone\(ZoneType\.(?<zone>Graveyard|Exile|Battlefield|Hand|Library)\))\s*\.\s*(?:AddCard\((?<card>[\w.]+)\)|InsertCardAt\([^,]+,\s*(?<card>[\w.]+)\))");

    private static readonly Regex FunnelledSet = new(@"\bSetZone\(ZoneType\.(?:Graveyard|Exile|Battlefield|Library)\)");

    [Fact]
    public void NoNewSiteGoesAroundTheZoneFunnel()
    {
        var found = Scan();
        var listPath = Path.Combine(TestsRoot(), "Zones", "zone-funnel-sites.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_ZONE_FUNNEL_SITES") == "1")
        {
            File.WriteAllLines(listPath, new[] { "# kind\tfile\tcount (#3929; shrink-only; MAJIK_UPDATE_ZONE_FUNNEL_SITES=1)" }
                .Concat(found.OrderBy(kv => kv.Key.Kind, StringComparer.Ordinal).ThenBy(kv => kv.Key.File, StringComparer.Ordinal)
                    .Select(kv => $"{kv.Key.Kind}\t{kv.Key.File}\t{kv.Value}")));
        }

        var listed = File.ReadAllLines(listPath)
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .ToDictionary(f => (Kind: f[0], File: f[1]), f => int.Parse(f[2]));

        var unlisted = found.Where(kv => kv.Value > listed.GetValueOrDefault(kv.Key))
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({kv.Value})").ToList();
        unlisted.Should().BeEmpty(
            "a move goes through the zone funnel: add the card to its new zone and set no zone by hand; " +
            "hand adds are funnelled next (#3932)");
        var stale = listed.Where(kv => found.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({found.GetValueOrDefault(kv.Key)} of {kv.Value})").ToList();
        stale.Should().BeEmpty($"a listed site is gone: lower or remove its entry; {GeneratedTables.HowToRegenerate("zones")}");

        // #4039 — every remaining unpaired set has its verdict: each runs only
        // with no zone service (a shape test's game), where the zone service's
        // move it falls back from is the live one.
        var unpaired = listed.Keys.Where(k => k.Kind == "set-unpaired").Select(k => k.File).ToList();
        unpaired.Where(f => !UnpairedOnlyWithoutAZoneService.ContainsKey(f)).Should().BeEmpty(
            "a set-unpaired site is live: route it through the zone service, or say why it runs only with none");
        UnpairedOnlyWithoutAZoneService.Keys.Where(f => !unpaired.Contains(f)).Should().BeEmpty(
            "a justified site is gone: remove its verdict");
    }

    /// <summary>#4039 — the set-unpaired sites, each the fallback branch of a
    /// zone-service move (<c>if (zones != null) … else …</c>).</summary>
    private static readonly Dictionary<string, string> UnpairedOnlyWithoutAZoneService = new(StringComparer.Ordinal)
    {
        ["CardData/OracleActivatedAbilityBinder.cs"] = "end-step token sacrifice; live: ZoneService.MoveCard",
        ["Rules/Sba/Checks/AttachmentLegalityCheck.cs"] = "CR 704.5m; live: SbaContext.ZoneService.MoveCardTo",
        ["Rules/Sba/Checks/BattleDestroyedCheck.cs"] = "CR 704.5v; live: SbaContext.ZoneService.MoveCardTo",
        ["Rules/Sba/Checks/CreatureDeathCheck.cs"] = "CR 704.5f-h; live: SbaContext.ZoneService.MoveCardTo",
        ["Rules/Sba/Checks/LegendRuleCheck.cs"] = "CR 704.5j; live: SbaContext.ZoneService.MoveCardTo",
        ["Rules/Sba/Checks/PlaneswalkerDeathCheck.cs"] = "CR 704.5i; live: SbaContext.ZoneService.MoveCardTo",
        ["Rules/Sba/Checks/SagaSacrificedCheck.cs"] = "CR 714.4; live: SbaContext.ZoneService.MoveCardTo",
    };

    [Fact]
    public void OnlyTheZoneServiceMarksACardAsCommitted()
    {
        var root = CoreRoot();
        var offenders = SourceFiles(root)
            .Where(rel => rel is not "Services/ZoneService.cs" and not "Cards/Card.cs")
            .Where(rel => File.ReadAllText(Path.Combine(root, rel)).Contains("BeginCommit(", StringComparison.Ordinal))
            .ToList();
        offenders.Should().BeEmpty("a card marked as committed changes zone with no announcement (#3929)");
    }

    /// <summary>
    /// A direct battlefield put now gets its enters-the-battlefield
    /// replacements (CR 614.1c: Thalia, Heretic Cathar, a tapped dual), so a
    /// "put it onto the battlefield tapped" written as a tap after the add can
    /// meet a permanent that is already tapped (<see cref="Majik.Core.Cards.Permanent.Tap()"/>
    /// throws then). Every such tap checks first.
    /// </summary>
    [Fact]
    public void ATapRightAfterADirectBattlefieldPut_ChecksTheCardIsUntapped()
    {
        var root = CoreRoot();
        var battlefieldAdd = new Regex(@"(\.Battlefield\b|GetZone\(ZoneType\.Battlefield\))\s*\.\s*(AddCard|InsertCardAt)\(");
        var bareTap = new Regex(@"^\s*(?:if \(\w+ is Permanent (\w+)\) )?(\w+)\.Tap\(\);");
        var offenders = new List<string>();
        foreach (var rel in SourceFiles(root))
        {
            var lines = File.ReadAllLines(Path.Combine(root, rel));
            for (var i = 0; i < lines.Length; i++)
            {
                if (!battlefieldAdd.IsMatch(lines[i])) continue;
                for (var j = i + 1; j < Math.Min(lines.Length, i + 7); j++)
                {
                    if (bareTap.IsMatch(lines[j]) && !lines[j - 1].Contains("IsTapped", StringComparison.Ordinal))
                        offenders.Add($"{rel}:{j + 1}");
                }
            }
        }
        offenders.Should().BeEmpty("guard the tap: if (!perm.IsTapped) perm.Tap() (#3929)");
    }

    private static Dictionary<(string Kind, string File), int> Scan()
    {
        var root = CoreRoot();
        var found = new Dictionary<(string Kind, string File), int>();
        void Count(string kind, string rel) => found[(kind, rel)] = found.GetValueOrDefault((kind, rel)) + 1;

        foreach (var rel in SourceFiles(root))
        {
            if (rel is "Zones/Zone.cs" or "Zones/ZoneManager.cs" or "Services/ZoneService.cs") continue;
            var lines = File.ReadAllLines(Path.Combine(root, rel));
            var paired = new HashSet<int>();
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in Add.Matches(lines[i]))
                {
                    var zone = m.Groups["zone"].Value;
                    var card = m.Groups["card"].Value;
                    if (!Funnelled.Contains(zone))
                    {
                        Count("hand-add", rel);
                        continue;
                    }
                    var set = new Regex(@"(?<![\w.])" + Regex.Escape(card) + @"\s*\.\s*SetZone\(ZoneType\." + zone + @"\)");
                    for (var j = Math.Max(0, i - 3); j <= Math.Min(lines.Length - 1, i + 3); j++)
                    {
                        if (j == i || !set.IsMatch(lines[j])) continue;
                        paired.Add(j);
                        Count(j < i ? "set-before-add" : "set-after-add", rel);
                    }
                }
            }
            for (var i = 0; i < lines.Length; i++)
            {
                if (paired.Contains(i) || lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (FunnelledSet.IsMatch(lines[i])) Count("set-unpaired", rel);
            }
        }
        return found;
    }

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith("bin/", StringComparison.Ordinal) && !rel.StartsWith("obj/", StringComparison.Ordinal))
            .OrderBy(rel => rel, StringComparer.Ordinal);

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests project root.");
    }

    private static string CoreRoot() => Path.Combine(Directory.GetParent(TestsRoot())!.FullName, "Majik.Core");
}
