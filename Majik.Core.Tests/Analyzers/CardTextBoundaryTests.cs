using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// L7 (#5377, line-shape proof design 6.1) - what MJKB12 (<see cref="CardTextReferenceAnalyzer"/>) stands on: the reader's
/// namespace and the game path's both exist (the rule reports nothing for a namespace it cannot find), and no game-path file
/// names the reader in its source. The count is zero and there is no baseline.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CardTextBoundaryTests
{
    /// <summary>The rule reports nothing when the namespace is missing, so a rename would lift it silently; the real
    /// namespace and the game path it guards both exist in the engine.</summary>
    [Fact]
    public void TheReadersNamespace_AndTheGamePath_ExistInTheEngine()
    {
        var types = typeof(Majik.Core.Cards.Card).Assembly.GetTypes();
        types.Count(t => t.Namespace == CardTextReferenceAnalyzer.Namespace).Should().BeGreaterThan(5);
        foreach (var path in CardTextReferenceAnalyzer.GamePath)
        {
            types.Should().Contain(t => t.Namespace != null && (t.Namespace == path || t.Namespace.StartsWith(path + ".", StringComparison.Ordinal)),
                $"{path} is a namespace of Majik.Core");
        }
    }

    /// <summary>The rule works from the declarations in each file, so the namespace is the folder's: no file under
    /// <c>CardText</c> declares a game-path namespace, and the engine's game-path files never name the reader (the build
    /// enforces that; this reads the source as a second look, with comments left out).</summary>
    [Fact]
    public void NoGamePathFile_NamesTheReader_InTheSource()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Majik.sln"))) root = root.Parent;
        var core = Path.Combine(root!.FullName, "Majik.Core");
        var comment = new System.Text.RegularExpressions.Regex(@"//.*$", System.Text.RegularExpressions.RegexOptions.Multiline);

        var offenders = Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => CardTextReferenceAnalyzer.GamePath.Any(p => File.ReadAllText(f).Contains("namespace " + p, StringComparison.Ordinal)))
            .Where(f => comment.Replace(File.ReadAllText(f), "").Contains(CardTextReferenceAnalyzer.Namespace, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(core, f).Replace('\\', '/'))
            .ToList();

        offenders.Should().BeEmpty("no game-path file refers to Majik.Core.CardText");
    }
}
