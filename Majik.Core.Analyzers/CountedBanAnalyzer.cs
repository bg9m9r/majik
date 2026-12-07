using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB05 — a use of a member banned in a <c>CountedBans.*.txt</c> list (#4512,
/// #4665): the ways to build a game outside GameBuilder and the hand-set card
/// zone. Same list format as BannedApiAnalyzers (<c>documentation id;message</c>).
/// <para>
/// The test projects start with tens of thousands of these uses. Reported one by
/// one and suppressed by <see cref="BannedApiBaselineSuppressor"/>, they made a
/// clean compile of <c>Majik.Core.Tests</c> about four times slower (#4671). So
/// this analyzer counts a file's uses against <see cref="Baseline"/> itself and
/// reports a file and symbol only when it is over its count: then every use of
/// that symbol in that file, as the suppressor would. In a report build
/// (<c>BannedApiReport=true</c>, for <c>scripts/banned-api-baseline.py</c>) it
/// reports every use and the suppressor marks the allowed ones, so the report
/// lists them all.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CountedBanAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB05";

    /// <summary>The ban lists this analyzer reads (not BannedApiAnalyzers, which
    /// reads <c>BannedSymbols*.txt</c>).</summary>
    public const string ListPrefix = "CountedBans.";

    private const string ReportProperty = "build_property.BannedApiReport";

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Use of a member banned with a counted baseline",
        messageFormat: "The symbol '{0}' is banned in this project: {1}",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var bans = Bans(start.Compilation, start.Options, start.CancellationToken);
            if (bans.Count == 0) return;

            var memberNames = new HashSet<string>(
                bans.Keys.Where(s => s is not IMethodSymbol { MethodKind: MethodKind.Constructor }).Select(s => s.Name));
            var report = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions
                .TryGetValue(ReportProperty, out var value)
                && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
            var baseline = report ? null : Baseline.Read(start.Options, start.CancellationToken);

            start.RegisterSemanticModelAction(c => Analyze(c, bans, memberNames, report, baseline));
        });
    }

    /// <summary>Each banned member (its original definition), with its baseline
    /// key and the message that says what to use.</summary>
    private static Dictionary<ISymbol, (string Key, string Message)> Bans(
        Compilation compilation, AnalyzerOptions options, System.Threading.CancellationToken cancellationToken)
    {
        var bans = new Dictionary<ISymbol, (string, string)>(SymbolEqualityComparer.Default);
        foreach (var file in options.AdditionalFiles)
        {
            var name = Path.GetFileName(file.Path);
            if (!name.StartsWith(ListPrefix, StringComparison.Ordinal) || !name.EndsWith(".txt", StringComparison.Ordinal))
                continue;

            foreach (var line in file.GetText(cancellationToken)?.Lines ?? Enumerable.Empty<Microsoft.CodeAnalysis.Text.TextLine>())
            {
                var text = line.ToString().Trim();
                if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal)) continue;

                var parts = text.Split(new[] { ';' }, 2);
                var message = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                foreach (var symbol in DocumentationCommentId.GetSymbolsForDeclarationId(parts[0].Trim(), compilation))
                {
                    bans[symbol.OriginalDefinition] = (KeyOf(symbol), message);
                }
            }
        }

        return bans;
    }

    /// <summary>The baseline key: the symbol as RS0030 names it, a constructor
    /// as <c>new Type</c>.</summary>
    public static string KeyOf(ISymbol symbol) =>
        BannedApiBaselineSuppressor.KeyOf(symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat));

    private static void Analyze(
        SemanticModelAnalysisContext context,
        Dictionary<ISymbol, (string Key, string Message)> bans,
        HashSet<string> memberNames,
        bool report,
        Baseline? baseline)
    {
        var model = context.SemanticModel;
        var token = context.CancellationToken;
        var uses = new List<(string Key, string Message, Location Location)>();

        foreach (var node in model.SyntaxTree.GetRoot(token).DescendantNodes())
        {
            var bound = node switch
            {
                BaseObjectCreationExpressionSyntax
                    or ConstructorInitializerSyntax
                    or PrimaryConstructorBaseTypeSyntax => model.GetSymbolInfo(node, token).Symbol,
                SimpleNameSyntax name when memberNames.Contains(name.Identifier.ValueText)
                    => model.GetSymbolInfo(name, token).Symbol,
                _ => null,
            };
            if (bound is null) continue;
            if (bound is IMethodSymbol { ReducedFrom: { } extension }) bound = extension;

            if (bans.TryGetValue(bound.OriginalDefinition, out var ban))
                uses.Add((ban.Key, ban.Message, node.GetLocation()));
        }

        if (uses.Count == 0) return;

        var file = baseline?.RelativeTo(model.SyntaxTree.FilePath);
        foreach (var group in uses.GroupBy(u => u.Key))
        {
            var count = group.Count();
            if (!report && baseline is not null && baseline.Allows(group.Key, file!, count)) continue;

            foreach (var use in group)
                context.ReportDiagnostic(Diagnostic.Create(Rule, use.Location, use.Key, use.Message));
        }
    }
}
