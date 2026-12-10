using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod.Rewrites;

/// <summary>Rule 707.2. A printed card may have a concrete construction type,
/// but a closure that travels with its abilities must accept any permanent.</summary>
public sealed class PermanentSource : Rewrite
{
    public override string Name => "permanent-source";
    public override string Description => "Capture a factory's permanent independently of its printed CLR type.";

    private static bool IsConcrete(ITypeSymbol? type) =>
        type?.ContainingNamespace?.ToDisplayString() == "Majik.Core.Cards" &&
        type.Name is "Creature" or "Artifact" or "Land" or "Enchantment" or "Planeswalker";

    public override void Visit(FileContext file)
    {
        var model = file.Model;
        var permanent = model.Compilation.GetTypeByMetadataName("Majik.Core.Cards.Permanent");
        if (permanent is null) return;
        // Source fields of handwritten effects and the constructor parameters
        // stored in them travel in the same object graph as compiler closures.
        foreach (var type in file.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            WidenSelfEffect(file, type);
            var stored = type.Members.OfType<FieldDeclarationSyntax>().Where(f =>
                f.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) && !f.Modifiers.Any(SyntaxKind.StaticKeyword)
                && IsConcrete(model.GetTypeInfo(f.Declaration.Type).Type)).ToList();
            foreach (var field in stored)
                Widen(file, field.Declaration.Type, permanent);
            foreach (var constructor in type.Members.OfType<ConstructorDeclarationSyntax>())
                foreach (var p in constructor.ParameterList.Parameters)
                    if (p.Type != null && IsConcrete(model.GetTypeInfo(p.Type).Type) &&
                        (stored.Count != 0 || CapturedParameter(file, p, constructor)))
                        Widen(file, p.Type, permanent);
        }
        foreach (var method in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => m.ExpressionBody != null))
            foreach (var p in method.ParameterList.Parameters)
                if (p.Type != null && IsConcrete(model.GetTypeInfo(p.Type).Type) && CapturedParameter(file, p, method))
                    Widen(file, p.Type, permanent);

        foreach (var method in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (method.Body is not { } body || !body.DescendantNodes().Any(IsFunction)) continue;
            var captured = model.AnalyzeDataFlow(body)?.Captured ?? [];
            var names = method.DescendantTokens().Select(t => t.ValueText).ToHashSet();
            foreach (var symbol in captured)
            {
                var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
                if (declaration?.FirstAncestorOrSelf<MethodDeclarationSyntax>() != method) continue;
                var type = symbol switch { IParameterSymbol p => p.Type, ILocalSymbol v => v.Type, _ => null };
                if (!IsConcrete(type)) continue;
                // A target selected at resolution is a different object. Only a
                // source from the construction scope travels with the ability.
                if (declaration.Ancestors().TakeWhile(n => n != method).Any(IsFunction)) continue;
                var typeName = permanent.ToMinimalDisplayString(model, declaration.SpanStart);
                if (declaration is ParameterSyntax { Type: { } parameterType })
                {
                    file.Rewritten(declaration, symbol.Name, FileContext.Replace(parameterType, typeName));
                    continue;
                }
                StatementSyntax? after = null;
                if (declaration is VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax local, Initializer: { } initial }
                    && local.Declaration.Variables.Count == 1 && local.Parent is BlockSyntax
                    && !initial.Value.IsKind(SyntaxKind.NullLiteralExpression))
                    after = local;
                else if (declaration is SingleVariableDesignationSyntax
                    && declaration.FirstAncestorOrSelf<IfStatementSyntax>() is { } guard
                    && guard.Condition is IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax }
                    && guard.Parent is BlockSyntax)
                    after = guard;
                if (after is null || body.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a =>
                    a.Left is IdentifierNameSyntax id && id.Identifier.ValueText == symbol.Name &&
                    SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol, symbol)))
                {
                    file.Skipped(declaration, "Review this pattern or mutable capture: " + symbol.Name);
                    continue;
                }
                var reads = body.DescendantNodes().OfType<IdentifierNameSyntax>()
                    .Where(n => n.Identifier.ValueText == symbol.Name && IsInsideFunction(n, method)
                        && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol, symbol)).ToList();
                if (reads.Count == 0) continue;
                var alias = "source";
                if (names.Contains(alias)) alias = "abilitySource";
                while (names.Contains(alias)) alias += "Card";
                names.Add(alias);
                var line = file.Tree.GetText().Lines.GetLineFromPosition(after.SpanStart);
                var indent = file.Tree.GetText().ToString(TextSpan.FromBounds(line.Start, after.SpanStart));
                if (indent.Any(c => !char.IsWhiteSpace(c)))
                {
                    file.Skipped(after, "Review inline construction: " + symbol.Name);
                    continue;
                }
                var edits = reads.Select(n => FileContext.Replace(n, alias)).ToList();
                edits.Add(new Edit(new TextSpan(after.Span.End, 0),
                    file.Eol + indent + typeName + " " + alias + " = " + symbol.Name + ";"));
                file.Rewritten(after, symbol.Name, edits.ToArray());
            }
        }
    }

    // A self-only static effect still applies when an artifact or a land is
    // the copy. Leave P/T arithmetic on creature rows and dispatch keyword
    // changes through the common characteristics row.
    private static void WidenSelfEffect(FileContext file, ClassDeclarationSyntax type)
    {
        var methods = type.Members.OfType<MethodDeclarationSyntax>().ToList();
        if (type.BaseList?.Types.Any(b => b.Type.ToString() == "StaticAbilityEffect") != true) return;
        var applies = methods.Where(m => m.Identifier.Text == "AppliesTo").ToList();
        if (applies.Count != 1 || applies[0].ExpressionBody?.Expression is not InvocationExpressionSyntax call
            || call.Expression.ToString() != "ReferenceEquals") return;

        void Forward(MethodDeclarationSyntax m, string baseType)
        {
            var p = m.ParameterList.Parameters.Single();
            var prefix = file.Tree.GetText().Lines.GetLineFromPosition(m.SpanStart);
            var indent = file.Tree.GetText().ToString(TextSpan.FromBounds(prefix.Start, m.SpanStart));
            var signature = m.Modifiers.ToString() + " " + m.ReturnType + " " + m.Identifier + m.ParameterList;
            var forward = signature + " => " + m.Identifier + "((" + baseType + ")" + p.Identifier + ");";
            file.Rewritten(m, "self effect on a copy",
                new Edit(new TextSpan(m.SpanStart, 0), forward + file.Eol + file.Eol + indent),
                FileContext.Replace(p.Type!, baseType));
        }
        Forward(applies[0], "Permanent");
        var apply = methods.Where(m => m.Identifier.Text == "Apply").ToList();
        if (apply.Count != 1) return;
        var arg = apply[0].ParameterList.Parameters.Single().Identifier.Text;
        var uses = apply[0].DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(id => id.Identifier.Text == arg).ToList();
        if (uses.Count > 0 && uses.All(id => id.Parent is MemberAccessExpressionSyntax member
            && member.Expression == id && member.Name.Identifier.Text == "Keywords"))
            Forward(apply[0], "PermanentCharacteristics");
    }

    private static void Widen(FileContext file, TypeSyntax type, INamedTypeSymbol permanent) =>
        file.Rewritten(type, "stored source", FileContext.Replace(type,
            permanent.ToMinimalDisplayString(file.Model, type.SpanStart)));

    private static bool CapturedParameter(FileContext file, ParameterSyntax p, SyntaxNode scope) =>
        scope.DescendantNodes().OfType<IdentifierNameSyntax>().Any(id =>
            id.Identifier.ValueText == p.Identifier.ValueText && IsInsideFunction(id, scope) &&
            SymbolEqualityComparer.Default.Equals(file.Model.GetSymbolInfo(id).Symbol, file.Model.GetDeclaredSymbol(p)));

    private static bool IsFunction(SyntaxNode n) =>
        n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax;

    private static bool IsInsideFunction(SyntaxNode n, SyntaxNode method) =>
        n.Ancestors().TakeWhile(a => a != method).Any(IsFunction);
}
