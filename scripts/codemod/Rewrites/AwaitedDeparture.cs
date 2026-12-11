using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod.Rewrites;

/// <summary>
/// A synchronous departure from the battlefield becomes the awaited move of the resolving
/// instruction (CR 610.3). The function around it becomes asynchronous: an effect's lambda
/// with the resolution it is given, a private method by taking that resolution from every
/// caller. A site converts with everything it needs or not at all.
/// </summary>
public sealed class AwaitedDeparture : Rewrite
{
    public override string Name => "awaited-departure";
    public override string Description =>
        "Make a departure in an effect the awaited move (MoveToGraveyardAsync, SacrificeAsync, MoveCardAsync, ...).";
    public override bool MayApplyTo(string text) => Departures.Keys.Any(text.Contains);

    private const string Rc = "Majik.Core.Abilities.ResolutionContext";
    private const string EffectType = "Majik.Core.Abilities.Effect";

    // Each departure and the position its awaited form takes the resolution at (-1: the last argument).
    private static readonly Dictionary<string, (string[] Types, int At)> Departures = new()
    {
        ["MoveToGraveyard"] = (["Majik.Core.Primitives.Fx", "Majik.Core.CardData.OracleSpellBinder"], -1),
        ["MoveToExile"] = (["Majik.Core.Primitives.Fx", "Majik.Core.CardData.OracleSpellBinder"], -1),
        ["Sacrifice"] = (["Majik.Core.Primitives.Fx", "Majik.Core.Services.ZoneService"], -1),
        ["SacrificeIfYouControl"] = (["Majik.Core.Primitives.Fx"], -1),
        ["BounceToHand"] = (["Majik.Core.Primitives.Fx"], 1),
        ["MoveCard"] = (["Majik.Core.Services.ZoneService"], 3),
        ["MoveCardTo"] = (["Majik.Core.Services.ZoneService"], 2),
        ["MoveCardsTo"] = (["Majik.Core.Services.ZoneService"], 1),
    };

    // The helpers that take several cards as one event.
    private static readonly HashSet<string> Batches = ["MoveToGraveyard", "MoveToExile", "Sacrifice"];

    private sealed record Conversion(string? Context, IReadOnlyList<Edit> Edits, string? Refused = null);

    private sealed class Pass(FileContext file)
    {
        private readonly Dictionary<SyntaxNode, Conversion> _functions = [];
        private readonly HashSet<SyntaxNode> _open = [];

        public void Run()
        {
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (file.Model.GetSymbolInfo(call).Symbol is not IMethodSymbol called || !IsDeparture(called, call)) continue;
                if (Enclosing(call) is not { } function)
                {
                    file.Skipped(call, "outside a method");
                    continue;
                }
                if (function is MethodDeclarationSyntax own
                    && file.Model.GetDeclaredSymbol(own) is { } self && IsHelper(self)) continue; // the helper itself, or its awaited form outside a game
                if (call.Ancestors().TakeWhile(a => a != function).Any(InOneEvent))
                {
                    file.Skipped(call, "in a simultaneous scope: name every card in one awaited move");
                    continue;
                }
                var conversion = Convert(function);
                if (conversion.Refused is { } why)
                {
                    file.Skipped(call, why);
                    continue;
                }
                var loop = call.Ancestors().TakeWhile(a => a != function)
                    .FirstOrDefault(a => a is ForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax);
                if (loop is not null)
                {
                    if (loop is ForEachStatementSyntax each && Batch(each, call, called, conversion.Context!) is { } batch)
                        file.Rewritten(call, "one event for the whole loop", [.. conversion.Edits, batch]);
                    else if (Collect(function, call, called, conversion.Context!) is { } collected)
                        file.Rewritten(call, "one event after the loop", [.. conversion.Edits, .. collected]);
                    else file.Skipped(call, "in a loop: name every card in one awaited move");
                    continue;
                }
                var at = Departures[called.Name].At;
                var takesContext = called.Parameters.Any(p => p.Type.ToDisplayString() == Rc);
                if (AwaitCall(call, called.Name + "Async", takesContext ? null : conversion.Context, at) is { } edits)
                    file.Rewritten(call, "awaited", [.. conversion.Edits, .. edits]);
                else file.Skipped(call, "named arguments before the resolution");
            }
        }

