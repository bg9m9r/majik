using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3683 — auto-pay never uses a mana ability whose cost sacrifices or
/// discards, so "can auto-pay pay this?" (<c>TryAutoSelectSources</c>,
/// <c>CanAfford</c>) is the wrong question for an offer or a refusal: a cost
/// only a Treasure can pay must still be offered, and the player names the
/// Treasure. Every engine call site of the affordability helpers is listed
/// here with its role; a new call site fails this test until it is
/// classified, and an offer or refusal check must use an any-source helper
/// (<c>CanProduce</c>, <c>CanPayWithAnySource</c>, <c>TrySelectSourcesAllowing</c>).
/// </summary>
public sealed class ManaAffordabilityCallSiteGuardTests
{
    private const string AutoPay = "auto-pay: choosing sources for an empty answer, or the prompt's AutoPayAvailable flag";
    private const string AnySource = "offer or refusal: may any source pay (the player names a sacrifice source)";
    private const string BotNames = "bot: names a source made to be spent for mana";

    private static readonly Dictionary<(string File, string Call), (int Count, string Role)> Expected = new()
    {
        [("Majik.Core/Combat/CombatFlow.cs", "CanProduce")] = (1, AnySource),                       // attack tax: ask the question
        [("Majik.Core/Costs/ActivationMana.cs", "TryAutoSelectSources")] = (6, AutoPay),  // incl. an empty answer that names Phyrexian pips to pay with life (#3885)
        [("Majik.Core/Costs/ActivationMana.cs", "TrySelectSourcesAllowing")] = (3, AnySource),     // prompt or no prompt; CanProduce; an empty answer when only a sacrifice source pays (#3916)
        [("Majik.Core/Costs/ManaPaymentOptions.cs", "TryAutoSelectSources")] = (2, AutoPay),      // #3885: whether auto-pay pays a Phyrexian cost with no life (a person names life pips); #4075: what auto-pay will pay beyond tapping, said before paying
        [("Majik.Core/Players/Agents/BotLifePolicy.cs", "TryAutoSelectSources")] = (1, AutoPay),  // #3885: the Phyrexian life the bot's payment would need
        [("Majik.Core/Costs/ManaPaymentOptions.cs", "TrySelectSourcesAllowing")] = (4, AnySource), // #3916: why auto-pay is unavailable (a sacrifice source, the last life #4023, restricted mana, the source the cost spends)
        [("Majik.Core/Costs/ManaPaymentCostedSources.cs", "TryAutoSelectSources")] = (1, AutoPay),          // #4023: does auto-pay decline only for the last life?
        [("Majik.Core/Costs/ManaPaymentCostedSources.cs", "TrySelectSourcesAllowing")] = (1, AnySource),   // #4023: ... and do the last-life sources pay?
        [("Majik.Core/Game/SpellCastFlow.cs", "CanPayWithAnySource")] = (3, AnySource),            // escalate pre-check; a mana cost option is offered only when the total with it can be paid (#4015); #4860: whether the rest after a delve, improvise or convoke choice can be paid without the permanents it taps (any source, as the offer counts: a bot names a Lotus Bloom)
        [("Majik.Core/Primitives/ResolutionPayment.cs", "CanPayWithAnySource")] = (1, AnySource),  // a payment during resolution: ask only when payable (#3952)
        [("Majik.Core/Primitives/ResolutionPayment.cs", "TryAutoSelectSources")] = (1, AutoPay),   // no card to name the prompt after: auto-pay
        [("Majik.Core/Game/TurnDriver.cs", "CanAfford")] = (1, AutoPay),
        [("Majik.Core/Game/TurnDriver.cs", "TryAutoSelectSources")] = (3, AutoPay),          // cast; suspend's prompt flag and empty answer
        [("Majik.Core/Game/TurnDriver.cs", "TrySelectSourcesAllowing")] = (1, AnySource),          // activation stale-proposal check
        [("Majik.Core/Game/TurnDriver.cs", "CanPayWithAnySource")] = (2, AnySource),               // a mana cost option is offered only when the total with it can be paid (#4015); #4860: the rest after a delve, improvise or convoke choice, as in SpellCastFlow
        [("Majik.Core.Api/GameFacade.cs", "CanAfford")] = (1, AutoPay),
        [("Majik.Core.Api/GameFacade.cs", "CanPayWithAnySource")] = (1, AnySource),               // #4860: the rest after a delve, improvise or convoke choice, as in SpellCastFlow
        // The legal-action offer's own source model: every untapped mana ability counts, a Treasure's too.
        [("Majik.Core.Api/PriorityLegalActions.cs", "CanAfford")] = (7, AnySource),  // one place offers a cast, with and without a delve, improvise or convoke plan (#4860), under the cast's spend (CastSpend, #4907); incl. each Phyrexian split's plain cost (#3885) and the cost left after a sacrifice cost (#4328)
        [("Majik.Core.Api/GameFacade.cs", "TryAutoSelectSources")] = (1, AutoPay),
        [("Majik.Bot/BotPlayerAgent.cs", "TryAutoSelectSources")] = (3, AutoPay),            // token pick; the X it can pay; a Phyrexian cost its sources cannot pay (#3885)
        [("Majik.Bot/BotPlayerAgent.cs", "TrySelectSourcesAllowing")] = (2, BotNames),       // token pick; the X it can pay
    };

    private static readonly Regex Call = new(
        @"\b(TryAutoSelectSources|CanAfford|CanProduce|CanPayWithAnySource|TrySelectSourcesAllowing)\(");

    [Fact]
    public void EveryAffordabilityCallSite_IsClassified()
    {
        var root = RepoRoot();
        var found = new Dictionary<(string, string), int>();
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" })
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.EndsWith("/ManaPaymentResolver.cs")) continue;
                foreach (var line in File.ReadLines(path))
                {
                    var code = line.TrimStart();
                    if (code.StartsWith("//")) continue;
                    if (Regex.IsMatch(code, @"^(public|private|internal|protected)\b")) continue; // a definition
                    foreach (Match m in Call.Matches(code))
                    {
                        var key = (rel, m.Groups[1].Value);
                        found[key] = found.GetValueOrDefault(key) + 1;
                    }
                }
            }
        }

        found.Should().BeEquivalentTo(Expected.ToDictionary(e => e.Key, e => e.Value.Count),
            "each call of an affordability helper is either auto-pay or an any-source offer/refusal check; classify a new one here");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
