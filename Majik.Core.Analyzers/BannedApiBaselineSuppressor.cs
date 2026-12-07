using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Majik.Core.Analyzers;

/// <summary>
/// Applies the project's counted baseline to RS0030 (BannedApiAnalyzers),
/// MJKB01 to MJKB04. Two additional files in the project folder:
/// <list type="bullet">
/// <item><c>BannedApiBaseline.tsv</c> (<c>symbol, file, count</c>): existing
/// debt. A file's uses of a symbol are silenced while there are no more of them
/// than the count; one more and every one of them is reported, so the build
/// fails and names the replacement. Counts only go down.</item>
/// <item><c>BannedApiFunnels.tsv</c> (<c>symbol, file, reason</c>): the funnels
/// and layered reads themselves, which must use the raw member. Not
/// counted.</item>
/// </list>
/// One data file per project instead of pragmas: no source file changes, a new
/// use in an already listed file still fails, and the debt can be added up.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BannedApiBaselineSuppressor : DiagnosticSuppressor
{
    public const string BaselineFile = "BannedApiBaseline.tsv";
    public const string FunnelsFile = "BannedApiFunnels.tsv";

    private static readonly SuppressionDescriptor BannedSymbol = new(
        "MJKSUP01", "RS0030", "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    private static readonly SuppressionDescriptor ClassTest = new(
        "MJKSUP02", ClassTypeTestAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    private static readonly SuppressionDescriptor RawSetter = new(
        "MJKSUP03", RawSetterAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    private static readonly SuppressionDescriptor CardKeyedTable = new(
        "MJKSUP04", CardKeyedTableAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    private static readonly SuppressionDescriptor ServiceSubclass = new(
        "MJKSUP05", ServiceSubclassAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions =>
        ImmutableArray.Create(BannedSymbol, ClassTest, RawSetter, CardKeyedTable, ServiceSubclass);

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        var baseline = new Dictionary<(string Symbol, string File), int>();
        var funnels = new HashSet<(string Symbol, string File)>();
        string? projectFolder = null;

        foreach (var file in context.Options.AdditionalFiles)
        {
            var name = Path.GetFileName(file.Path);
            if (name != BaselineFile && name != FunnelsFile) continue;
            projectFolder = Normalize(Path.GetDirectoryName(file.Path) ?? string.Empty);

            foreach (var line in file.GetText(context.CancellationToken)?.Lines ?? Enumerable.Empty<Microsoft.CodeAnalysis.Text.TextLine>())
            {
                var parts = line.ToString().Split('\t');
                if (parts.Length < 3 || parts[0].StartsWith("#", StringComparison.Ordinal)) continue;

                if (name == FunnelsFile) funnels.Add((parts[0], parts[1]));
                else if (int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                    baseline[(parts[0], parts[1])] = count;
            }
        }

        if (projectFolder is null) return;

        var groups = context.ReportedDiagnostics.GroupBy(d => (
            Symbol: SymbolOf(d),
            File: RelativeTo(projectFolder, d.Location.SourceTree?.FilePath ?? string.Empty)));

        foreach (var group in groups)
        {
            var uses = group.ToList();
            if (!funnels.Contains(group.Key)
                && !(baseline.TryGetValue(group.Key, out var allowed) && uses.Count <= allowed))
            {
                continue;
            }

            foreach (var diagnostic in uses)
            {
                var descriptor = SupportedSuppressions.First(s => s.SuppressedDiagnosticId == diagnostic.Id);
                context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
            }
        }
    }

    /// <summary>The first quoted part of the message: RS0030 and MJKB01 to
    /// MJKB04 all name the banned symbol there.</summary>
    private static string SymbolOf(Diagnostic diagnostic)
    {
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        var start = message.IndexOf('\'') + 1;
        var end = start > 0 ? message.IndexOf('\'', start) : -1;
        return KeyOf(end > start ? message.Substring(start, end - start) : message);
    }

    /// <summary>The baseline key of a symbol as a message names it. A
    /// constructor, which RS0030 names with its whole parameter list, is counted
    /// as <c>new Type</c>: one number per type, whatever the overload or its
    /// signature. <c>scripts/banned-api-baseline.py</c> does the same.</summary>
    public static string KeyOf(string symbol)
    {
        var constructor = Constructor.Match(symbol);
        return constructor.Success ? "new " + constructor.Groups[1].Value : symbol;
    }

    /// <summary><c>Type.Type(</c>: no other member may share its type's name.</summary>
    private static readonly Regex Constructor = new(@"^(\w+)\.\1\(", RegexOptions.CultureInvariant);

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');

    private static string RelativeTo(string projectFolder, string path)
    {
        var full = Normalize(path);
        return full.StartsWith(projectFolder + "/", StringComparison.OrdinalIgnoreCase)
            ? full.Substring(projectFolder.Length + 1)
            : full;
    }
}