        private static bool InOneEvent(SyntaxNode node) =>
            node is UsingStatementSyntax use && (use.Declaration?.ToString() ?? use.Expression?.ToString() ?? "").Contains("Simultaneously")
            || node is BlockSyntax block && block.Statements.OfType<LocalDeclarationStatementSyntax>()
                .Any(s => s.UsingKeyword != default && s.ToString().Contains("Simultaneously"));

        private static bool IsHelper(IMethodSymbol method) =>
            Departures.TryGetValue(method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name[..^5] : method.Name, out var known) && known.Types.Contains(method.ContainingType.ToDisplayString());

        private static bool IsDeparture(IMethodSymbol method, InvocationExpressionSyntax call)
        {
            if (!Departures.ContainsKey(method.Name) || !IsHelper(method)) return false;
            if (method.Name is not ("MoveCard" or "MoveCardTo")) return true;
            return Zone(method, call, "toZone") != "Battlefield" && Zone(method, call, "fromZone") is null or "Battlefield";
        }

        // The zone a move names in the source; null when it is only known while the game runs.
        private static string? Zone(IMethodSymbol method, InvocationExpressionSyntax call, string parameter)
        {
            var index = method.Parameters.ToList().FindIndex(p => p.Name == parameter);
            if (index < 0) return null;
            var value = (Roslyn.NamedArgument(call.ArgumentList, parameter)
                ?? (index < call.ArgumentList.Arguments.Count ? call.ArgumentList.Arguments[index] : null))?.Expression;
            return value is MemberAccessExpressionSyntax zone && zone.Expression.ToString().EndsWith("ZoneType", StringComparison.Ordinal)
                ? zone.Name.Identifier.Text : null;
        }

        private static SyntaxNode? Enclosing(SyntaxNode node) => node.Ancestors().FirstOrDefault(a =>
            a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax);

        // ---- the call ------------------------------------------------------

