// Resolving-game rewriter (#4001).
//
// A card's abilities are shared with the bot's simulated copies of the game,
// and a card or token built at resolution is built with no services. So an
// effect body (a lambda that runs at resolution) must read its services from
// the game it resolves in, never from a service parameter the factory or
// binder captured when it built the card. This tool rewrites such reads to
// `ResolvingGame.X(ctx, captured)`, which returns the resolving game's service
// and falls back to the captured one only outside a game (a bare unit test).
//
// Usage (from the repository root):
//   dotnet run --project scripts/resolving-game-rewriter -- Majik.Core/CardData          (list only)
//   dotnet run --project scripts/resolving-game-rewriter -- Majik.Core/CardData --fix    (rewrite)
//
// The rewrite is idempotent: a second run over rewritten code changes nothing,
// so after merging main it is re-run to pick up new or changed factories.
// Sites it cannot rewrite (an effect body with no resolution context) are
// printed as MANUAL; they are the shrink-only list of
// Majik.Core.Tests/CardData/BuildTimeServiceCaptureGuardTests.cs.
//
// Rules, in a method that has a parameter of a service type (spell
// definitions excluded: they are bound per cast with the casting game's
// services), for code inside a lambda that is not a battlefield registration
// (`AddBattlefieldRegistration`, `WhileOnBattlefield`):
//   R1 register   `svc.Register*(..)` / `svc.Add*(..)` on a ReplacementBus,
//                 ContinuousEffectsService or TriggerManager
//                 -> `ResolvingGame.X(ctx, svc).Register*(..)`
//   R2 game call  any call on a ZoneService, event bus or Stack
//                 -> `ResolvingGame.X(ctx, svc).Call(..)`
//   R3 passed on  the service passed as an argument -> `ResolvingGame.X(ctx, svc)`
//   R4 context    the enclosing lambda takes the resolution context so R1-R3
//                 can read it: `new Effect(d, () => ..)` -> `new Effect.WithContext(d, rc => ..)`,
//                 `Fx.Inline(d, () => ..)` -> `Effect.WithContext(d, rc => ..)`,
//                 `new LoyaltyAbility(src, n, () => ..)` -> `(.., rc => ..)`,
//                 `TargetedLoyalty.Create(.., (_, t) => ..)` -> `((rc, t) => ..)`
//   R5 hoist      a null check of the service in an effect body that has its
//                 context, or any use of it in a lambda nested in such a body
//                 (an event handler that unsubscribes itself, a callback), hoists the resolving game's service into a local at
//                 the top of the body, `var svcInPlay = ResolvingGame.X(ctx, svc);`,
//                 and every use of the service in that body reads the local
//                 (a local rather than a call at each use keeps the compiler's
//                 null-state analysis).
// R5 runs as a second pass over the output of R1-R4.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: <CardData directory> [--fix]");
    return 2;
}
var root = args[0];
var fix = args.Contains("--fix");

var serviceTypes = new Dictionary<string, string>
{
    ["ReplacementBus"] = "Replacements",
    ["ContinuousEffectsService"] = "Effects",
    ["TriggerManager"] = "Triggers",
    ["ZoneService"] = "Zones",
    ["IEventBus"] = "EventBus",
    ["EventBus"] = "EventBus",
    ["Stack"] = "Stack",
};
var anyCall = new HashSet<string> { "Zones", "EventBus", "Stack" };
var ctxNames = new HashSet<string> { "ctx", "rc", "context", "resCtx", "resolving" };
// A lambda parameter that is the resolution context: one of the names above,
// or a name ending in Rc / Ctx (returnRc, innerCtx).
bool IsCtxName(string n) => ctxNames.Contains(n) || n.EndsWith("Rc", StringComparison.Ordinal) || n.EndsWith("Ctx", StringComparison.Ordinal);
var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
var touched = new SortedSet<string>(StringComparer.Ordinal);
var manual = new List<string>();
void Count(string rule) => counts[rule] = counts.TryGetValue(rule, out var n) ? n + 1 : 1;
var sites = new List<string>();
var listSites = args.Contains("--sites");

foreach (var pass in new[] { 1, 2 })
{
    foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        if (file.Replace('\\', '/').Contains("/obj/")) continue;
        var text = File.ReadAllText(file);
        var edits = pass == 1 ? PassOne(file, text) : PassTwo(file, text);
        if (edits.Count == 0) continue;
        touched.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
        if (!fix) continue;
        var sb = text;
        foreach (var (start, (end, t)) in edits.OrderByDescending(e => e.Key))
            sb = sb[..start] + t + sb[end..];
        var bom = File.ReadAllBytes(file) is [0xEF, 0xBB, 0xBF, ..];
        File.WriteAllText(file, sb, new System.Text.UTF8Encoding(bom));
    }
    // pass 2 reads pass 1's output when fixing; listing, it reads the original
}

