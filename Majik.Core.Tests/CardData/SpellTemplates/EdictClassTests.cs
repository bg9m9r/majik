using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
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
[Trait("Category", "Guard")]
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
        "Gideon's Triumph",
        "Gix's Command",
        "Perilous Predicament",
        "Riveteers Charm",
        "Structural Collapse",
        "Wing Shards",
    ];

    [Fact]
    public void EveryEdictSpell_HasItsKindUnderstood_OrIsListed()
    {
        var spells = new EmbeddedCardRepository().Search(null, false, int.MaxValue)
            .Where(c => c.TypeLine is { } tl && (tl.Contains("Instant") || tl.Contains("Sorcery")))
            .Where(c => c.OracleText is { } o && ClassWording.IsMatch(o))
            .Where(c => !RefreshedCards.IsRefused(c))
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

    /// <summary>Spells bound for their edict alone with more printed text
    /// that the binding drops (#3538): the shapes the edict templates bound
    /// before #3876. Shrink-only: a spell leaves when it is bound fully or not
    /// at all. No other spell is bound with text left over.</summary>
    private static readonly string[] BoundWithTextLeftOver =
    [
        // #3538: the edict is bound and the rest of the text is dropped (Flare of Malice and
        // Gideon's Triumph restored: castable before #3876).
        "Consumed by Greed",
        "Consuming Vapors",
        "Cornered by Black Mages",
        "Crackling Doom",
        "Cruel Ultimatum",
        "Dark Intimations",
        "Devour Flesh",
        "Din of the Fireherd",
        "Exile into Darkness",
        "Extract a Confession",
        "Flare of Malice",
        "Foul-Tongue Invocation",
        "Geth's Verdict",
        "Gideon's Triumph",
        "Grave Exchange",
        "Invoke Despair",
        "Liliana's Triumph",
        "Sudden Edict",
        "To the Slaughter",
        "Tribute to Hunger",
        "Twisted Justice",
        "Undercity's Embrace",
        "Vona's Hunger",
        "Vraska's Fall",
        "Warren Weirding",
    ];

    [Fact]
    public void AnEdictSpell_IsBoundFully_OrIsListed()
    {
        var spells = new EmbeddedCardRepository().Search(null, false, int.MaxValue)
            .Where(c => c.TypeLine is { } tl && (tl.Contains("Instant") || tl.Contains("Sorcery")))
            .Where(c => c.OracleText is { } o && ClassWording.IsMatch(o) && !o.Contains('•'))
            .Where(c => !RefreshedCards.IsRefused(c))
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();

        var partial = spells
            // A spell with its own definition is not bound by the edict templates.
            .Where(c => !NamedSpellDefinitions.TryGet(c.Name, out _))
            .Where(c => (Edict.ToBind(c.OracleText, targeted: true) ?? Edict.ToBind(c.OracleText, targeted: false)) is not null
                && !Edict.IsWhole(c.OracleText))
            .Select(c => c.Name).ToList();
        foreach (var n in partial) output.WriteLine($"EDICT bound with text left over: {n}");

        partial.Except(BoundWithTextLeftOver).Should().BeEmpty("a spell is bound fully or not castable");
        BoundWithTextLeftOver.Except(partial).Should().BeEmpty("a spell no longer bound in part leaves the list (shrink-only)");
        partial.Should().NotContain(new[] { "Self-Inflicted Wound", "Abzan Advantage" },
            "their text after the edict (loses 2 life; bolster 1) is not dropped");
    }

    [Theory]
    [InlineData("Target player sacrifices an artifact.", true)]
    [InlineData("Each opponent sacrifices a creature of their choice. (Reminder.)", true)]
    [InlineData("Target opponent sacrifices a green or white creature of their choice and loses 2 life.", false)]
    [InlineData("Target player sacrifices an enchantment. Bolster 1.", false)]
    public void IsWhole_IsTheEdictAndNothingElse(string text, bool whole) =>
        Edict.IsWhole(text).Should().Be(whole);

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
