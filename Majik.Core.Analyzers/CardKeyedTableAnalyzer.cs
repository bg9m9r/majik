using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB03 — a <c>ConditionalWeakTable</c> keyed by a card (<c>Card</c>,
/// <c>ICard</c> or any card class). The table is keyed by the C# object, and
/// one C# object is every incarnation of the card, so what it holds survives
/// each zone change (CR 400.7) and a simulated copy does not have it. Per-object
/// state belongs to the object; a link to another object is an
/// <c>ObjectRef</c>. Counted in the same baseline as RS0030
/// (structural review, umbrella <c>docs/superpowers/specs/2026-12-07-engine-structural-review.md</c>,
/// section 2.4; <c>Majik-Gaming-LLC/majik#4574</c>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CardKeyedTableAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB03";

    /// <summary>The baseline key: the quoted part of the message.</summary>
    public const string Symbol = "ConditionalWeakTable keyed by a card";

    /// <summary>The table type, by metadata name.</summary>
    public const string Table = "System.Runtime.CompilerServices.ConditionalWeakTable`2";

    /// <summary>The card types a key is checked against, by metadata name: the
    /// key is one of them, derives from one or implements one.</summary>
    public static readonly ImmutableArray<string> CardTypes =
        ImmutableArray.Create("Majik.Core.Cards.Card", "Majik.Core.Cards.ICard");

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Side table keyed by a card",
        messageFormat: "The symbol '" + Symbol + "' is banned in this project: {0} keeps its value across zone changes, but a card that changes zones is a new object (CR 400.7). Keep per-object state on the object; hold another object as an ObjectRef (Card.Ref, Game.TryGet).",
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

            var table = start.Compilation.GetTypeByMetadataName(Table);
            var card = start.Compilation.GetTypeByMetadataName(CardTypes[0]);
            var icard = start.Compilation.GetTypeByMetadataName(CardTypes[1]);
            if (table is null || (card is null && icard is null)) return;

            start.RegisterSymbolAction(
                c => Analyze(c, table, card, icard),
                SymbolKind.Field,
                SymbolKind.Property);
        });
    }

    private static void Analyze(
        SymbolAnalysisContext context, INamedTypeSymbol table, INamedTypeSymbol? card, INamedTypeSymbol? icard)
    {
        // An auto-property's backing field is reported as the property.
        if (context.Symbol.IsImplicitlyDeclared) return;

        var type = context.Symbol switch
        {
            IFieldSymbol f => f.Type,
            IPropertySymbol p => p.Type,
            _ => null,
        };

        if (type is not INamedTypeSymbol { TypeArguments.Length: 2 } named
            || !SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, table)
            || !IsCard(named.TypeArguments[0], card, icard))
        {
            return;
        }

        foreach (var location in context.Symbol.Locations)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, context.Symbol.Name));
        }
    }

    private static bool IsCard(ITypeSymbol key, INamedTypeSymbol? card, INamedTypeSymbol? icard)
    {
        for (ITypeSymbol? t = key; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t, card) || SymbolEqualityComparer.Default.Equals(t, icard))
                return true;
        }

        return icard is not null && key.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, icard));
    }
}
