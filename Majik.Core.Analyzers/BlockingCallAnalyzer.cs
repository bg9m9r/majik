using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB06 — blocking on a task (<c>GetAwaiter().GetResult()</c>, <c>Result</c>,
/// <c>Wait</c>/<c>WaitAll</c>/<c>WaitAny</c>) and <c>async void</c> (methods,
/// local functions and lambdas). A blocked engine thread waits for a player's
/// answer, which deadlocks where the continuation needs that thread; the caller
/// of an <c>async void</c> goes on before the work is done and never sees its
/// exception. Counted in the same baseline as RS0030
/// (<c>Majik-Gaming-LLC/majik#4614</c>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BlockingCallAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB06";

    // The baseline keys: the quoted part of the message.
    public const string GetResultSymbol = "GetAwaiter().GetResult()";
    public const string ResultSymbol = "Task.Result";
    public const string WaitSymbol = "Task.Wait()";
    public const string AsyncVoidSymbol = "async void";

    private const string Await = "await it, and make the callers async.";

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Blocking on a task, or async void",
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
            if (!GuardLists.Has(start.Options, GuardLists.Engine)) return;

            start.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
            start.RegisterOperationAction(AnalyzeProperty, OperationKind.PropertyReference);
            start.RegisterOperationAction(
                c => AnalyzeFunction(c, ((IAnonymousFunctionOperation)c.Operation).Symbol),
                OperationKind.AnonymousFunction);
            start.RegisterOperationAction(
                c => AnalyzeFunction(c, ((ILocalFunctionOperation)c.Operation).Symbol),
                OperationKind.LocalFunction);
            start.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        var type = method.ContainingType?.OriginalDefinition;
        if (type is null) return;

        // TaskAwaiter, ValueTaskAwaiter and the awaiters ConfigureAwait gives.
        if (method.Name == "GetResult"
            && IsIn(type, "System.Runtime.CompilerServices")
            && type.Name.EndsWith("TaskAwaiter", System.StringComparison.Ordinal))
        {
            Report(context, GetResultSymbol);
        }
        else if (method.Name is "Wait" or "WaitAll" or "WaitAny" && IsTask(type, "Task"))
        {
            Report(context, WaitSymbol);
        }
    }

    private static void AnalyzeProperty(OperationAnalysisContext context)
    {
        var property = ((IPropertyReferenceOperation)context.Operation).Property;
        var type = property.ContainingType?.OriginalDefinition;
        if (property.Name == "Result" && type is not null && (IsTask(type, "Task") || IsTask(type, "ValueTask")))
        {
            Report(context, ResultSymbol);
        }
    }

    private static void AnalyzeFunction(OperationAnalysisContext context, IMethodSymbol function)
    {
        if (!function.IsAsync || !function.ReturnsVoid) return;

        context.ReportDiagnostic(Diagnostic.Create(
            Rule, context.Operation.Syntax.GetLocation(), AsyncVoidSymbol,
            "return a task. A lambda given to an Action is async void: take a Func that returns Task or ValueTask."));
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!method.IsAsync || !method.ReturnsVoid) return;

        foreach (var location in method.Locations)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule, location, AsyncVoidSymbol, "return a task."));
        }
    }

    private static void Report(OperationAnalysisContext context, string symbol) =>
        context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), symbol, Await));

    private static bool IsTask(INamedTypeSymbol type, string name) =>
        type.Name == name && IsIn(type, "System.Threading.Tasks");

    private static bool IsIn(INamedTypeSymbol type, string ns) =>
        type.ContainingNamespace?.ToDisplayString() == ns;
}
