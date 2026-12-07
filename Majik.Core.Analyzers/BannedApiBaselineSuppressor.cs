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
/// Applies the project's counted baseline (<see cref="Baseline"/>) to RS0030
/// (BannedApiAnalyzers), MJKB01 to MJKB06, MJKB08 and MJKB09. Two additional files in the project folder:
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
    public const string BaselineFile = Baseline.BaselineFile;
    public const string FunnelsFile = Baseline.FunnelsFile;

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

    // Only in a report build (BannedApiReport=true): elsewhere MJKB05 counts
    // for itself and reports nothing the baseline allows.
    private static readonly SuppressionDescriptor CountedBan = new(
        "MJKSUP06", CountedBanAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    private static readonly SuppressionDescriptor BlockingCall = new(
        "MJKSUP07", BlockingCallAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    private static readonly SuppressionDescriptor OnePlayerPick = new(
        "MJKSUP08", OnePlayerPickAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");
    // As MJKSUP06: only a report build gives it anything to suppress.
    private static readonly SuppressionDescriptor CardLambda = new(
        "MJKSUP09", CardLambdaAnalyzer.DiagnosticId, "Listed in BannedApiBaseline.tsv or BannedApiFunnels.tsv");

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions =>
        ImmutableArray.Create(
            BannedSymbol, ClassTest, RawSetter, CardKeyedTable, ServiceSubclass, CountedBan, BlockingCall,
            OnePlayerPick, CardLambda);

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        var baseline = Baseline.Read(context.Options, context.CancellationToken);
        if (baseline is null) return;

        var groups = context.ReportedDiagnostics.GroupBy(d => (
            Symbol: SymbolOf(d),
            File: baseline.RelativeTo(d.Location.SourceTree?.FilePath ?? string.Empty)));

        foreach (var group in groups)
        {
            var uses = group.ToList();
            if (!baseline.Allows(group.Key.Symbol, group.Key.File, uses.Count)) continue;

            foreach (var diagnostic in uses)
            {
                var descriptor = SupportedSuppressions.First(s => s.SuppressedDiagnosticId == diagnostic.Id);
                context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
            }
        }
    }

    /// <summary>The first quoted part of the message: RS0030, MJKB01 to MJKB06,
    /// MJKB08 and MJKB09 all name the banned symbol there.</summary>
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
}
