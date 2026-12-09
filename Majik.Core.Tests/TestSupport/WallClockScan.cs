using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Core.Tests.TestSupportGuards;

/// <summary>
/// #5136, #5141 — the places a test's outcome depends on the wall clock, read
/// from the bound code, so that a length behind a name or a variable counts as
/// the same length written in place.
/// <list type="bullet">
/// <item><c>sleep</c>: <c>Thread.Sleep</c>.</item>
/// <item><c>delay</c>: <c>Task.Delay</c>, unless its length is a named bound of
/// at least a minute (or infinite), or it runs on a <c>TimeProvider</c> other
/// than <c>TimeProvider.System</c>.</item>
/// <item><c>wait</c>: <c>Wait</c>, <c>WaitAsync</c>, <c>WaitOne</c>,
/// <c>WaitAll</c>, <c>WaitAny</c> or <c>SpinUntil</c> given a timeout under a
/// minute, unless it runs on such a <c>TimeProvider</c>.</item>
/// <item><c>deadline</c>: a loop that compares the clock.</item>
/// <item><c>stopwatch</c>: a stopwatch started or read for a duration.</item>
/// </list>
/// </summary>
internal static class WallClockScan
{
    private static readonly TimeSpan Bound = TimeSpan.FromMinutes(1);

    private static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);

    // What the SDK's implicit usings give every test project.
    private const string ImplicitUsings =
        "global using System; global using System.Collections.Generic; global using System.IO; " +
        "global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";

    // A file naming none of these has nothing to bind.
    private static readonly string[] Words =
        { "Sleep", "Delay", "Wait", "SpinUntil", "Stopwatch", "Now", "Today", "TickCount", "GetTimestamp", "GetElapsedTime" };

    private static readonly Lazy<MetadataReference[]> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray());

    /// <summary>The sites of one project's files, by kind and file.
    /// <paramref name="shared"/> are another project's files whose names the
    /// code may use; they are not scanned.</summary>
    public static Dictionary<(string Kind, string File), int> Scan(
        IReadOnlyList<(string Path, string Code)> files, IReadOnlyList<(string Path, string Code)>? shared = null)
    {
        var scanned = files.Select(f => CSharpSyntaxTree.ParseText(f.Code, Parse, f.Path)).ToList();
        var compilation = CSharpCompilation.Create(
            "WallClockScan",
            scanned
                .Concat((shared ?? []).Select(f => CSharpSyntaxTree.ParseText(f.Code, Parse, f.Path)))
                .Append(CSharpSyntaxTree.ParseText(ImplicitUsings, Parse)),
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var found = new Dictionary<(string Kind, string File), int>();
        for (var i = 0; i < files.Count; i++)
        {
            if (!Words.Any(w => files[i].Code.Contains(w, StringComparison.Ordinal))) continue;
            foreach (var kind in new Reader(compilation, scanned[i]).Sites())
            {
                found[(kind, files[i].Path)] = found.GetValueOrDefault((kind, files[i].Path)) + 1;
            }
        }

        return found;
    }

    private sealed class Reader(CSharpCompilation compilation, SyntaxTree tree)
    {
        private readonly SemanticModel _model = compilation.GetSemanticModel(tree);

        // Locals and fields holding a value taken from the clock.
        private readonly HashSet<ISymbol> _fromClock = new(SymbolEqualityComparer.Default);

        public IEnumerable<string> Sites()
        {
            var nodes = tree.GetRoot().DescendantNodes().ToList();
            var loops = new HashSet<SyntaxNode>();
            foreach (var node in nodes)
            {
                switch (node)
                {
                    case VariableDeclaratorSyntax { Initializer.Value: { } value } declared when ReadsClock(value):
                        if (_model.GetDeclaredSymbol(declared) is { } local && HoldsATime(local)) _fromClock.Add(local);
                        break;
                    case AssignmentExpressionSyntax assigned when ReadsClock(assigned.Right):
                        if (Symbol(assigned.Left) is { } target && HoldsATime(target)) _fromClock.Add(target);
                        break;
                    case InvocationExpressionSyntax call:
                        if (OfCall(call) is { } kind) yield return kind;
                        break;
                    case BaseObjectCreationExpressionSyntax created when IsStopwatch(created):
                        yield return "stopwatch";
                        break;
                }
            }

            // After the pass above, so that a deadline set below its loop's text is known.
            foreach (var comparison in nodes.OfType<BinaryExpressionSyntax>())
            {
                if (comparison.Kind() is SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
                        or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression
                    && ReadsClock(comparison)
                    && comparison.Ancestors().FirstOrDefault(a =>
                        a is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax) is { } loop
                    && loops.Add(loop))
                {
                    yield return "deadline";
                }
            }
        }

        private string? OfCall(InvocationExpressionSyntax call)
        {
            var name = call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax bound => bound.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null,
            };
            var arguments = call.ArgumentList.Arguments;
            switch (name)
            {
                case "Sleep" when Owner(call) == "System.Threading.Thread":
                    return "sleep";
                case "StartNew" or "GetTimestamp" when Owner(call) == "System.Diagnostics.Stopwatch":
                    return "stopwatch";
                case "Delay" when Owner(call) == "System.Threading.Tasks.Task" && arguments.Count > 0:
                    return OnATestClock(arguments) || IsNamedBound(arguments[0].Expression)
                        ? null
                        : "delay";
                // By name, not by owner: the receiver is often an engine type this
                // compilation does not hold.
                case "Wait" or "WaitAsync" or "WaitOne" or "WaitAll" or "WaitAny" or "SpinUntil":
                    return !OnATestClock(arguments)
                           && arguments.Any(a => Length(a.Expression) is { } length && length > TimeSpan.Zero && length < Bound)
                        ? "wait"
                        : null;
                default:
                    return null;
            }
        }

        private string? Owner(InvocationExpressionSyntax call)
        {
            var info = _model.GetSymbolInfo(call);
            return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())?.ContainingType.ToDisplayString();
        }

        private bool IsStopwatch(BaseObjectCreationExpressionSyntax created) =>
            _model.GetTypeInfo(created).Type?.ToDisplayString() == "System.Diagnostics.Stopwatch";

        private bool OnATestClock(SeparatedSyntaxList<ArgumentSyntax> arguments) =>
            arguments.Any(a => IsTimeProvider(a.Expression) && !IsRealProvider(a.Expression));

        private bool IsRealProvider(ExpressionSyntax expression) =>
            Symbol(expression) is IPropertySymbol { Name: "System", ContainingType.Name: "TimeProvider" };

        // A provider from a package this compilation does not hold is known by its name.
        private bool IsTimeProvider(ExpressionSyntax argument)
        {
            for (var type = _model.GetTypeInfo(argument).Type; type is not null; type = type.BaseType)
            {
                if (type.Name.EndsWith("TimeProvider", StringComparison.Ordinal)) return true;
            }

            return false;
        }

        /// <summary>A name for a length that only a hang reaches.</summary>
        private bool IsNamedBound(ExpressionSyntax argument) =>
            argument is IdentifierNameSyntax or MemberAccessExpressionSyntax
            && Symbol(argument) is not (ILocalSymbol { IsConst: false } or IFieldSymbol { IsStatic: false })
            && Length(argument) is { } length
            && (length >= Bound || length == Timeout.InfiniteTimeSpan);

        /// <summary>The length an expression gives, or null when only running
        /// the code would say. A bare number is milliseconds.</summary>
        private TimeSpan? Length(ExpressionSyntax expression, int depth = 0)
        {
            if (depth > 4) return null;
            var model = expression.SyntaxTree == tree ? _model : compilation.GetSemanticModel(expression.SyntaxTree);
            if (model.GetConstantValue(expression) is { HasValue: true, Value: int or long } number)
            {
                return TimeSpan.FromMilliseconds(Convert.ToDouble(number.Value));
            }

            switch (expression)
            {
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax from } call
                    when call.ArgumentList.Arguments.Count == 1
                         && model.GetConstantValue(call.ArgumentList.Arguments[0].Expression) is { HasValue: true, Value: { } amount }:
                    var unit = from.Name.Identifier.ValueText switch
                    {
                        "FromMilliseconds" => TimeSpan.FromMilliseconds(1),
                        "FromSeconds" => TimeSpan.FromSeconds(1),
                        "FromMinutes" => TimeSpan.FromMinutes(1),
                        "FromHours" => TimeSpan.FromHours(1),
                        "FromDays" => TimeSpan.FromDays(1),
                        _ => TimeSpan.Zero,
                    };
                    return unit == TimeSpan.Zero ? null : unit * Convert.ToDouble(amount);
                case BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: { Count: 3 } parts }
                    when model.GetTypeInfo(expression).Type?.ToDisplayString() == "System.TimeSpan":
                    var values = parts.Select(p => model.GetConstantValue(p.Expression).Value as int?).ToList();
                    return values.All(v => v is not null)
                        ? new TimeSpan(values[0]!.Value, values[1]!.Value, values[2]!.Value)
                        : null;
                case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                    var symbol = model.GetSymbolInfo(expression).Symbol;
                    if (symbol?.ContainingType?.ToDisplayString() == "System.Threading.Timeout"
                        && symbol.Name == "InfiniteTimeSpan")
                    {
                        return Timeout.InfiniteTimeSpan;
                    }

                    // A local, a readonly field or a static get-only property holds the
                    // length it was given. Only the static ones can name a bound.
                    if (symbol is not (ILocalSymbol or IFieldSymbol { IsReadOnly: true }
                        or IPropertySymbol { IsStatic: true, SetMethod: null }))
                    {
                        return null;
                    }

                    var value = symbol.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).Select(s => s switch
                    {
                        VariableDeclaratorSyntax v => v.Initializer?.Value,
                        PropertyDeclarationSyntax p => p.ExpressionBody?.Expression ?? p.Initializer?.Value,
                        _ => null,
                    }).FirstOrDefault();
                    return value is null ? null : Length(value, depth + 1);
                default:
                    return null;
            }
        }

        private ISymbol? Symbol(ExpressionSyntax expression) => _model.GetSymbolInfo(expression).Symbol;

        // A number or a time can carry the clock on to a comparison; an object
        // that was merely built with a time stamp does not.
        private static bool HoldsATime(ISymbol symbol)
        {
            var type = symbol switch
            {
                ILocalSymbol local => local.Type,
                IFieldSymbol field => field.Type,
                IPropertySymbol property => property.Type,
                IParameterSymbol parameter => parameter.Type,
                _ => null,
            };
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = nullable.TypeArguments[0];
            }

            return type?.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64
                       or SpecialType.System_Double or SpecialType.System_DateTime
                   || type?.ToDisplayString() is "System.DateTimeOffset" or "System.TimeSpan";
        }

        /// <summary>Whether an expression takes its value from the wall clock.</summary>
        private bool ReadsClock(ExpressionSyntax expression) =>
            expression.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(name =>
            {
                if (Symbol(name) is not { } symbol) return false;
                if (_fromClock.Contains(symbol)) return true;
                return (symbol.ContainingType?.ToDisplayString(), symbol.Name) switch
                {
                    ("System.DateTime", "Now" or "UtcNow" or "Today") => true,
                    ("System.DateTimeOffset", "Now" or "UtcNow") => true,
                    ("System.Environment", "TickCount" or "TickCount64") => true,
                    ("System.Diagnostics.Stopwatch",
                        "Elapsed" or "ElapsedMilliseconds" or "ElapsedTicks" or "GetTimestamp" or "GetElapsedTime") => true,
                    // The real provider only: a FakeTimeProvider's time is the test's own.
                    ("System.TimeProvider", "GetUtcNow" or "GetLocalNow" or "GetTimestamp") =>
                        name.Parent is MemberAccessExpressionSyntax of && IsRealProvider(of.Expression),
                    _ => false,
                };
            });
    }
}
