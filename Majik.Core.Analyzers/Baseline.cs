using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Core.Analyzers;

/// <summary>
/// A project's <c>BannedApiBaseline.tsv</c> (<c>symbol, file, count</c>) and
/// <c>BannedApiFunnels.tsv</c> (<c>symbol, file, reason</c>), read the same way
/// by <see cref="BannedApiBaselineSuppressor"/>, <see cref="CountedBanAnalyzer"/>
/// and <see cref="CardLambdaAnalyzer"/>.
/// </summary>
internal sealed class Baseline
{
    public const string BaselineFile = "BannedApiBaseline.tsv";
    public const string FunnelsFile = "BannedApiFunnels.tsv";
    private const string ReportProperty = "build_property.BannedApiReport";

    private readonly Dictionary<(string Symbol, string File), int> counts;
    private readonly HashSet<(string Symbol, string File)> funnels;
    private readonly string projectFolder;

    private Baseline(
        Dictionary<(string, string), int> counts, HashSet<(string, string)> funnels, string projectFolder)
    {
        this.counts = counts;
        this.funnels = funnels;
        this.projectFolder = projectFolder;
    }

    /// <summary>A report build (<c>BannedApiReport=true</c>): the analyzers
    /// that count for themselves report every use, for the suppressor to
    /// mark.</summary>
    public static bool IsReportBuild(AnalyzerOptions options) =>
        options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(ReportProperty, out var value)
        && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The project's baseline, or null when it has neither file.</summary>
    public static Baseline? Read(AnalyzerOptions options, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<(string, string), int>();
        var funnels = new HashSet<(string, string)>();
        string? projectFolder = null;

        foreach (var file in options.AdditionalFiles)
        {
            var name = Path.GetFileName(file.Path);
            if (name != BaselineFile && name != FunnelsFile) continue;
            projectFolder = Normalize(Path.GetDirectoryName(file.Path) ?? string.Empty);

            foreach (var line in file.GetText(cancellationToken)?.Lines ?? Enumerable.Empty<TextLine>())
            {
                var parts = line.ToString().Split('\t');
                if (parts.Length < 3 || parts[0].StartsWith("#", StringComparison.Ordinal)) continue;

                if (name == FunnelsFile) funnels.Add((parts[0], parts[1]));
                else if (int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                    counts[(parts[0], parts[1])] = count;
            }
        }

        return projectFolder is null ? null : new Baseline(counts, funnels, projectFolder);
    }

    /// <summary>A file may use a symbol this often: it is a funnel for it, or
    /// its count is at least <paramref name="uses"/>.</summary>
    public bool Allows(string symbol, string file, int uses) =>
        funnels.Contains((symbol, file))
        || (counts.TryGetValue((symbol, file), out var allowed) && uses <= allowed);

    /// <summary>A source path as the rows name it: relative to the project
    /// folder, with forward slashes.</summary>
    public string RelativeTo(string path)
    {
        var full = Normalize(path);
        return full.StartsWith(projectFolder + "/", StringComparison.OrdinalIgnoreCase)
            ? full.Substring(projectFolder.Length + 1)
            : full;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
}