foreach (var m in manual) Console.WriteLine(m);
if (listSites) foreach (var s in sites) Console.WriteLine(s.Replace("\r", " ").Replace("\n", " "));
foreach (var (rule, n) in counts) Console.WriteLine($"{rule}\t{n}");
Console.WriteLine($"files {touched.Count}, manual {manual.Count}");
return 0;

string Rg(SyntaxNode r) =>
    r.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() == "Majik.Core.Abilities")
    || r.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Any(n => n.Name.ToString().StartsWith("Majik.Core.Abilities", StringComparison.Ordinal))
        ? "ResolvingGame" : "Majik.Core.Abilities.ResolvingGame";

Dictionary<string, string>? Services(BaseMethodDeclarationSyntax method)
{
    if (method.ParameterList is null) return null;
    if (method is MethodDeclarationSyntax { ReturnType: var rt } && rt.ToString().EndsWith("SpellDefinition", StringComparison.Ordinal)) return null;
    var s = method.ParameterList.Parameters
        .Where(p => p.Type is not null && serviceTypes.ContainsKey(p.Type.ToString().TrimEnd('?').Split('.').Last()))
        .ToDictionary(p => p.Identifier.ValueText, p => serviceTypes[p.Type!.ToString().TrimEnd('?').Split('.').Last()]);
    return s.Count == 0 ? null : s;
}

static bool IsBattlefieldRegistration(AnonymousFunctionExpressionSyntax lambda)
{
    var host = lambda.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax h } } ? h.Expression.ToString() : "";
    return host.EndsWith("AddBattlefieldRegistration", StringComparison.Ordinal) || host.EndsWith("WhileOnBattlefield", StringComparison.Ordinal);
}

static List<ParameterSyntax>? Params(AnonymousFunctionExpressionSyntax lambda) => lambda switch
{
    SimpleLambdaExpressionSyntax s => [s.Parameter],
    ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.ToList(),
    _ => null,
};

