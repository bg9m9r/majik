using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4171 class guard. A "dies" or leaves-the-battlefield ability looks at the object as it
/// last existed on the battlefield (CR 603.6c, 603.10a, 700.4), not at the card in its new
/// zone, where a card can have other characteristics (Grist, the Hunger Tide is a creature
/// card in the graveyard and a planeswalker on the battlefield). A reader of a
/// <c>CardMovedEvent</c> that checks <c>FromZone == Battlefield</c> (or "dies") must read
/// types and subtypes through <c>e.LkiHasType</c> / <c>e.LkiHasSubtype</c>, never
/// <c>e.Card.HasType</c> / <c>HasSubtype</c> / <c>CardTypes</c> / <c>Subtypes</c>. A trigger
/// that fires for a card put into a zone "from anywhere" (CR 603.6c) reads the new-zone card
/// and is not a leaves-the-battlefield reader: list it below with its reason.
/// </summary>
[Trait("Category", "Guard")]
public sealed class DiesReadersUseLastKnownInformationGuardTests
{
    /// <summary>"file:line-text" fragments that may read the new-zone card, each with its reason.</summary>
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
    };

    private static readonly Regex PostMoveRead = new(
        @"\b(?<v>e|ev|evt|moved|cm|move)\.Card\.(HasType|HasSubtype|CardTypes|Subtypes)\b" +
        @"|\bCurrentTypes\.Has(Type|Subtype)\(\s*(?<v>e|ev|evt|moved|cm|move)\.Card\b", RegexOptions.Compiled);
    private static readonly Regex Battlefield = new(
        @"FromZone\s*(==|is)\s*(ZoneType\.)?Battlefield|FromZone\s*!=\s*(ZoneType\.)?Battlefield|\bdies\b|\bDies\b", RegexOptions.Compiled);

    private static string Here([CallerFilePath] string path = "") => path;

    [Fact]
    public void NoDiesOrLeavesTheBattlefieldReader_ReadsTheCardInItsNewZone()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Majik.Core"));
        Directory.Exists(root).Should().BeTrue();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = file[root.Length..].Replace((char)92, (char)47);
            if (rel.StartsWith("/obj/") || rel.StartsWith("/bin/")) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!PostMoveRead.IsMatch(lines[i]) || lines[i].TrimStart().StartsWith("//")) continue;
                var context = string.Join("\n", lines[Math.Max(0, i - 14)..(i + 1)]);
                if (!Battlefield.IsMatch(context)) continue;
                var key = $"{rel}: {lines[i].Trim()}";
                if (Exceptions.Keys.Any(k => key.Contains(k, StringComparison.Ordinal))) continue;
                offenders.Add(key);
            }
        }
        offenders.Should().BeEmpty("a dies / leaves-the-battlefield reader uses last-known information: e.LkiHasType / e.LkiHasSubtype (CR 603.10a)");
    }
}
