using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates.Templates.Misc;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// The edict class (CR 701.16): every instant and sorcery in the pool with
/// "each opponent / target player / target opponent sacrifices a(n) ..." in
/// its text, alone or as a mode, has its kind understood by <see cref="Edict"/>
/// (so the sacrificing player chooses among exactly that kind), or is listed
/// below with its kind. Real games: Majik.Core.Api.Tests EdictInAGameTests.
/// </summary>
public class EdictClassTests(ITestOutputHelper output)
{
    private static readonly Regex ClassWording = new(
        @"(?:each\s+opponent|target\s+player|target\s+opponent)\s+sacrifices\s+an?\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Spells of the class whose kind is not understood yet. Shrink-only.</summary>
    private static readonly string[] KindNotUnderstood =
    [
        // #3875: attacking/blocking, the greatest power or mana value, two permanents, a count.
        "Blessed Alliance",
        "Celestial Flare",
        "Consumed by Greed",
        "Crackling Doom",
        "Din of the Fireherd",
        "Dispense Justice",
        "Flare of Malice",
        "Gideon's Triumph",
        "Gix's Command",
        "Perilous Predicament",
        "Riveteers Charm",
        "Soul Shatter",
        "Structural Collapse",
        "Wing Shards",
    ];

    [Fact]
    public void EveryEdictSpell_HasItsKindUnderstood_OrIsListed()
    {
        var spells = new EmbeddedCardRepository().Search(null, false, int.MaxValue)
            .Where(c => c.TypeLine is { } tl && (tl.Contains("Instant") || tl.Contains("Sorcery")))
            .Where(c => c.OracleText is { } o && ClassWording.IsMatch(o))
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();

        var notUnderstood = spells
            .Where(c => c.OracleText!.Split('\n').Where(l => ClassWording.IsMatch(l)).Any(line => Edict.Parse(line) is null))
            .Select(c => c.Name).ToList();
        output.WriteLine($"EDICT class: {spells.Count} spells, {spells.Count - notUnderstood.Count} understood");
        foreach (var n in notUnderstood) output.WriteLine($"EDICT not understood: {n}");

        spells.Select(c => c.Name).Should().Contain(new[] { "Sheoldred's Edict", "Pick Your Poison", "Cruel Edict", "Diabolic Edict" });
        notUnderstood.Except(KindNotUnderstood).Should().BeEmpty("an edict spell's kind is understood, or it is listed");
        KindNotUnderstood.Except(notUnderstood).Should().BeEmpty("a spell whose kind is now understood leaves the list (shrink-only)");
    }

    [Theory]
    [InlineData("Each opponent sacrifices a nontoken creature of their choice.", "each opponent", "nontoken creature")]
    [InlineData("Each opponent sacrifices a creature with flying of their choice.", "each opponent", "creature with flying")]
    [InlineData("Target opponent sacrifices a creature or planeswalker of their choice.", "target opponent", "creature or planeswalker")]
    [InlineData("Target player sacrifices an artifact.", "target player", "artifact")]
    public void Parse_ReadsWhoAndTheKind(string text, string who, string kind)
    {
        Edict.Parse(text).Should().Be((who, kind));
    }

    [Fact]
    public void Parse_RefusesAKindItDoesNotUnderstand()
    {
        Edict.Parse("Each opponent sacrifices a creature with the greatest power among creatures they control.").Should().BeNull();
    }
}
