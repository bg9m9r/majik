using System.Collections.Concurrent;
using System.Collections.Generic;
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
/// <c>Majik.Core</c> and what lies under them; code belongs to it when it stands in one of them (a <c>using</c> at the
/// top of a file, when the file declares one). No baseline: the count is zero. After the assembly split (step 8.11) the compiler holds this line and the rule goes.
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

            // Only a name some type of the namespace (or of a namespace under it, or nested in one of its types) has, or a
            // member of such a type has, is looked up in the semantic model: a member reached without naming its type
            // ("line.Parts" on a value an API returned, an extension method) refers to the reader all the same.
            var names = ImmutableHashSet.CreateBuilder<string>();
            foreach (var type in TypesOf(reader))
            {
                names.Add(type.Name);
                foreach (var member in type.GetMembers())
                    if (member.CanBeReferencedByName && !member.IsOverride && !ObjectMembers.Contains(member.Name)) names.Add(member.Name);
            }

            var gamePath = new ConcurrentDictionary<SyntaxTree, bool>();
            var lookup = names.ToImmutable();
            start.RegisterSyntaxNodeAction(c => AnalyzeName(c, lookup, gamePath), SyntaxKind.IdentifierName, SyntaxKind.GenericName);
            start.RegisterSyntaxNodeAction(c => AnalyzeUsing(c, reader, gamePath), SyntaxKind.UsingDirective);
        });
    }

    // What every type has (a record's members among them): looking these up would find System.Object's or the caller's own.
    private static readonly ImmutableHashSet<string> ObjectMembers =
        ImmutableHashSet.Create("ToString", "Equals", "GetHashCode", "GetType", "Deconstruct", "PrintMembers", "EqualityContract");

    private static IEnumerable<INamedTypeSymbol> TypesOf(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
            foreach (var t in WithNested(type)) yield return t;
        foreach (var inner in ns.GetNamespaceMembers())
            foreach (var t in TypesOf(inner)) yield return t;
    }

    private static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol type)
    {
        yield return type;
        foreach (var nested in type.GetTypeMembers())
            foreach (var t in WithNested(nested)) yield return t;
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

    private static void AnalyzeName(SyntaxNodeAnalysisContext context, ImmutableHashSet<string> names, ConcurrentDictionary<SyntaxTree, bool> gamePath)
    {
        var name = (SimpleNameSyntax)context.Node;
        if (!names.Contains(name.Identifier.ValueText)) return;

        // A <see cref> is documentation, not a dependency.
        if (name.IsPartOfStructuredTrivia() || !IsGamePath(name, gamePath)) return;

        var info = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        if (symbol is IMethodSymbol { ReducedFrom: { } reduced }) symbol = reduced;
        var type = symbol as INamedTypeSymbol ?? symbol?.ContainingType;
        if (type is null || !IsReaderType(type)) return;

        // "LineSplitter.Lines": the type's name is the reference, reported once; its member is not reported again.
        if (symbol is not INamedTypeSymbol && name.Parent is MemberAccessExpressionSyntax access && access.Name == name
            && context.SemanticModel.GetSymbolInfo(access.Expression, context.CancellationToken).Symbol is INamedTypeSymbol owner
            && IsReaderType(owner))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), symbol is INamedTypeSymbol ? type.Name : type.Name + "." + symbol!.Name));
    }

    private static void AnalyzeUsing(SyntaxNodeAnalysisContext context, INamespaceSymbol reader, ConcurrentDictionary<SyntaxTree, bool> gamePath)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        if (directive.Name is null || !IsGamePath(directive, gamePath)) return;

        // The namespace itself or one under it ("using static" and aliases of a type are reported by the name they hold).
        if (context.SemanticModel.GetSymbolInfo(directive.Name, context.CancellationToken).Symbol is INamespaceSymbol ns && IsUnder(ns, reader))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, directive.Name.GetLocation(), "using " + ns.ToDisplayString()));
        }
    }

    private static bool IsUnder(INamespaceSymbol ns, INamespaceSymbol reader)
    {
        for (var current = ns; current is not null; current = current.ContainingNamespace)
            if (SymbolEqualityComparer.Default.Equals(current, reader)) return true;
        return false;
    }

    private static bool IsReaderType(INamedTypeSymbol type)
    {
        var display = type.ContainingNamespace?.ToDisplayString();
        return display == Namespace
            || (display is not null && display.StartsWith(Namespace + ".", System.StringComparison.Ordinal));
    }

    /// <summary>Code inside a namespace declaration of the game path is game-path code, a nested declaration
    /// (<c>namespace Majik.Core { namespace Rules { ... } }</c>) by its full name; code outside every declaration (a
    /// <c>using</c> at the top) is when its file declares one.</summary>
    private static bool IsGamePath(SyntaxNode node, ConcurrentDictionary<SyntaxTree, bool> files)
    {
        var declaration = node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>();
        if (declaration is not null) return IsGamePath(declaration);
        return files.GetOrAdd(node.SyntaxTree, t => t.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<BaseNamespaceDeclarationSyntax>().Any(IsGamePath));
    }

    private static bool IsGamePath(BaseNamespaceDeclarationSyntax declaration)
    {
        var declared = string.Join(".", declaration.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(a => a.Name.ToString()));
        return GamePath.Any(p => declared == p || declared.StartsWith(p + ".", System.StringComparison.Ordinal));
    }
}
