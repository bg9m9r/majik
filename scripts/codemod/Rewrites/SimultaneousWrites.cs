using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod.Rewrites;

public sealed class SimultaneousWrites : Rewrite
{
    public override string Name => "simultaneous-writes";
    public override string Description => "Open a layer checkpoint around the member writes of a group.";
    public override bool MayApplyTo(string text) => GroupWrites.MayWrite(text);

    public override void Visit(FileContext file)
    {
        foreach (var loop in GroupWrites.OutsideCheckpoint(file.Root, file.RelativePath))
        {
            var service = ServiceAt(file, loop);
            if (service == null)
            {
                file.Skipped(loop, "choose the game of this instruction");
                continue;
            }
            var line = file.Tree.GetText().Lines.GetLineFromPosition(loop.SpanStart);
            var indent = line.ToString()[..(loop.SpanStart - line.Start)];
            if (indent.Trim().Length != 0 || loop.DescendantNodes().OfType<AwaitExpressionSyntax>().Any())
            {
                file.Skipped(loop, "review the instruction boundary");
                continue;
            }
            var fx = file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Any(u => u.Name?.ToString() == "Majik.Core.Primitives") ? "Fx" : "Majik.Core.Primitives.Fx";
            var endOfBlock = loop.Parent is BlockSyntax block && block.Statements.Last() == loop;
            if (endOfBlock)
                file.Rewritten(loop, service, new Edit(new TextSpan(loop.SpanStart, 0),
                    $"using var change = {fx}.ChangeTogether({service});{file.Eol}{indent}"));
            else
                file.Rewritten(loop, service, FileContext.Replace(loop,
                    $"using ({fx}.ChangeTogether({service})){file.Eol}{indent}{{{file.Eol}{indent}    "
                    + loop.ToString().Replace(file.Eol, file.Eol + "    ").Replace("    " + file.Eol, file.Eol)
                    + $"{file.Eol}{indent}}}"));
        }
    }

    private static string? ServiceAt(FileContext file, SyntaxNode loop)
    {
        var symbols = file.Model.LookupSymbols(loop.SpanStart)
            .Where(s => s is ILocalSymbol or IParameterSymbol or IFieldSymbol)
            .Where(s => s is not ILocalSymbol || s.Locations.Any(l => l.SourceSpan.Start < loop.SpanStart))
            .OrderByDescending(s => s.Locations.FirstOrDefault()?.SourceSpan.Start).ToArray();
        string? Find(string type) => symbols.FirstOrDefault(s =>
            (s switch { ILocalSymbol l => l.Type, IParameterSymbol p => p.Type, IFieldSymbol f => f.Type, _ => null })
                ?.ToDisplayString().TrimEnd('?') == type)?.Name;
        var service = Find("Majik.Core.Effects.ContinuousEffectsService");
        var context = Find("Majik.Core.Abilities.ResolutionContext");
        if (context != null) return context;
        if (service != null) return service;
        if (Find("Majik.Core.Players.Player") is { } player) return player;
        if (Find("Majik.Core.Cards.Permanent") is { } permanent) return permanent;
        return null;
    }
}
