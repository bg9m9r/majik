using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod;

/// <summary>
/// One mechanical change, written as a small class: it looks at a parsed file
/// (with a semantic model when it asks for one) and, for every site it
/// recognises, either rewrites it or says why it left it alone. The runner
/// applies the edits, keeps everything else byte for byte, and reports.
/// </summary>
public abstract class Rewrite
{
    /// <summary>The name given to <c>--rewrite</c>: lower case, dashes.</summary>
    public abstract string Name { get; }

    /// <summary>One sentence: what is found and what it becomes.</summary>
    public abstract string Description { get; }

    /// <summary>
    /// A cheap text test: a file that cannot hold a site is not visited, so a
    /// rewrite over thousands of files binds only the few that may need it.
    /// </summary>
    public virtual bool MayApplyTo(string text) => true;

    /// <summary>
    /// Report every site of the file through <paramref name="file"/>: a
    /// <see cref="FileContext.Rewritten"/> for each one it changes and a
    /// <see cref="FileContext.Skipped"/> for each one it recognises and does
    /// not, with the reason. A site seen twice (a second run) must not be
    /// reported again: once rewritten it no longer matches.
    /// </summary>
    public abstract void Visit(FileContext file);
}

/// <summary>A change of text: <see cref="Span"/> becomes <see cref="Text"/>.</summary>
public readonly record struct Edit(TextSpan Span, string Text);

/// <summary>What a rewrite did with one site.</summary>
public enum SiteOutcome
{
    Rewritten,
    Skipped,
}

/// <summary>One site of one file, as the report lists it.</summary>
public sealed record SiteRecord(string File, int Line, SiteOutcome Outcome, string Note);

/// <summary>
/// The file a rewrite is visiting: its tree, a lazily built semantic model,
/// and the two ways to report a site. Edits are text edits over spans, so only
/// the nodes a rewrite names change; trivia, formatting and line endings
/// elsewhere are untouched.
/// </summary>
public sealed class FileContext
{
    private readonly Func<SemanticModel> _model;
    private readonly List<(SiteRecord Site, Edit[] Edits)> _sites = [];
    private SemanticModel? _built;

    internal FileContext(string relativePath, SyntaxTree tree, string eol, Func<SemanticModel> model)
    {
        RelativePath = relativePath;
        Tree = tree;
        Eol = eol;
        _model = model;
    }

    /// <summary>The path from the repository (or project) root, with forward slashes.</summary>
    public string RelativePath { get; }

    public SyntaxTree Tree { get; }

    public SyntaxNode Root => Tree.GetRoot();

    /// <summary>The line ending the file uses; replacement text with line breaks gets it.</summary>
    public string Eol { get; }

    /// <summary>
    /// The semantic model of this tree in a compilation of the whole project.
    /// Types the compilation cannot resolve (a package that is not referenced)
    /// come back as error types: test <see cref="ISymbol"/> results for null and
    /// <see cref="TypeKind.Error"/> and skip the site with a reason.
    /// </summary>
    public SemanticModel Model => _built ??= _model();

    internal IReadOnlyList<(SiteRecord Site, Edit[] Edits)> Sites => _sites;

    /// <summary>The edit that replaces a node's own text (its trivia stays).</summary>
    public static Edit Replace(SyntaxNode node, string text) => new(node.Span, text);

    /// <summary>The edit that replaces a token's own text (its trivia stays).</summary>
    public static Edit Replace(SyntaxToken token, string text) => new(token.Span, text);

    /// <summary>The edit that replaces an arbitrary span of the file.</summary>
    public static Edit Replace(TextSpan span, string text) => new(span, text);

    /// <summary>
    /// A site this rewrite changes. All of its edits are applied together or
    /// not at all: when one overlaps an edit another site made first, the whole
    /// site is reported as skipped (a second run picks it up). Edits identical
    /// to one already accepted (two sites that share a lambda to convert) are
    /// taken once.
    /// </summary>
    public void Rewritten(SyntaxNode site, string note, params Edit[] edits)
    {
        if (edits.Length == 0) throw new ArgumentException("a rewritten site needs at least one edit", nameof(edits));
        _sites.Add((new SiteRecord(RelativePath, LineOf(site), SiteOutcome.Rewritten, note), edits));
    }

    /// <summary>A site this rewrite recognises and leaves for a person, with the reason.</summary>
    public void Skipped(SyntaxNode site, string reason) =>
        _sites.Add((new SiteRecord(RelativePath, LineOf(site), SiteOutcome.Skipped, reason), []));

    /// <summary>
    /// Turns every site rewritten inside <paramref name="scope"/> into a skipped one: a rewrite that only learns
    /// after the fact (a method read is right only when every call is) takes its edits back.
    /// </summary>
    public void Retract(SyntaxNode scope, string reason)
    {
        for (var i = 0; i < _sites.Count; i++)
        {
            var (site, edits) = _sites[i];
            if (site.Outcome == SiteOutcome.Rewritten && edits.All(e => scope.Span.Contains(e.Span)))
                _sites[i] = (site with { Outcome = SiteOutcome.Skipped, Note = reason }, []);
        }
    }

    private int LineOf(SyntaxNode node) => Tree.GetLineSpan(node.Span).StartLinePosition.Line + 1;
}
