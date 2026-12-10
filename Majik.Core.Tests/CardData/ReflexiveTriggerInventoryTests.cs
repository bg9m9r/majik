using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Guard for the class of reflexive triggers (CR 603.12): "[You may] do X.
/// When you do, Y" and "When ... this way, Y". The inventory comes from the
/// card data, reminder text removed. Every implemented card with the wording
/// builds its "when" part with <see cref="Majik.Core.Abilities.ReflexiveTrigger"/>
/// (a separate trigger on the stack, with its own targets), or is on the
/// shrink-only <see cref="NotConverted"/> list with the reason. The negative
/// guard: "If you do" is not a reflexive trigger (CR 608.2c), and no card
/// whose only such wording is "if you do" may use the helper.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ReflexiveTriggerInventoryTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    private static readonly Regex Reflexive = new(
        @"\bwhen you do\b|\bwhen\b[^.]{0,120}?\bthis way,",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex IfYouDo = new(@"\bif you do\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Implemented cards with the wording that do not use the helper
    /// yet. Shrink-only: remove a name when its factory is converted.</summary>
    private static readonly Dictionary<string, string> NotConverted = new(StringComparer.Ordinal)
    {
        ["Guide of Souls"] = "the factory implements other text; the attack trigger with the reflexive counters is not built (issue to re-implement the card)",
    };

    private static string Text(string oracle) => Reminder.Replace(oracle.Replace("\r", ""), "");

    private static IReadOnlyList<(string Name, string Text)> Implemented() =>
        Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => e.OracleText is not null && Repo.IsImplemented(e.Name))
            .Select(e => (e.Name, Text(e.OracleText!)))
            .ToList();

    private static readonly Lazy<Dictionary<string, string>> FactorySources = new(() =>
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        dir.Should().NotBeNull("the guard reads the factories' source");
        var byName = new Dictionary<string, string>(StringComparer.Ordinal);
        // [CardName("…")], or [CardName(CardName)] with const string CardName = "…".
        var attr = new Regex(@"\[CardName\(""((?:[^""\\]|\\.)*)""\)\]|const string CardName = ""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(dir!.FullName, "Majik.Core", "CardData", "Factories"), "*.cs", SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(path);
            foreach (Match m in attr.Matches(source))
                byName[Regex.Unescape(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)] = source;
        }
        return byName;
    });

    private static bool UsesHelper(string name) =>
        FactorySources.Value.TryGetValue(name, out var source) && CallsHelper(source);

    /// <summary>Comments (line, block and XML doc) and string literals, removed
    /// before looking for a call.</summary>
    private static readonly Regex CommentsAndStrings = new(
        @"//[^\n]*|/\*.*?\*/|@""(?:[^""]|"""")*""|""(?:[^""\\\n]|\\.)*""",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    // #4927: an exert's linked "When you do" (CR 701.43d, 607.2h) is built by
    // ExertAsItAttacksAbility, which makes it with ReflexiveTrigger.Create as
    // the optional cost is paid.
    private static readonly Regex HelperCall = new(
        @"\bReflexiveTrigger\s*\.\s*(?:WhenYouDoAsync|Create|FireAsync)\s*\(|\bnew\s+(?:[A-Za-z.]+\.)?ExertAsItAttacksAbility\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>Whether <paramref name="source"/> calls the helper: a call to
    /// <c>ReflexiveTrigger.WhenYouDoAsync</c>, <c>Create</c> or <c>FireAsync</c>
    /// in code, not a mention in a comment or a string.</summary>
    internal static bool CallsHelper(string source) =>
        HelperCall.IsMatch(CommentsAndStrings.Replace(source, " "));

    [Theory]
    [InlineData("await ReflexiveTrigger.WhenYouDoAsync(rc, c, may: true);", true)]
    [InlineData("var t = ReflexiveTrigger.Create(src, c, \"d\", effects);", true)]
    [InlineData("await ReflexiveTrigger.FireAsync(t, rc);", true)]
    [InlineData("card.AddAbility(new ExertAsItAttacksAbility(card, owner, WhenYouDo, whenYouDo: effects));", true)]
    [InlineData("/// <see cref=\"ExertAsItAttacksAbility\"/> asks as it attacks", false)]
    [InlineData("// built with ReflexiveTrigger.WhenYouDoAsync(rc, ...) later", false)]
    [InlineData("/// <see cref=\"ReflexiveTrigger.Create\"/> builds it", false)]
    [InlineData("/* ReflexiveTrigger.FireAsync(t, rc) */ var x = 1;", false)]
    [InlineData("var s = \"ReflexiveTrigger.Create(\";", false)]
    [InlineData("using static Majik.Core.Abilities.ReflexiveTrigger.Nothing;", false)]
    public void TheGuard_CountsACall_NotAMention(string source, bool expected) =>
        CallsHelper(source).Should().Be(expected);

    [Fact]
    public void EveryImplementedReflexiveCard_UsesTheHelper_OrIsListed()
    {
        var reflexive = Implemented().Where(c => Reflexive.IsMatch(c.Text)).Select(c => c.Name).ToList();
        reflexive.Should().Contain(["Grist, the Hunger Tide", "Sorin, Imperious Bloodlord", "Cabal Therapist", "Cabaretti Courtyard"]);

        var unconverted = reflexive.Where(n => !UsesHelper(n)).ToHashSet();
        unconverted.Should().BeSubsetOf(NotConverted.Keys,
            "an implemented card with \"when you do\" / \"when ... this way\" builds its trigger with ReflexiveTrigger (CR 603.12), or is listed with the reason (shrink-only)");
        NotConverted.Keys.Should().BeSubsetOf(unconverted, "a listed card that now uses the helper, or is no longer implemented with the wording, must be removed from the list");
    }

    [Fact]
    public void IfYouDo_IsNotAReflexiveTrigger()
    {
        var ifYouDoOnly = Implemented()
            .Where(c => IfYouDo.IsMatch(c.Text) && !Reflexive.IsMatch(c.Text))
            .Select(c => c.Name)
            .ToList();
        ifYouDoOnly.Should().NotBeEmpty("the pool has many \"if you do\" cards");

        ifYouDoOnly.Where(UsesHelper).Should().BeEmpty(
            "\"if you do\" is part of the same instruction (CR 608.2c), not a reflexive trigger");
    }
}
