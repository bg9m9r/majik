using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4432, CR 707.2 — a copy of a creature has its characteristic-defining
/// power and toughness. Every token spec built from a creature's printed power
/// also takes its <c>DefinedPowerToughness</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class CopyTokensKeepTheDefinitionGuardTests
{
    private static readonly Regex CopiedPower = new(@"\bPower:\s*[^,\n]*\.BasePower\b", RegexOptions.Compiled);

    private static string Here([CallerFilePath] string path = "") => path;

    [Fact]
    public void EveryTokenSpecCopyingPrintedPower_CopiesTheDefinitionToo()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Majik.Core"));
        Directory.Exists(root).Should().BeTrue();
        var found = 0;
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = file[root.Length..].Replace((char)92, (char)47);
            if (rel.StartsWith("/obj/") || rel.StartsWith("/bin/")) continue;
            var text = File.ReadAllText(file);
            foreach (Match match in CopiedPower.Matches(text))
            {
                found++;
                if (!ArgumentList(text, match.Index).Contains("DefinedPowerToughness:"))
                    offenders.Add(rel);
            }
        }

        found.Should().Be(0, "a copy token is made by TokenFactory.CreateCopies alone, which takes the definition from the copied permanent (CR 707.2, #3703)");
        offenders.Should().BeEmpty("a token copy without the definition is a 0/0 (CR 707.2)");
    }

    /// <summary>The parenthesised argument list around <paramref name="index"/>.</summary>
    private static string ArgumentList(string text, int index)
    {
        var start = index;
        for (var depth = 0; start > 0; start--)
        {
            if (text[start] == ')') depth++;
            else if (text[start] == '(' && depth-- == 0) break;
        }

        var end = start + 1;
        for (var depth = 0; end < text.Length; end++)
        {
            if (text[end] == '(') depth++;
            else if (text[end] == ')' && depth-- == 0) break;
        }

        return text[start..end];
    }
}
