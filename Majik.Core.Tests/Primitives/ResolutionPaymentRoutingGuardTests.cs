using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #4247 — the class of payments made while a spell or ability resolves
/// (CR 118.3, 605.3a): ward ("counter it unless that player pays …",
/// CR 702.21a), "counter target spell unless its controller pays / discards",
/// "sacrifice this unless you pay / discard". Every one goes through the one
/// resolution payment (<see cref="Majik.Core.Primitives.ResolutionPayment"/>),
/// which asks the payer on their own seat whether to pay, then which
/// permanents or cards a non-mana part uses (the shared cost prompt), and
/// applies the consequence when it is not paid.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ResolutionPaymentRoutingGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Printed wording of a payment asked at resolution.</summary>
    private static readonly Regex PaymentWording = new(
        @"\bWard\b|unless (?:that player|its controller|you|they|that spell's controller|its owner|any player|an opponent|that creature's controller|that permanent's controller)[^.]*?\b(?:pays?|discards?|sacrifices?|exiles?|reveals?|returns?|removes?|taps?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A factory that pays through the shared path.</summary>
    private static readonly Regex Routed = new(
        @"ResolutionPayment\.|PayUnlessCounterRider\s*\.|UpkeepPayUnlessConsequence\.|WardTriggerWiring\.Attach|GrantedAbility\.Ward\(|TryPay\w*Async",
        RegexOptions.CultureInvariant);

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    /// <summary>Implemented cards whose resolution payment does not go through
    /// the shared path, with the reason. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotRouted = new(StringComparer.Ordinal)
    {
        ["Sleep-Cursed Faerie"] = "#4271: its ward is a keyword marker only; no ward trigger is attached",
        ["Combat Research"] = "#4271: the ward it grants is a keyword marker only",
        ["Hall of Storm Giants"] = "#4271: the animated land's ward is a keyword marker only",
        ["Lavaspur Boots"] = "#4271: the ward it grants is a keyword marker only",
        ["Static Prison"] = "pays {E}: nothing to choose; asked yes/no on the controller's own seat",
        ["Abuelo, Ancestral Echo"] = "#4271: ward {2} is a keyword marker only",
        ["Cackling Prowler"] = "#4271: ward {2} is a keyword marker only",
        ["Spinewoods Armadillo"] = "#4271: ward {3} is a keyword marker only",
        ["Voja, Jaws of the Conclave"] = "#4271: ward {3} is a keyword marker only",
        ["Steamcore Scholar"] = "#4282: \"unless you discard an instant or sorcery card or a creature card with flying\" picks the card itself",
        ["Bandit's Talent"] = "#4282: \"unless they discard a nonland card\" picks the card itself",
    };

    private static readonly Lazy<HashSet<string>> Inventory =
        new(() => new HashSet<string>(ImplementedWithPaymentWording(), StringComparer.Ordinal));

    public static IReadOnlyList<string> ImplementedWithPaymentWording() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => e.OracleText is { } o && PaymentWording.IsMatch(Reminder.Replace(o.Replace("\r", ""), "")))
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void EveryImplementedResolutionPayment_GoesThroughTheSharedPath_OrIsListed()
    {
        var names = ImplementedWithPaymentWording();
        names.Should().HaveCountGreaterThan(30, "Mana Leak, Spell Pierce, ward, Reality Smasher and more");
        var sources = FactorySources();

        var notRouted = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!sources.TryGetValue(name, out var code) || !Routed.IsMatch(code)) notRouted.Add(name);
        }

        notRouted.Should().BeSubsetOf(NotRouted.Keys,
            "a payment asked while a spell or ability resolves goes through ResolutionPayment (which asks the payer which permanent or card), or is listed with its reason");
        NotRouted.Keys.Should().BeSubsetOf(notRouted, "a listed card that now uses the shared path must be removed from the list");
    }

    [Theory]
    [InlineData("Mana Leak")]
    [InlineData("Reality Smasher")]
    [InlineData("Sedgemoor Witch")]
    [InlineData("Amalia Benavides Aguirre")]
    [InlineData("Solitary Confinement")]
    public void TheInventory_FindsTheKnownCards_AndTheyAreRouted(string name)
    {
        ImplementedWithPaymentWording().Should().Contain(name);
        FactorySources().TryGetValue(name, out var code).Should().BeTrue();
        Routed.IsMatch(code!).Should().BeTrue($"{name} pays through ResolutionPayment");
    }

    /// <summary>Only the shared path asks "do you pay?": a bespoke prompt
    /// would skip the choice of which permanent or card. Both ways of asking
    /// are found: the agent's method, and (#4979) the decision asked natively,
    /// which the adapter hands to that method.</summary>
    [Fact]
    public void OnlyTheSharedPath_AsksWhetherToPay()
    {
        var callers = new[] { "Majik.Core", "Majik.Core.Api" }
            .SelectMany(p => Directory.GetFiles(Path.Combine(RepoRoot(), p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => AsksWhetherToPay(Path.GetRelativePath(RepoRoot(), f).Replace('\\', '/'), File.ReadAllText(f)))
            .Select(f => Path.GetFileName(f))
            .ToList();
        callers.Should().BeEquivalentTo(new[] { "ResolutionPayment.cs" });
    }

    private static bool AsksWhetherToPay(string file, string source)
    {
        var code = StripComments(source);
        // The question as a decision. The channel's own files declare the
        // reason and route it (#4609); they ask nothing. An entry batch reads
        // the reason to show the answer to the event's later choosers (CR 101.4b).
        if (file is not ("Majik.Core/Decisions/Decision.cs" or "Majik.Core/Decisions/ChannelAgent.cs"
                or "Majik.Core/Decisions/AgentDecider.cs" or "Majik.Core/Decisions/ChoiceDecisions.cs"
                or "Majik.Core/Services/EntryBatch.cs")
            && Regex.IsMatch(code, @"DecisionReason\.PayCost\b"))
        {
            return true;
        }
        // The agent's method. The adapter hands the payer's agent a question
        // asked elsewhere (found where it is asked, above or here), and the
        // replay agents pass a call on to the agent they record.
        if (file == "Majik.Core/Decisions/AgentDecider.cs" || file.StartsWith("Majik.Core.Api/BotReplay/", StringComparison.Ordinal))
            return false;
        // #4610 — an agent's own ChooseToPayAsync that forwards to the shared
        // baseline answer is the question being answered, not asked. Only that
        // whole expression body is set aside.
        code = Regex.Replace(
            code, @"Task<bool>\s+ChooseToPayAsync\([^)]*\)\s*=>\s*BaselineAnswers\.ChooseToPayAsync\(", string.Empty);
        return Regex.IsMatch(code, @"\.ChooseToPayAsync\(");
    }

    [Theory]
    [InlineData("await agent.ChooseToPayAsync(game, offer, ct);", true)]
    [InlineData("await decisions.Ask(new YesNo(p, new DecisionContext(DecisionReason.PayCost)) { Offer = offer });", true)]
    [InlineData("var cx = new DecisionContext(Majik.Core.Decisions.DecisionReason.PayCost, q);", true)]
    [InlineData("await decisions.Ask(new YesNo(p, new DecisionContext(DecisionReason.May)));", false)]
    public void TheAskScan_FindsAPlantedViolation(string statement, bool asks) =>
        AsksWhetherToPay("Majik.Core/Effects/Planted.cs", $"class C {{ async void M() {{ {statement} }} }}")
            .Should().Be(asks);

    private static Dictionary<string, string> FactorySources()
    {
        // A card's code: its factory ([CardName]) and any card-data file that
        // names it in a string (a bespoke spell template such as Dazzling Denial's).
        var dir = Path.Combine(RepoRoot(), "Majik.Core", "CardData");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            var code = StripComments(File.ReadAllText(file));
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(code, @"\[CardName\(""([^""]+)""\)\]|""([^""\r\n]{3,60})"""))
            {
                if (m.Groups[1].Success) names.Add(m.Groups[1].Value);
                else if (Inventory.Value.Contains(m.Groups[2].Value)) names.Add(m.Groups[2].Value);
            }
            foreach (var name in names)
                map[name] = map.TryGetValue(name, out var prior) ? prior + code : code;
        }
        return map;
    }

    private static string StripComments(string code) =>
        Regex.Replace(code, @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output.");
    }
}
