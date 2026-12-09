using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod.Rewrites;

/// <summary>
/// #5274 — "you" in a triggered ability is its controller as it resolves
/// (CR 109.5, 603.3a), which the resolution already carries
/// (<c>rc.Controller</c>, <c>rc.You(card)</c>). A card factory that reads it as
/// <c>card.Controller ?? owner</c> gets the owner the card was built for as soon
/// as the card has left the battlefield (CR 603.10a, 400.3), and the owner is
/// the wrong player when another player controlled the card.
///
/// <para><b>Finds</b> the expression <c>S.Controller ?? &lt;a Player&gt;</c>, where
/// <c>S</c> is the symbol passed as <c>source</c> to a
/// <c>new TriggeredAbility(...)</c>, in what the ability's <c>effects:</c> run:
/// the argument itself, the initializer of a local it names (the usual
/// <c>var effect = new Effect(...)</c>), a local function it names, and a
/// private method of the same file it calls with <c>S</c> (only when every call
/// of that method passes the source of an ability: a method that is also called
/// with a target reads "its controller", not "you"). Another card's controller
/// is never a site.</para>
///
/// <para><b>Rewrites</b> it to <c>rc.You(S)</c>, reading <c>rc</c> from the
/// nearest enclosing lambda, local function or method that takes a
/// <c>ResolutionContext</c>. When the effect body is a plain
/// <c>new Effect(label, () =&gt; ...)</c> it takes the context by becoming
/// <c>Effect.WithContext(label, rc =&gt; ...)</c> (sites that share a lambda
/// share the conversion).</para>
///
/// <para><b>Leaves</b>, and reports with the reason, what it cannot do with no
/// judgement: a read outside any effect body (built, not resolved), a lambda
/// that is not a plain <c>new Effect(label, () =&gt; ...)</c>, an async lambda, a
/// method with no context that other code calls, a static function, a name it
/// cannot make fresh.</para>
/// </summary>
public sealed class YouFromResolution : Rewrite
{
    public override string Name => "you-from-resolution";

    public override string Description =>
        "in a TriggeredAbility's effects, `source.Controller ?? player` becomes `rc.You(source)` (#5274; CR 109.5, 603.3a)";

    public override bool MayApplyTo(string text) =>
        text.Contains("TriggeredAbility", StringComparison.Ordinal) && text.Contains(".Controller", StringComparison.Ordinal);

    /// <summary>A piece of code the ability's effects run, and which symbols in it stand for the ability's source.</summary>
    private sealed record Reach(SyntaxNode Node, SyntaxNode Boundary, HashSet<ISymbol> Sources, MethodDeclarationSyntax? Method);

