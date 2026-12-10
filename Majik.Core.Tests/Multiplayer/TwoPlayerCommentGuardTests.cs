using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4818 — three to five players are legal, so a comment in card code may not
/// excuse a shortcut with "this is right with two players". A comment block that
/// speaks of a two-player game names the open issue that tracks it.
/// </summary>
[Trait("Category", "Guard")]
public sealed class TwoPlayerCommentGuardTests
{
    private static readonly Regex TwoPlayers = new(
        @"\b(two[- ]player|2[- ]player|1v1|heads[- ]up)\b|single[- ]opponent game",
        RegexOptions.IgnoreCase);

    private static readonly Regex Issue = new(@"Majik-Gaming/majik#\d+");

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void ACardComment_AboutATwoPlayerGame_NamesItsIssue()
    {
        var cardData = Path.GetFullPath(Path.Combine(Here(), "..", "..", "Majik.Core", "CardData"));
        var files = Directory.GetFiles(cardData, "*.cs", SearchOption.AllDirectories);
        files.Should().NotBeEmpty();

        var unlinked = files.SelectMany(file => Unlinked(File.ReadAllLines(file))
            .Select(line => $"{Path.GetRelativePath(cardData, file)}:{line}"));

        unlinked.Should().BeEmpty(
            "card code works at any number of seats; fix the shortcut or link the open issue in the same comment");
    }

    [Fact]
    public void TheGuard_ReadsACommentBlockAsOne()
    {
        Unlinked(["// exact in a 2-player game."]).Should().Equal(1);
        Unlinked(["/// exact for 1v1", "/// (Majik-Gaming/majik#1)."]).Should().BeEmpty();
        Unlinked(["// two-player only", "var x = 1;", "// Majik-Gaming/majik#1"]).Should().Equal(1);
    }

    // The first line of every comment block that needs a link and has none.
    private static IEnumerable<int> Unlinked(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("//")) continue;
            var start = i;
            var block = lines[i][lines[i].IndexOf("//", StringComparison.Ordinal)..];
            while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith("//", StringComparison.Ordinal))
                block += " " + lines[++i].TrimStart().TrimStart('/');

            if (TwoPlayers.IsMatch(block) && !Issue.IsMatch(block)) yield return start + 1;
        }
    }
}
