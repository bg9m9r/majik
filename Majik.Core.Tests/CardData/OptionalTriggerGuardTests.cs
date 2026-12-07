using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Game;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4141 — CR 603.5: the one guard for "you may" triggered abilities. Every
/// implemented card whose Oracle text has a trigger line whose instruction
/// starts with "you may" (not "you may pay", asked as a payment, CR 118.3) asks
/// its controller as the trigger resolves. Built the way a game builds it, the
/// card either has an <see cref="TriggeredAbility.OptionalPrompt"/> on as many
/// of its triggers as it has such lines, or asks in its own body through the
/// resolving context's agent (<see cref="OptionalTriggerBinder.AsksInItsBody"/>),
/// or is in <see cref="Known"/> with its item. Known only shrinks.
/// A "you may" outside a triggered ability is #4195's.
/// </summary>
public sealed class OptionalTriggerGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Cards that do not ask yet, with the item that makes them.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
    };

    private static IEnumerable<(string Name, int OptionalLines)> Cards() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Select(e => (e.Name, OptionalLines: OptionalTriggerBinder.TriggerLines(e.OracleText).Count(OptionalTriggerBinder.IsOptional)))
            .Where(c => c.OptionalLines > 0)
            .OrderBy(c => c.Name, StringComparer.Ordinal);

    private static int Prompts(string name)
    {
        var owner = new Player("Alice");
        var services = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
        var card = DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
            services.Triggers, services.Zones, services.EventBus,
            routeThroughNamedFactories: true, services: services);
        return card.Abilities.OfType<TriggeredAbility>().Count(t => t.OptionalPrompt is not null);
    }

    [Fact]
    public void EveryYouMayTrigger_Asks_OrAsksInItsBody_OrIsKnown()
    {
        var notAsked = Cards()
            .Where(c => !OptionalTriggerBinder.AsksInItsBody.Contains(c.Name) && Prompts(c.Name) < c.OptionalLines)
            .Select(c => c.Name)
            .ToList();
        output.WriteLine($"{Cards().Count()} cards with a \"you may\" trigger; {notAsked.Count} not asked: {string.Join(", ", notAsked)}");

        notAsked.Except(Known.Keys).Should().BeEmpty(
            "a \"you may\" trigger asks its controller as it resolves (CR 603.5); list a card in Known with its item only if it cannot yet");
        Known.Keys.Except(notAsked).Should().BeEmpty("a Known card that now asks leaves the list (shrink-only)");
    }

    private static IReadOnlyList<TriggeredAbility> Triggers(string name)
    {
        var owner = new Player("Alice");
        var services = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
        return DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
                services.Triggers, services.Zones, services.EventBus,
                routeThroughNamedFactories: true, services: services)
            .Abilities.OfType<TriggeredAbility>().ToList();
    }

    /// <summary>
    /// Keywords whose own rules text is a triggered ability that says "you
    /// may": their trigger is optional by the keyword's definition, not by
    /// the card's printed line. Every other keyword trigger is mandatory
    /// (evoke's sacrifice, CR 702.74a; mentor, 702.134a; exalted, 702.83a).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KeywordsWhoseRulesSayYouMay =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Modular"] = "CR 702.43a: you may put its +1/+1 counters on target artifact creature",
            ["Exploit"] = "CR 702.110a: you may sacrifice a creature",
            ["Soulbond"] = "CR 702.95a: you may pair",
            ["Myriad"] = "CR 702.116a: you may create a token copy attacking that player",
            ["Graft"] = "CR 702.58a: you may move a +1/+1 counter",
            ["Soulshift"] = "CR 702.46a: you may return a Spirit card",
            ["Provoke"] = "CR 702.39a: you may have target creature untap and block it",
            ["Extort"] = "CR 702.101a: you may pay {W/B}",
            ["Recover"] = "CR 702.59a: you may pay its cost",
            ["Ripple"] = "CR 702.60a: you may reveal the top cards",
        };

    /// <summary>The other direction: no trigger a keyword built (evoke's
    /// sacrifice is mandatory, CR 702.74a) or a delayed trigger carries a
    /// "you may", on any implemented card, except a keyword whose own rules
    /// text says "you may" (<see cref="KeywordsWhoseRulesSayYouMay"/>).</summary>
    [Fact]
    public void NoKeywordOrDelayedTrigger_CarriesAYouMay()
    {
        var wrong = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .SelectMany(e => Triggers(e.Name)
                .Where(t => !OptionalTriggerBinder.IsForAPrintedLine(t) && t.OptionalPrompt is not null)
                .Where(t => t.KeywordName is null || !KeywordsWhoseRulesSayYouMay.ContainsKey(t.KeywordName))
                .Select(t => $"{e.Name}: {t.KeywordName ?? "delayed"}"))
            .ToList();
        wrong.Should().BeEmpty("a keyword's or a delayed trigger is not a printed \"you may\", unless the keyword's own rules say \"you may\"");
    }

    /// <summary>#4238 — modular's trigger is optional by the keyword's rules
    /// (CR 702.43a): it carries the prompt, so the person is asked.</summary>
    [Fact]
    public void ModularsTrigger_CarriesItsKeywordsYouMay()
    {
        var modular = Triggers("Arcbound Ravager").Where(t => t.KeywordName == "Modular").ToList();
        modular.Should().NotBeEmpty();
        modular.Should().OnlyContain(t => t.OptionalPrompt != null);
    }

    /// <summary>For each card the binder covers, exactly the triggers built
    /// for its printed "you may" line carry the prompt.</summary>
    [Fact]
    public void ACoveredCard_PromptsExactlyItsPrintedLinesTriggers()
    {
        var wrong = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => OptionalTriggerBinder.Covers(e.Name, e.OracleText) && !Known.ContainsKey(e.Name))
            .Select(e => (e.Name, All: Triggers(e.Name)))
            .Where(c => c.All.Count(t => t.OptionalPrompt is not null) != c.All.Count(OptionalTriggerBinder.IsForAPrintedLine)
                || c.All.Count(OptionalTriggerBinder.IsForAPrintedLine) == 0)
            .Select(c => c.Name)
            .ToList();
        wrong.Should().BeEmpty();
    }

    /// <summary>A card that asks in its body must do it through the resolving
    /// context (its controller's seat), never through an agent captured when
    /// the card was built (null in a game, so it never asks).</summary>
    [Fact]
    public void EveryCardThatAsksInItsBody_AsksThroughTheResolvingContext()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        var sources = Directory.GetFiles(factories, "*.cs").Select(File.ReadAllText).ToList();
        foreach (var name in OptionalTriggerBinder.AsksInItsBody)
        {
            var source = sources.SingleOrDefault(s => s.Contains($"[CardName(\"{name}\")]", StringComparison.Ordinal));
            source.Should().NotBeNull($"{name} has a factory");
            source!.Should().MatchRegex(@"(ctx|rc|context)\.Agent\b|AgentFor\(",
                $"{name} asks through the resolving context, not a captured agent");
        }
    }

    /// <summary>A card the binder covers is asked by its trigger; its factory
    /// must not ask again in the body (it would be asked twice).</summary>
    [Fact]
    public void NoCardTheBinderCovers_AsksAgainInItsBody()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        var sources = Directory.GetFiles(factories, "*.cs").Select(File.ReadAllText).ToList();
        var askingTwice = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => OptionalTriggerBinder.Covers(e.Name, e.OracleText) && !Known.ContainsKey(e.Name))
            .Where(e => sources.Any(s => s.Contains($"[CardName(\"{e.Name}\")]", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.IsMatch(Code(s), @"\.Choose(YesNo|Optional)Async\(")))
            .Select(e => e.Name)
            .ToList();
        askingTwice.Should().BeEmpty("the trigger already asks (CR 603.5); a second yes/no in the body asks twice");
    }

    [Theory]
    [InlineData("Whenever a player casts a red spell, you may gain 1 life.", true)]
    [InlineData("Landfall — Whenever a land you control enters, you may return this card from your graveyard to the battlefield.", true)]
    [InlineData("When this creature enters, if an opponent controls more lands than you, you may search your library for a Plains card.", true)]
    [InlineData("Whenever you cast a spell, you may pay {1}. If you do, this enchantment deals 1 damage to target player.", false)]
    [InlineData("When this creature enters, exile the top card of your library. Until end of turn, you may play that card.", false)]
    public void AYouMayLine_IsOnlyOneWhoseInstructionStartsWithYouMay(string line, bool optional) =>
        OptionalTriggerBinder.IsOptional(line).Should().Be(optional);

    /// <summary>The source without its comment lines.</summary>
    private static string Code(string source) =>
        string.Join("\n", source.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