    public override void Visit(FileContext file)
    {
        var handled = new HashSet<TextSpan>();
        var model = file.Model;

        // Every private method of the file: which parameter the ability's source is passed to, by which calls.
        var passes = new Dictionary<IMethodSymbol, Dictionary<IParameterSymbol, HashSet<InvocationExpressionSyntax>>>(SymbolEqualityComparer.Default);
        var methodReads = new List<(IMethodSymbol Method, IParameterSymbol Parameter, MethodDeclarationSyntax Syntax)>();

        foreach (var creation in file.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (creation.ArgumentList is not { } args) continue;
            if (Roslyn.NamedArgument(args, "effects")?.Expression is not { } effects) continue;
            var sourceArg = Roslyn.NamedArgument(args, "source") ?? args.Arguments.FirstOrDefault(a => a.NameColon is null);
            if (sourceArg is null) continue;
            if (!Roslyn.IsType(model.GetTypeInfo(creation).Type, "Majik.Core.Abilities", "TriggeredAbility")) continue;
            if (sourceArg.Expression is not IdentifierNameSyntax sourceName || model.GetSymbolInfo(sourceName).Symbol is not { } sourceSymbol)
            {
                if (effects.ToString().Contains(".Controller ??", StringComparison.Ordinal))
                    file.Skipped(creation, "the ability's source argument is not a plain name");
                continue;
            }

            // Phase 1: what the ability's effects run.
            var reaches = new List<Reach>();
            var work = new Stack<Reach>();
            work.Push(new Reach(effects, effects.Parent!, new HashSet<ISymbol>(SymbolEqualityComparer.Default) { sourceSymbol }, null));
            while (work.Count > 0)
            {
                var reach = work.Pop();
                if (reaches.Any(r => r.Node == reach.Node)) continue;
                reaches.Add(reach);
                foreach (var name in reach.Node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                {
                    switch (model.GetSymbolInfo(name).Symbol)
                    {
                        case ILocalSymbol { DeclaringSyntaxReferences: [var declaration] }
                            when declaration.GetSyntax() is VariableDeclaratorSyntax { Initializer: { } init } && init.SyntaxTree == file.Tree:
                            work.Push(new Reach(init.Value, init, reach.Sources, reach.Method));
                            break;
                        case IMethodSymbol { MethodKind: MethodKind.LocalFunction, DeclaringSyntaxReferences: [var local] }
                            when local.GetSyntax() is LocalFunctionStatementSyntax fn && fn.SyntaxTree == file.Tree:
                            work.Push(new Reach(fn, fn.Parent!, reach.Sources, reach.Method));
                            break;
                    }
                }
                foreach (var call in reach.Node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                {
                    if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Private } callee
                        || callee.DeclaringSyntaxReferences is not [var reference]
                        || reference.GetSyntax() is not MethodDeclarationSyntax declared || declared.SyntaxTree != file.Tree) continue;
                    var given = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                    foreach (var argument in call.ArgumentList.Arguments)
                    {
                        if (argument.Expression is not IdentifierNameSyntax passed
                            || model.GetSymbolInfo(passed).Symbol is not { } passedSymbol || !reach.Sources.Contains(passedSymbol)) continue;
                        var parameter = ParameterOf(callee, call, argument);
                        if (parameter is null) continue;
                        given.Add(parameter);
                        if (!passes.TryGetValue(callee, out var byParameter)) passes[callee] = byParameter = new(SymbolEqualityComparer.Default);
                        if (!byParameter.TryGetValue(parameter, out var calls)) byParameter[parameter] = calls = [];
                        calls.Add(call);
                    }
                    if (given.Count > 0) work.Push(new Reach(declared, declared.Parent!, given, declared));
                }
            }

            // Phase 2: a piece inside another is read with the one around it (its lambdas are in scope there).
            var roots = reaches.Where(r => !reaches.Any(o => o != r && o.Node.Span.Contains(r.Node.Span) && o.Node.Span != r.Node.Span)).ToList();

            // Phase 3: what they read of the source.
            foreach (var reach in roots)
            {
                foreach (var read in reach.Node.DescendantNodesAndSelf().OfType<BinaryExpressionSyntax>().Where(b => b.IsKind(SyntaxKind.CoalesceExpression)))
                {
                    if (read.Left is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Controller" } controller) continue;
                    if (controller.Expression is not IdentifierNameSyntax receiver) continue;
                    if (model.GetSymbolInfo(receiver).Symbol is not { } symbol || !reach.Sources.Contains(symbol)) continue;
                    if (!Roslyn.IsCardType(model.GetTypeInfo(controller.Expression).Type)) continue;
                    if (!Roslyn.IsType(model.GetTypeInfo(read.Right).Type, "Majik.Core.Players", "Player")) continue;
                    if (!handled.Add(read.Span)) continue;
                    if (reach.Method is { } method && model.GetDeclaredSymbol(method) is { } declared)
                        methodReads.Add((declared, (IParameterSymbol)symbol, method));
                    Handle(file, reach.Boundary, read, receiver);
                }
            }
        }

        // A method's read stands only when every use of the method gives it an ability's source.
        foreach (var (method, parameter, syntax) in methodReads.DistinctBy(m => m.Method, SymbolEqualityComparer.Default))
        {
            var calls = passes[method][parameter];
            var all = file.Root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(n => n.Identifier.ValueText == method.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol, method))
                .ToList();
            var invoked = all.Count(n => n.Parent is InvocationExpressionSyntax inv && inv.Expression == n && calls.Contains(inv));
            if (all.Count != invoked) file.Retract(syntax, $"{method.Name} is also called with something other than an ability's source");
        }
    }