        // `call(args)` becomes `await callAsync(args, context).ConfigureAwait(false)`.
        private static Edit[]? AwaitCall(InvocationExpressionSyntax call, string name, string? context, int at)
        {
            var edits = new List<Edit>();
            var arguments = call.ArgumentList.Arguments;
            if (context is not null)
            {
                var index = at < 0 ? arguments.Count : at;
                if (index > arguments.Count || arguments.Take(index).Any(a => a.NameColon is not null)) return null;
                var place = index == 0 ? call.ArgumentList.OpenParenToken.Span.End : arguments[index - 1].Span.End;
                edits.Add(new(new TextSpan(place, 0), index == 0 ? (arguments.Count == 0 ? context : context + ", ") : ", " + context));
            }
            var callee = call.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name,
                MemberBindingExpressionSyntax b => b.Name,
                var simple => simple,
            };
            SyntaxNode whole = call;
            string before = "await ", after = ".ConfigureAwait(false)";
            if (call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>() is { } conditional && conditional.WhenNotNull.Span.Contains(call.Span)
                && call.Expression is MemberBindingExpressionSyntax)
            {
                whole = conditional;
                before = "await (";
                after = " ?? ValueTask.CompletedTask).ConfigureAwait(false)";
            }
            if (whole.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or ElementAccessExpressionSyntax)
                (before, after) = ("(" + before, after + ")");
            if (callee.SpanStart == whole.SpanStart) edits.Add(new(((SimpleNameSyntax)callee).Identifier.Span, before + name));
            else
            {
                edits.Add(new(((SimpleNameSyntax)callee).Identifier.Span, name));
                edits.Add(new(new TextSpan(whole.SpanStart, 0), before));
            }
            edits.Add(new(new TextSpan(whole.Span.End, 0), after));
            return [.. edits];
        }

        // `foreach (var c in cards) [if (test)] Move(c, ...)` is one instruction for all of them.
        private Edit? Batch(ForEachStatementSyntax loop, InvocationExpressionSyntax call, IMethodSymbol called, string context)
        {
            if (!Batches.Contains(called.Name) || call.ArgumentList.Arguments.Count == 0) return null;
            var body = Only(loop.Statement);
            string? test = null;
            if (body is IfStatementSyntax { Else: null } condition && !condition.Condition.DescendantNodesAndSelf().OfType<PatternSyntax>()
                    .SelectMany(p => p.DescendantNodesAndSelf()).Any(n => n is SingleVariableDesignationSyntax))
            {
                test = condition.Condition.ToString();
                body = Only(condition.Statement);
            }
            var arguments = call.ArgumentList.Arguments;
            if (body is not ExpressionStatementSyntax only || only.Expression != call
                || arguments[0].Expression.ToString() != loop.Identifier.Text
                || arguments.Skip(1).Any(a => a.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.Text == loop.Identifier.Text)))
                return null;
            if (!IsCards(file.Model.GetTypeInfo(loop.Expression).Type) || HasComment(loop.Statement)) return null;
            var cards = loop.Expression.ToString() + (test is null ? "" : $".Where({loop.Identifier.Text} => {test})");
            var rest = string.Concat(arguments.Skip(1).Select(a => ", " + a));
            return new(loop.Span, $"await {call.Expression}Async({cards}.ToList<ICard>(){rest}, {context}).ConfigureAwait(false);");
        }

        // A longer loop picks its cards; they leave together when it is done. Not when the loop waits for
        // an answer (what is left to choose from changes) or goes on with the card it moved.
        private static Edit[]? Collect(SyntaxNode function, InvocationExpressionSyntax call, IMethodSymbol called, string context)
        {
            if (!Batches.Contains(called.Name) || call.Parent is not ExpressionStatementSyntax statement) return null;
            var outer = call.Ancestors().TakeWhile(a => a != function)
                .Last(a => a is ForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax);
            var arguments = call.ArgumentList.Arguments;
            if (outer.Parent is not BlockSyntax around || outer is not StatementSyntax loop
                || outer.DescendantNodes().Any(n => n is AwaitExpressionSyntax or TryStatementSyntax)
                || outer.DescendantNodes().OfType<InvocationExpressionSyntax>().Count(i =>
                    i.Expression.ToString() == call.Expression.ToString()) != 1
                || arguments.Skip(1).Any(a => a.Expression is not MemberAccessExpressionSyntax
                    && !around.Statements.TakeWhile(s => s != loop).Any(s => s.ToString().Contains(a.ToString() + " =")))) return null;
            var card = arguments[0].Expression.ToString();
            if (statement.Parent is BlockSyntax body && body.Statements.SkipWhile(s => s != statement).Skip(1)
                    .Any(s => s.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.Text == card))) return null;
            if (function.DescendantTokens().Any(t => t.Text == "leaving")) return null;
            var indent = new string(' ', outer.GetLocation().GetLineSpan().StartLinePosition.Character);
            var rest = string.Concat(arguments.Skip(1).Select(a => ", " + a));
            return
            [
                new(new TextSpan(outer.SpanStart, 0), $"var leaving = new List<ICard>();\n{indent}"),
                FileContext.Replace(call, $"leaving.Add({card})"),
                new(new TextSpan(outer.Span.End, 0), $"\n{indent}await {call.Expression}Async(leaving{rest}, {context}).ConfigureAwait(false);"),
            ];
        }

        private static StatementSyntax? Only(StatementSyntax statement) =>
            statement is BlockSyntax block ? block.Statements.Count == 1 ? block.Statements[0] : null : statement;

        private static bool HasComment(SyntaxNode node) =>
            node.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia));

        private static bool IsCards(ITypeSymbol? type) => type is not null
            && type.AllInterfaces.Append(type).OfType<INamedTypeSymbol>().Any(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                && Roslyn.IsCardType(i.TypeArguments[0]));

        // ---- the function around it ----------------------------------------

        private Conversion Convert(SyntaxNode function)
        {
            if (_functions.TryGetValue(function, out var known)) return known;
            if (!_open.Add(function)) return Refuse("called by itself");
            var made = function switch
            {
                AnonymousFunctionExpressionSyntax lambda => Lambda(lambda),
                MethodDeclarationSyntax or LocalFunctionStatementSyntax => Method(function),
                _ => Refuse("in a constructor, operator or accessor"),
            };
            _open.Remove(function);
            return _functions[function] = made;
        }

        private static Conversion Refuse(string reason) => new(null, [], reason);

        private string? ContextOf(SyntaxNode function)
        {
            for (SyntaxNode? at = function; at is not null; at = Enclosing(at))
            {
                var parameters = at switch
                {
                    SimpleLambdaExpressionSyntax s => [s.Parameter],
                    ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.ToArray(),
                    LocalFunctionStatementSyntax l => l.ParameterList.Parameters.ToArray(),
                    BaseMethodDeclarationSyntax m => m.ParameterList.Parameters.ToArray(),
                    _ => Array.Empty<ParameterSyntax>(),
                };
                foreach (var parameter in parameters)
                    if (file.Model.GetDeclaredSymbol(parameter) is IParameterSymbol { Type: var type } && type.ToDisplayString() == Rc)
                        return parameter.Identifier.Text;
                if (Roslyn.IsStatic(at)) return null;
            }
            return null;
        }

        private static string FreeName(SyntaxNode function)
        {
            var member = function.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().First();
            return member.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && t.Text == "rc") ? "resolving" : "rc";
        }

        private Conversion Lambda(AnonymousFunctionExpressionSyntax lambda)
        {
            var context = ContextOf(lambda);
            if (lambda.AsyncKeyword != default)
                return context is null ? Refuse("an async lambda without a resolution") : new(context, []);
            if (lambda.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: { } host } })
                return Refuse("a lambda no effect runs");
            var called = file.Model.GetSymbolInfo(host).Symbol as IMethodSymbol;
            var edits = new List<Edit>();
            var withContext = called is { Name: "WithContext" } && called.ContainingType.ToDisplayString() == EffectType;
            var isEffect = withContext
                || called is { MethodKind: MethodKind.Constructor } && called.ContainingType.ToDisplayString() == EffectType
                || called is { Name: "Inline" } && called.ContainingType.ToDisplayString() == "Majik.Core.Primitives.Fx";
            if (!isEffect) return Refuse($"a {called?.ContainingType.Name}.{called?.Name} lambda");
            if (withContext) edits.Add(FileContext.Replace(((InvocationExpressionSyntax)host).Expression, "new Effect"));
            if (lambda is ParenthesizedLambdaExpressionSyntax { ParameterList: { Parameters.Count: 0 } none })
            {
                context = FreeName(lambda);
                edits.Add(FileContext.Replace(none, "async " + context));
            }
            else
            {
                if (!withContext && Returns(lambda.Body) is { } returns)
                {
                    if (returns.Refused is { } why) return Refuse(why);
                    edits.AddRange(returns.Edits);
                }
                edits.Add(new(new TextSpan(lambda.SpanStart, 0), "async "));
            }
            return new(context, edits);
        }

        // A function that returned a finished task now only returns; a task it passed on is awaited.
        private static Conversion? Returns(SyntaxNode body)
        {
            if (body is not BlockSyntax block) return null;
            var edits = new List<Edit>();
            foreach (var back in block.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                         .OfType<ReturnStatementSyntax>())
            {
                var finished = back.Expression?.ToString() is "ValueTask.CompletedTask" or "default" or "Task.CompletedTask";
                var last = block.Statements[^1] == back;
                if (finished && last)
                    edits.Add(new(TextSpan.FromBounds(back.FullSpan.Start, back.FullSpan.End),
                        back.GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia)) ? back.GetLeadingTrivia().ToFullString() : ""));
                else if (finished) edits.Add(FileContext.Replace(back, "return;"));
                else if (last && back.Expression is { } task)
                    edits.Add(FileContext.Replace(back, $"await {task}.ConfigureAwait(false);"));
                else return Refuse("returns a task from the middle");
            }
            return new(null, edits);
        }

        private Conversion Method(SyntaxNode function)
        {
            var symbol = (IMethodSymbol)file.Model.GetDeclaredSymbol(function)!;
            var (identifier, type, list, modifiers) = function switch
            {
                MethodDeclarationSyntax m => (m.Identifier, m.ReturnType, m.ParameterList, m.Modifiers),
                LocalFunctionStatementSyntax l => (l.Identifier, l.ReturnType, l.ParameterList, l.Modifiers),
                _ => throw new InvalidOperationException(),
            };
            var context = ContextOf(function);
            var wasAsync = modifiers.Any(SyntaxKind.AsyncKeyword);
            if (wasAsync && context is not null) return new(context, []);
            var isLocal = function is LocalFunctionStatementSyntax;
            if (!isLocal && symbol.DeclaredAccessibility != Accessibility.Private)
                return Refuse("in a method other files can call");
            if (!isLocal && symbol.ContainingType.DeclaringSyntaxReferences.Length != 1) return Refuse("in a partial type");
            if (symbol.ExplicitInterfaceImplementations.Length != 0) return Refuse("implements an interface");
            if (symbol.Parameters.Any(p => p.RefKind != RefKind.None)) return Refuse("a ref or out parameter");
            var taskLike = symbol.ReturnType.Name is "Task" or "ValueTask";
            if (taskLike && !wasAsync) return Refuse("a method that returns a task without awaiting");
            if (function.DescendantNodes().OfType<YieldStatementSyntax>().Any()) return Refuse("an iterator");

            var edits = new List<Edit>();
            var required = symbol.Parameters.TakeWhile(p => !p.IsOptional && !p.IsParams).Count();
            var addContext = context is null;
            if (addContext)
            {
                context = FreeName(function);
                edits.Add(required == 0
                    ? new(new TextSpan(list.OpenParenToken.Span.End, 0), $"ResolutionContext {context}" + (list.Parameters.Count == 0 ? "" : ", "))
                    : new(new TextSpan(list.Parameters[required - 1].Span.End, 0), $", ResolutionContext {context}"));
            }
            var name = identifier.Text;
            if (!wasAsync)
            {
                edits.Add(FileContext.Replace(type, (symbol.ReturnsVoid ? "async ValueTask" : $"async ValueTask<{type}>")));
                if (!name.EndsWith("Async", StringComparison.Ordinal)
                    && !symbol.ContainingType.GetMembers(name + "Async").Any()
                    && symbol.ContainingType.GetMembers(name).Length == 1) name += "Async";
                if (name != identifier.Text) edits.Add(FileContext.Replace(identifier, name));
            }

            foreach (var token in file.Root.DescendantTokens(descendIntoTrivia: true))
            {
                if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Text != identifier.Text || token == identifier) continue;
                if (token.Parent is not SimpleNameSyntax used) continue;
                var target = file.Model.GetSymbolInfo(used);
                if (!SymbolEqualityComparer.Default.Equals((target.Symbol ?? target.CandidateSymbols.FirstOrDefault())?.OriginalDefinition, symbol)) continue;
                if (used.FirstAncestorOrSelf<CrefSyntax>() is { } cref)
                {
                    if (cref is NameMemberCrefSyntax { Parameters: not null }) return Refuse("a doc comment names its signature");
                    if (name != token.Text) edits.Add(FileContext.Replace(token, name));
                    continue;
                }
                var callee = used.Parent is MemberAccessExpressionSyntax member && member.Name == used ? (ExpressionSyntax)member : used;
                if (callee.Parent is not InvocationExpressionSyntax call || call.Expression != callee) return Refuse("used as a method group");
                if (Enclosing(call) is not { } caller) return Refuse("called outside a method");
                // A method that was awaited already only needs the resolution from its caller.
                var outer = wasAsync && ContextOf(caller) is { } given ? new Conversion(given, []) : Convert(caller);
                if (outer.Refused is { } why) return Refuse("called in " + why.Replace("called in ", ""));
                edits.AddRange(outer.Edits);
                if (wasAsync)
                {
                    if (!addContext) continue;
                    var place = required == 0 ? call.ArgumentList.OpenParenToken.Span.End : call.ArgumentList.Arguments[required - 1].Span.End;
                    edits.Add(new(new TextSpan(place, 0), required == 0 ? outer.Context! + (call.ArgumentList.Arguments.Count == 0 ? "" : ", ") : ", " + outer.Context));
                    continue;
                }
                if (AwaitCall(call, name, addContext ? outer.Context : null, required) is not { } awaited)
                    return Refuse("called with named arguments");
                edits.AddRange(awaited);
            }
            return new(context, edits.Distinct().ToArray());
        }
    }

    public override void Visit(FileContext file) => new Pass(file).Run();
}
