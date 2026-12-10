using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB12 — code of the game path that refers to <c>Majik.Core.CardText</c>, the one reader of printed text (line-shape
/// proof design, 6.1, step L7). A game is run from definitions built once per card and committed as data; no reader
/// of Oracle text runs on a live game's path. The game path is the namespaces <c>Game</c>, <c>Rules</c>, <c>Stack</c>,
/// <c>Zones</c>, <c>Effects</c>, <c>Combat</c>, <c>Layers</c>, <c>Targeting</c>, <c>Payments</c> and <c>StateMachine</c> of
/// <c>Majik.Core</c> and what lies under them; a file belongs to it when it declares one of them. No baseline: the count
/// is zero. After the assembly split (step 8.11) the compiler holds this line and the rule goes.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CardTextReferenceAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB12";

    /// <summary>The reader's namespace.</summary>
    public const string Namespace = "Majik.Core.CardText";

    /// <summary>The namespaces of the game path, each with what lies under it.</summary>
    public static readonly ImmutableArray<string> GamePath = ImmutableArray.Create(
        "Majik.Core.Game", "Majik.Core.Rules", "Majik.Core.Stack", "Majik.Core.Zones", "Majik.Core.Effects",
        "Majik.Core.Combat", "Majik.Core.Layers", "Majik.Core.Targeting", "Majik.Core.Payments", "Majik.Core.StateMachine");

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Game-path code refers to the card text reader",
        messageFormat: "'{0}' belongs to the reader of printed text (" + Namespace + ") and code of the game path may not refer to it: a game runs from the definitions the reader's output was committed as, never from Oracle text",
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
            if (!GuardLists.Has(start.Options, GuardLists.Engine)) return;

            var reader = Find(start.Compilation.GlobalNamespace);
            if (reader is null) return;

            // Only a name some type of the namespace has is looked up in the semantic model.
            var names = reader.GetTypeMembers().Select(t => t.Name).ToImmutableHashSet();

            start.RegisterSyntaxNodeAction(c => AnalyzeName(c, names), SyntaxKind.IdentifierName, SyntaxKind.GenericName);
            start.RegisterSyntaxNodeAction(c => AnalyzeUsing(c, reader), SyntaxKind.UsingDirective);
        });
    }

    private static INamespaceSymbol? Find(INamespaceSymbol root)
    {
        var current = root;
        foreach (var part in Namespace.Split('.'))
        {
            current = current.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
            if (current is null) return null;
        }

        return current;
    }

    private static void AnalyzeName(SyntaxNodeAnalysisContext context, ImmutableHashSet<string> names)
    {
        var name = (SimpleNameSyntax)context.Node;
        if (!names.Contains(name.Identifier.ValueText)) return;

        // A <see cref> is documentation, not a dependency.
        if (name.IsPartOfStructuredTrivia() || !IsGamePath(name)) return;

        if (context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is not INamedTypeSymbol type
            || !IsReaderType(type))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), type.Name));
    }

    private static void AnalyzeUsing(SyntaxNodeAnalysisContext context, INamespaceSymbol reader)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        if (directive.Name is null || !IsGamePath(directive)) return;

        var symbol = context.SemanticModel.GetSymbolInfo(directive.Name, context.CancellationToken).Symbol;
        if (symbol is INamespaceSymbol ns && SymbolEqualityComparer.Default.Equals(ns, reader))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, directive.Name.GetLocation(), "using " + Namespace));
        }
    }

    private static bool IsReaderType(INamedTypeSymbol type)
    {
        var display = type.ContainingNamespace?.ToDisplayString();
        return display == Namespace
            || (display is not null && display.StartsWith(Namespace + ".", System.StringComparison.Ordinal));
    }

    /// <summary>A file that declares a namespace of the game path is game-path code.</summary>
    private static bool IsGamePath(SyntaxNode node) =>
        node.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Any(n =>
            {
                var declared = n.Name.ToString();
                return GamePath.Any(p => declared == p || declared.StartsWith(p + ".", System.StringComparison.Ordinal));
            });
}