    private static IParameterSymbol? ParameterOf(IMethodSymbol method, InvocationExpressionSyntax call, ArgumentSyntax argument)
    {
        if (argument.NameColon is { } named) return method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.Text);
        var index = call.ArgumentList.Arguments.IndexOf(argument);
        return index >= 0 && index < method.Parameters.Length ? method.Parameters[index] : null;
    }

    private static void Handle(FileContext file, SyntaxNode boundary, BinaryExpressionSyntax read, IdentifierNameSyntax source)
    {
        // The functions between the read and what the ability runs, innermost first.
        var scopes = read.Ancestors().TakeWhile(a => a != boundary)
            .Where(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MethodDeclarationSyntax).ToList();
        if (scopes.Count == 0)
        {
            file.Skipped(read, "read when the ability is built, not inside an effect body");
            return;
        }

        // A function that already takes the resolution context.
        for (var i = 0; i < scopes.Count; i++)
        {
            var parameter = ResolutionContextParameter(file, scopes[i]);
            if (parameter is null) continue;
            var name = parameter.Identifier.Text;
            if (scopes.Take(i).Any(inner => Roslyn.ParameterNames(inner).Contains(name)))
            {
                file.Skipped(read, $"an inner lambda hides '{name}'");
                return;
            }
            if (scopes.Take(i).Any(Roslyn.IsStatic))
            {
                file.Skipped(read, "a static function cannot read the resolution context");
                return;
            }
            if (name == "_")
            {
                // `_ => ...` names nothing: give the context a name, unless the body uses `_` itself (a discard).
                var body = scopes[i] switch { LambdaExpressionSyntax l => (SyntaxNode)l.Body, AnonymousMethodExpressionSyntax a => a.Block, _ => null };
                if (body is null || body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.Text == "_"))
                {
                    file.Skipped(read, "the context parameter is a discard `_` the body also uses");
                    return;
                }
                var fresh = FreshName(read);
                if (fresh is null)
                {
                    file.Skipped(read, "rc, ctx and resolution are all taken in this member");
                    return;
                }
                file.Rewritten(read, $"{fresh}.You({source.Identifier.Text}), and the context `_` is named",
                    FileContext.Replace(read, $"{fresh}.You({source.Identifier.Text})"),
                    FileContext.Replace(parameter.Identifier, fresh));
                return;
            }
            file.Rewritten(read, $"{name}.You({source.Identifier.Text})", FileContext.Replace(read, $"{name}.You({source.Identifier.Text})"));
            return;
        }

        // Otherwise the outermost function must be the body of `new Effect(label, () => ...)`.
        if (scopes.Any(s => s is LocalFunctionStatementSyntax))
        {
            file.Skipped(read, "in a local function with no resolution context (it may run outside the effect)");
            return;
        }
        if (scopes.Any(s => s is MethodDeclarationSyntax))
        {
            file.Skipped(read, "in a method with no resolution context parameter");
            return;
        }
        var outer = scopes[^1];
        if (outer is not ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 0 } lambda || lambda.AsyncKeyword != default)
        {
            file.Skipped(read, "the effect body is not a plain `() =>` lambda");
            return;
        }
        if (lambda.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: BaseObjectCreationExpressionSyntax effect } list }
            || list.Arguments.Count != 2 || list.Arguments[1] != lambda.Parent
            || file.Model.GetSymbolInfo(effect).Symbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } ctor
            || !Roslyn.IsType(ctor.ContainingType, "Majik.Core.Abilities", "Effect")
            || ctor.Parameters is not [_, { Type.Name: "Action" }])
        {
            file.Skipped(read, "the effect body is not the second argument of `new Effect(label, () => ..)`");
            return;
        }
        if (effect is not ObjectCreationExpressionSyntax explicitNew)
        {
            file.Skipped(read, "`new(...)` with a target type: the type name is not written to rewrite");
            return;
        }

        var context = FreshName(effect);
        if (context is null)
        {
            file.Skipped(read, "rc, ctx and resolution are all taken in this member");
            return;
        }

        file.Rewritten(read, $"{context}.You({source.Identifier.Text}), and `new Effect(..., () =>` takes the context",
            FileContext.Replace(read, $"{context}.You({source.Identifier.Text})"),
            FileContext.Replace(TextSpan.FromBounds(explicitNew.NewKeyword.SpanStart, explicitNew.Type.Span.End), explicitNew.Type + ".WithContext"),
            FileContext.Replace(lambda.ParameterList, context));
    }

    /// <summary>rc, else ctx, else resolution: the first no identifier of the member uses; null when all are taken.</summary>
    private static string? FreshName(SyntaxNode at)
    {
        var member = at.Ancestors().OfType<MemberDeclarationSyntax>().First();
        var used = member.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet();
        return new[] { "rc", "ctx", "resolution" }.FirstOrDefault(n => !used.Contains(n));
    }

    private static ParameterSyntax? ResolutionContextParameter(FileContext file, SyntaxNode function)
    {
        var parameters = function switch
        {
            SimpleLambdaExpressionSyntax s => [s.Parameter],
            ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.ToList(),
            AnonymousMethodExpressionSyntax { ParameterList: { } l } => l.Parameters.ToList(),
            LocalFunctionStatementSyntax f => f.ParameterList.Parameters.ToList(),
            MethodDeclarationSyntax m => m.ParameterList.Parameters.ToList(),
            _ => [],
        };
        foreach (var p in parameters)
            if (file.Model.GetDeclaredSymbol(p) is IParameterSymbol { Type: var t } && Roslyn.IsType(t, "Majik.Core.Abilities", "ResolutionContext"))
                return p;
        return null;
    }
}
