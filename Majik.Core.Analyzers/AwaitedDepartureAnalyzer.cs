using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// #5516: a permanent leaves the battlefield by the awaited move, which makes the immediate
/// returns it causes (CR 610.3) before the next instruction. There is no baseline: every
/// production site was converted. <see cref="Settled"/> names the places that may move a
/// permanent synchronously, because their caller settles the returns before anything else.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AwaitedDepartureAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "MJKB14";
    private const string ZoneService = "Majik.Core.Services.ZoneService";
    private const string ZoneManager = "Majik.Core.Zones.ZoneManager";
    private const string Fx = "Majik.Core.Primitives.Fx";
    private const string Binder = "Majik.Core.CardData.OracleSpellBinder";
    private const string CostHelper = "Majik.Core.Costs.SacrificeCostHelper";

    private static readonly DiagnosticDescriptor Rule = new(Id, "Synchronous departure from the battlefield",
        "'{0}' can take a permanent off the battlefield without the returns it causes; use the awaited form (CR 610.3)",
        "ApiDesign", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly ImmutableHashSet<string> Settled = ImmutableHashSet.Create(StringComparer.Ordinal,
        // CR 800.4a: the game's check of its state settles the returns after a player has left.
        "Majik.Core.Game.Game.LeaveWithEverything",
        // CR 800.4c: a control effect ends; the next check of the game's state settles.
        "Majik.Core.Effects.ControlGrant.Settle",
        // The card of a spell, which leaves the stack.
        "Majik.Core.Spells.SpellStackExit.Leave",
        // "Sacrifice this" as the cost of a mana ability; its activation settles.
        "Majik.Core.Abilities.ManaAbilityCosts.SacrificeSource");

    private static readonly ImmutableHashSet<string> Costs = ImmutableHashSet.Create(StringComparer.Ordinal,
        "Majik.Core.Costs.ICost", "Majik.Core.Costs.IAdditionalCost", "Majik.Core.Costs.IAlternativeCost");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GuardLists.Has(start.Options, GuardLists.Engine)) return;
            var zones = start.Compilation.GetTypeByMetadataName("Majik.Core.Zones.ZoneType");
            if (Constant(zones, "Battlefield") is not { } battlefield || Constant(zones, "Stack") is not { } stack) return;
            start.RegisterOperationAction(c =>
            {
                var (method, call) = c.Operation is IInvocationOperation invoked
                    ? (invoked.TargetMethod, invoked)
                    : (((IMethodReferenceOperation)c.Operation).Method, null);
                if (!IsDeparture(method, call, battlefield, stack) || SettlesItself(c.ContainingSymbol)) return;
                c.ReportDiagnostic(Diagnostic.Create(Rule, c.Operation.Syntax.GetLocation(),
                    $"{method.ContainingType.Name}.{method.Name}"));
            }, OperationKind.Invocation, OperationKind.MethodReference);
        });
    }

    private static object? Constant(INamedTypeSymbol? type, string name) =>
        type?.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue;

    private static bool IsDeparture(IMethodSymbol method, IInvocationOperation? call, object battlefield, object stack)
    {
        var type = method.ContainingType.ToDisplayString();
        switch (type)
        {
            case ZoneService or ZoneManager when method.Name is "MoveCard" or "MoveCardTo" or "ExileFaceDown":
                // Nothing goes from the battlefield to the battlefield or the stack.
                return Known(call, "fromZone") is not { } from || Equals(from, battlefield)
                    ? Known(call, "toZone") is not { } to || (!Equals(to, battlefield) && !Equals(to, stack))
                    : false;
            case "Majik.Core.Zones.IZone" or "Majik.Core.Zones.Zone" when method.Name == "RemoveCard":
                // Out of a battlefield list by hand, as the first half of a move.
                return call?.Instance is { } zone && IsBattlefieldList(zone);
            case ZoneService:
                return method.Name is "MoveCardsTo" or "Sacrifice";
            case Fx or Binder:
                return method.Name is "MoveToGraveyard" or "MoveToExile" or "BounceToHand" or "Sacrifice" or "SacrificeIfYouControl";
            default:
                return type == CostHelper && method.Name == "Sacrifice";
        }
    }

    // ZoneManager.Battlefield, also through a conversion or a local that holds it.
    private static bool IsBattlefieldList(IOperation zone) => zone switch
    {
        IPropertyReferenceOperation { Property: { Name: "Battlefield", ContainingType: { } type } } =>
            type.ToDisplayString() == ZoneManager,
        IConversionOperation conversion => IsBattlefieldList(conversion.Operand),
        IParenthesizedOperation inner => IsBattlefieldList(inner.Operand),
        ILocalReferenceOperation { Local.DeclaringSyntaxReferences.Length: 1 } local
            when Initializer(local) is { } value => IsBattlefieldList(value),
        _ => false,
    };

    private static IOperation? Initializer(ILocalReferenceOperation local)
    {
        var declared = local.Local.DeclaringSyntaxReferences[0].GetSyntax();
        return local.SemanticModel?.GetOperation(declared) is IVariableDeclaratorOperation declarator
            ? declarator.GetVariableInitializer()?.Value : null;
    }

    private static object? Known(IInvocationOperation? call, string parameter) =>
        call?.Arguments.FirstOrDefault(arg => arg.Parameter?.Name == parameter)?.Value?.ConstantValue is { HasValue: true } known
            ? known.Value : null;

    private static bool SettlesItself(ISymbol owner)
    {
        while (owner is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction })
            owner = owner.ContainingSymbol;
        if (owner.ContainingType is not { } type) return false;
        var name = type.ToDisplayString();
        if (name is ZoneService or ZoneManager or CostHelper) return true;
        if (Settled.Contains($"{name}.{owner.Name}")) return true;
        // The helpers themselves, and their awaited forms outside a game.
        if (name is Fx or Binder && IsHelper(owner.Name)) return true;
        // Payment settles after each part of a cost (CR 601.2h, 602.2b).
        if (type.AllInterfaces.Any(i => Costs.Contains(i.ToDisplayString()))) return true;
        // What one pass of state-based actions moves leaves together as the pass ends.
        return type.ContainingNamespace.ToDisplayString().StartsWith("Majik.Core.Rules.Sba", StringComparison.Ordinal);
    }

    private static bool IsHelper(string name) =>
        (name.EndsWith("Async", StringComparison.Ordinal) ? name.Substring(0, name.Length - 5) : name)
            is "MoveToGraveyard" or "MoveToExile" or "BounceToHand" or "Sacrifice" or "SacrificeIfYouControl";
}