Dictionary<int, (int End, string Text)> PassOne(string file, string text)
{
    var edits = new Dictionary<int, (int End, string Text)>();
    var r = CSharpSyntaxTree.ParseText(text).GetRoot();
    var rg = Rg(r);
    foreach (var method in r.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
    {
        var services = Services(method);
        if (services is null) continue;
        var idents = method.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet();
        string Fresh() => new[] { "rc", "ctx", "resolving" }.First(n => !idents.Contains(n));
        var converted = new Dictionary<AnonymousFunctionExpressionSyntax, string>();
        string? CtxFor(AnonymousFunctionExpressionSyntax lambda)
        {
            if (converted.TryGetValue(lambda, out var done)) return done;
            string? ctxName = null;
            {
                var ps = Params(lambda);
                var arg = lambda.Parent as ArgumentSyntax;
                var host = arg?.Parent?.Parent;
                var argIndex = arg?.Parent is ArgumentListSyntax al ? al.Arguments.IndexOf(arg) : -1;
                if (ps is { Count: 1 } && IsCtxName(ps[0].Identifier.ValueText)) ctxName = ps[0].Identifier.ValueText;
                else if (ps is { Count: 2 } && host is InvocationExpressionSyntax ti && ti.Expression.ToString().EndsWith("TargetedLoyalty.Create", StringComparison.Ordinal))
                {
                    if (ps[0].Identifier.ValueText != "_") ctxName = ps[0].Identifier.ValueText;
                    else if (!lambda.Body.DescendantTokens().Any(t => t.ValueText == "_"))
                    {
                        ctxName = Fresh();
                        edits[ps[0].Identifier.SpanStart] = (ps[0].Identifier.Span.End, ctxName);
                        Count("R4 context: TargetedLoyalty (_, t) -> (rc, t)");
                    }
                }
                else if (ps is { Count: 0 } && lambda is ParenthesizedLambdaExpressionSyntax pl)
                {
                    if (host is ObjectCreationExpressionSyntax oc && oc.Type.ToString().Split('.').Last() == "Effect" && argIndex == 1 && oc.Initializer is null)
                    {
                        ctxName = Fresh();
                        edits[oc.NewKeyword.SpanStart] = (oc.Type.Span.End, oc.Type + ".WithContext");
                        edits[pl.ParameterList.SpanStart] = (pl.ParameterList.Span.End, ctxName);
                        Count("R4 context: new Effect(d, () => ..) -> Effect.WithContext(d, rc => ..)");
                    }
                    else if (host is InvocationExpressionSyntax fi && fi.Expression.ToString() == "Fx.Inline" && argIndex == 1)
                    {
                        ctxName = Fresh();
                        edits[fi.Expression.SpanStart] = (fi.Expression.Span.End, "Majik.Core.Abilities.Effect.WithContext");
                        edits[pl.ParameterList.SpanStart] = (pl.ParameterList.Span.End, ctxName);
                        Count("R4 context: Fx.Inline(d, () => ..) -> Effect.WithContext(d, rc => ..)");
                    }
                    else if (host is ObjectCreationExpressionSyntax lo && lo.Type.ToString().Split('.').Last() == "LoyaltyAbility" && argIndex == 2)
                    {
                        ctxName = Fresh();
                        edits[pl.ParameterList.SpanStart] = (pl.ParameterList.Span.End, ctxName);
                        Count("R4 context: new LoyaltyAbility(s, n, () => ..) -> (s, n, rc => ..)");
                    }
                }
                if (ps is { Count: 1 } && ps[0].Identifier.ValueText == "_" && ctxName is null
                    && !lambda.Body.DescendantTokens().Any(t => t.ValueText == "_")
                    && (host is ObjectCreationExpressionSyntax { Type: var et } && et.ToString().Split('.').Last() == "Effect" && argIndex == 1
                        || host is InvocationExpressionSyntax wi && wi.Expression.ToString().EndsWith("Effect.WithContext", StringComparison.Ordinal) && argIndex == 1))
                {
                    ctxName = Fresh();
                    edits[ps[0].Identifier.SpanStart] = (ps[0].Identifier.Span.End, ctxName);
                    Count("R4 context: Effect(d, _ => ..) -> (d, rc => ..)");
                }
            }
            if (ctxName is not null) { converted[lambda] = ctxName; idents.Add(ctxName); }
            return ctxName;
        }
        // A null check of the service in an effect body: the body takes its
        // resolution context here, and pass 2 hoists the resolving service.
        foreach (var id in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (!services.ContainsKey(id.Identifier.ValueText)) continue;
            var isNullCheck = id.Parent switch
            {
                BinaryExpressionSyntax be when (be.IsKind(SyntaxKind.EqualsExpression) || be.IsKind(SyntaxKind.NotEqualsExpression))
                    && be.Left == id && be.Right.IsKind(SyntaxKind.NullLiteralExpression) => true,
                IsPatternExpressionSyntax ip when ip.Expression == id => true,
                _ => false,
            };
            if (!isNullCheck) continue;
            var nl = id.Ancestors().TakeWhile(a => a != method).OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault();
            if (nl is null || IsBattlefieldRegistration(nl)) continue;
            CtxFor(nl);
        }
        foreach (var inv in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var lambda = inv.Ancestors().TakeWhile(a => a != method).OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault();
            if (lambda is null || IsBattlefieldRegistration(lambda)) continue;
            var (receiver, name) = inv.Expression switch
            {
                MemberAccessExpressionSyntax m => (m.Expression, m.Name.Identifier.ValueText),
                MemberBindingExpressionSyntax b when inv.Parent is ConditionalAccessExpressionSyntax c => (c.Expression, b.Name.Identifier.ValueText),
                _ => ((ExpressionSyntax?)null, ""),
            };
            var wraps = new List<(IdentifierNameSyntax Id, string Accessor, string Rule)>();
            if (receiver is IdentifierNameSyntax rid && services.TryGetValue(rid.Identifier.ValueText, out var racc))
            {
                if (anyCall.Contains(racc)) wraps.Add((rid, racc, "R2 game call"));
                else if (name.StartsWith("Register", StringComparison.Ordinal) || name.StartsWith("Add", StringComparison.Ordinal)) wraps.Add((rid, racc, "R1 register"));
            }
            var isRg = inv.Expression is MemberAccessExpressionSyntax { Expression: var on } && on.ToString().EndsWith("ResolvingGame", StringComparison.Ordinal);
            if (!isRg)
                foreach (var a in inv.ArgumentList.Arguments)
                    if (a.Expression is IdentifierNameSyntax aid && services.TryGetValue(aid.Identifier.ValueText, out var aacc)) wraps.Add((aid, aacc, "R3 passed on"));
            if (wraps.Count == 0) continue;

            var ctxName = CtxFor(lambda);
            if (ctxName is null)
            {
                manual.Add($"MANUAL {Path.GetFileName(file)}:{inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
                continue;
            }
            foreach (var (id, accessor, rule) in wraps)
            {
                edits[id.SpanStart] = (id.Span.End, $"{rg}.{accessor}({ctxName}, {id.Identifier.ValueText})");
                Count(rule);
                var conditional = id.Parent is ConditionalAccessExpressionSyntax ? "?." : id.Parent is MemberAccessExpressionSyntax ? "." : "arg";
                sites.Add($"SITE\t{Path.GetFileName(file)}\t{id.GetLocation().GetLineSpan().StartLinePosition.Line + 1}\t{rule}\t{accessor}\t{conditional}\t{method.ParameterList}");
            }
        }
    }
    return edits;
}

Dictionary<int, (int End, string Text)> PassTwo(string file, string text)
{
    var edits = new Dictionary<int, (int End, string Text)>();
    var r = CSharpSyntaxTree.ParseText(text).GetRoot();
    var rg = Rg(r);
    var eol = text.Contains("\r\n") ? "\r\n" : "\n";
    foreach (var method in r.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
    {
        var services = Services(method);
        if (services is null) continue;
        var hoisted = new HashSet<(AnonymousFunctionExpressionSyntax, string)>();
        foreach (var id in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (!services.TryGetValue(id.Identifier.ValueText, out var acc)) continue;
            var isNullCheck = id.Parent switch
            {
                BinaryExpressionSyntax be when (be.IsKind(SyntaxKind.EqualsExpression) || be.IsKind(SyntaxKind.NotEqualsExpression))
                    && be.Left == id && be.Right.IsKind(SyntaxKind.NullLiteralExpression) => true,
                IsPatternExpressionSyntax ip when ip.Expression == id => true,
                _ => false,
            };
            if (id.Parent is NameColonSyntax) continue;
            var inner = id.Ancestors().TakeWhile(a => a != method).OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault();
            if (inner is null || IsBattlefieldRegistration(inner)) continue;
            ParameterSyntax? CtxOf(AnonymousFunctionExpressionSyntax l) => Params(l)?.FirstOrDefault(p => IsCtxName(p.Identifier.ValueText));
            AnonymousFunctionExpressionSyntax lambda;
            if (CtxOf(inner) is not null)
            {
                // The effect body itself: only a null check needs the local.
                if (!isNullCheck) continue;
                lambda = inner;
            }
            else
            {
                // A lambda inside an effect body (an event handler that
                // unsubscribes itself, a callback): it reads the service the
                // enclosing effect body resolved, so the body hoists it.
                var outer = inner.Ancestors().TakeWhile(a => a != method).OfType<AnonymousFunctionExpressionSyntax>()
                    .TakeWhile(l => !IsBattlefieldRegistration(l))
                    .FirstOrDefault(l => CtxOf(l) is not null && l.Body is BlockSyntax);
                if (outer is null)
                {
                    if (isNullCheck) manual.Add($"MANUAL {Path.GetFileName(file)}:{id.GetLocation().GetLineSpan().StartLinePosition.Line + 1} (null check)");
                    continue;
                }
                lambda = outer;
            }
            var ctxP = CtxOf(lambda);
            if (ctxP is null || lambda.Body is not BlockSyntax block)
            {
                manual.Add($"MANUAL {Path.GetFileName(file)}:{id.GetLocation().GetLineSpan().StartLinePosition.Line + 1} (null check)");
                continue;
            }
            var svc = id.Identifier.ValueText;
            if (!hoisted.Add((lambda, svc))) continue;
            var local = svc + "InPlay";
            foreach (var use in block.DescendantNodes().OfType<IdentifierNameSyntax>().Where(u => u.Identifier.ValueText == svc))
            {
                if (use.Parent is NameColonSyntax) continue; // a named argument keeps its name
                if (use.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax wrap } }
                    && wrap.Expression.ToString().EndsWith("ResolvingGame." + acc, StringComparison.Ordinal)
                    && wrap.ArgumentList.Arguments.Count == 2 && wrap.ArgumentList.Arguments[1].Expression == use)
                    edits[wrap.SpanStart] = (wrap.Span.End, local);
                else
                    edits[use.SpanStart] = (use.Span.End, local);
            }
            var open = block.OpenBraceToken;
            var indent = block.Statements.Count > 0 ? block.Statements[0].GetLeadingTrivia().ToString().Split('\n').Last() : "    ";
            var decl = $"{eol}{indent}var {local} = {rg}.{acc}({ctxP.Identifier.ValueText}, {svc});";
            edits[open.Span.End] = edits.TryGetValue(open.Span.End, out var prior) && prior.End == open.Span.End
                ? (open.Span.End, prior.Text + decl)
                : (open.Span.End, decl);
            Count(isNullCheck ? "R5 null check: hoisted local" : "R5 nested lambda: hoisted local");
            sites.Add($"SITE\t{Path.GetFileName(file)}\t{id.GetLocation().GetLineSpan().StartLinePosition.Line + 1}\tR5 null check\t{acc}\tnull\t{method.ParameterList}");
        }
    }
    return edits;
}
