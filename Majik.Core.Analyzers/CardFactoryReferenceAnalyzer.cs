using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB10 — engine code that names a card's factory, or any other type of the
/// card factories' namespace. The engine finds a card through the name registry
/// (<c>NamedCardFactory</c>) and reads what a card does from the card's data; a
/// helper two cards share lives in the engine, where its second user is. Code
/// inside the namespace may name the engine and other cards freely. No baseline:
/// the count is zero (structural step 8.10, umbrella
/// <c>docs/superpowers/plans/2026-12-07-structural-step-8-decisions-and-split.md</c>;
/// <c>bg9m9r/majik#4619</c>). Step 8.11 turns this into the compiler's rule by
/// putting the cards in their own assembly.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CardFactoryReferenceAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB10";

    /// <summary>The card factories' namespace: every file under
    /// <c>Majik.Core/CardData/Factories</c> declares it and no other file does
    /// (<c>CardFactoryBoundaryTests</c>).</summary>
    public const string Namespace = "Majik.Core.CardData.Factories";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Engine code names a card factory",
        messageFormat: "'{0}' belongs to the card factories (" + Namespace + ") and engine code may not name it: build a card by name through NamedCardFactory, read what it does from the card's data, or move a helper that two cards share into the engine",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        // The generated half of the name registry is the one place that lists
        // every factory; generated code is not analyzed.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GuardLists.Has(start.Options, GuardLists.Engine)) return;

            var factories = Find(start.Compilation.GlobalNamespace);
            if (factories is null) return;

            // Only a name some factory type has is looked up in the semantic
            // model, so the rule costs nothing on the rest of the engine.
            var names = factories.GetTypeMembers().Select(t => t.Name).ToImmutableHashSet();

            start.RegisterSyntaxNodeAction(
                c => AnalyzeName(c, names), SyntaxKind.IdentifierName, SyntaxKind.GenericName);
            start.RegisterSyntaxNodeAction(c => AnalyzeUsing(c, factories), SyntaxKind.UsingDirective);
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
        if (name.IsPartOfStructuredTrivia() || IsCardCode(name)) return;

        // Every use of a type names it: a member access, `new`, `typeof`, a
        // declaration, a type argument, an alias. A member that only shares a
        // factory type's name is not one.
        if (context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is not INamedTypeSymbol type
            || !IsFactoryType(type))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), type.Name));
    }

    private static void AnalyzeUsing(SyntaxNodeAnalysisContext context, INamespaceSymbol factories)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        if (directive.Name is null) return;

        // A global using reaches every file of the project: one declared in
        // card code would hand the engine a factory under another name, where
        // the use is not reported (the alias is not a factory type's name).
        var cardCode = IsCardCode(directive);
        var global = directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword);
        if (cardCode && !global) return;

        var symbol = context.SemanticModel.GetSymbolInfo(directive.Name, context.CancellationToken).Symbol;
        if (symbol is INamespaceSymbol ns && SymbolEqualityComparer.Default.Equals(ns, factories))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, directive.Name.GetLocation(), "using " + Namespace));
        }
        else if (cardCode && symbol is INamedTypeSymbol type && IsFactoryType(type))
        {
            // Outside card code the name itself is reported (AnalyzeName).
            context.ReportDiagnostic(Diagnostic.Create(Rule, directive.Name.GetLocation(), "global using " + type.Name));
        }
    }

    private static bool IsFactoryType(INamedTypeSymbol type)
    {
        var display = type.ContainingNamespace?.ToDisplayString();
        return display == Namespace
            || (display is not null && display.StartsWith(Namespace + ".", System.StringComparison.Ordinal));
    }

    /// <summary>A file that declares the factories' namespace is card code.</summary>
    private static bool IsCardCode(SyntaxNode node) =>
        node.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Any(n => n.Name.ToString() == Namespace || n.Name.ToString().StartsWith(Namespace + ".", System.StringComparison.Ordinal));
}
