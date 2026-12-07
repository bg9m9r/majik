using System.Diagnostics;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #4857 guard. The whole-text check (<see cref="SpellTemplateCoverage"/>)
/// tries up to n² removals per text, and for the clause composer each one
/// used to search every template for the clause it changed: the first bind of
/// a long spell, which a game pays on its first cast, took seconds. The
/// composer now rules out nearly every candidate without a search
/// (<see cref="SpellTemplateCoverage.IRulesOutCandidates"/>). These tests keep
/// the first bind under a limit, the caches free of candidate texts, and the
/// shortcut from ruling out a candidate the full bind would have kept.
/// <see cref="SpellBindPoolMeasurement"/> is the measurement over the pool.
/// </summary>
[Collection(nameof(SpellBindTimeCollection))]
public class SpellBindTimeTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>The issue's limit for the first bind of any spell. Measured
    /// on the development machine over the whole pool, one bind per spell in
    /// one process (<see cref="SpellBindPoolMeasurement"/>): the slowest first
    /// bind was 2.8 s before the fix and 0.16 s after it, Debug and Release
    /// alike. The spells below, best of three cold starts, take under 0.1 s.</summary>
    private static readonly TimeSpan FirstBindLimit = TimeSpan.FromSeconds(0.5);

    /// <summary>The slowest first binds of the pool before the fix (2.8 s to
    /// 1.1 s each), then the slowest after it.</summary>
    private static readonly string[] SlowSpells =
    [
        "One Last Job", "Seize the Soul", "Concussive Bolt", "Unleash the Inferno", "Sunset Revelry",
        "Dewdrop Cure", "Decode Transmissions", "Three Steps Ahead", "Angelfire Ignition", "Dissection Practice",
        "Bloodchief's Thirst", "Your Fate Ends Here", "Noxious Grasp", "Terminal Criticism", "Rending Vines",
    ];

    [Fact]
    public void TheFirstBindOfTheSlowestSpells_IsUnderTheLimit()
    {
        using var game = new TestGame();
        var services = game.Services;
        var factory = new ScryfallCardFactory(Repo, services.Replacements, services.Effects,
            services.Triggers, services.EventBus, services.Zones, services.Players);
        var cards = SlowSpells.ToDictionary(n => n, n => factory.Create(n, game.Alice));

        // The best of three cold starts: the first also pays for compiling
        // the patterns and the code, and a shared machine has other work.
        var best = SlowSpells.ToDictionary(n => n, _ => TimeSpan.MaxValue);
        for (var round = 0; round < 3; round++)
        {
            SpellTemplateCoverage.ForgetForTests();
            foreach (var name in SlowSpells)
            {
                var clock = Stopwatch.StartNew();
                factory.LookupSpellDefinitionWithSource(name, game.Alice, o => o, services.Stack, cards[name]);
                clock.Stop();
                if (clock.Elapsed < best[name]) best[name] = clock.Elapsed;
            }
        }

        foreach (var (name, time) in best.OrderByDescending(b => b.Value))
            output.WriteLine($"{time.TotalMilliseconds,7:F1} ms  {name}");
        best.Where(b => b.Value > FirstBindLimit).Select(b => $"{b.Key}: {b.Value.TotalMilliseconds:F0} ms")
            .Should().BeEmpty($"the first bind of a spell is paid on its first cast in a game and must stay under {FirstBindLimit.TotalSeconds} s");
    }

    [Theory]
    [InlineData("Unleash the Inferno")]
    [InlineData("One Last Job")]
    [InlineData("Noxious Grasp")]
    public void TextsTriedAsRemovalCandidates_AreNotKept(string name)
    {
        using var game = new TestGame();
        var services = game.Services;
        var factory = new ScryfallCardFactory(Repo, services.Replacements, services.Effects,
            services.Triggers, services.EventBus, services.Zones, services.Players);
        var card = factory.Create(name, game.Alice);
        var text = SpellBindContext.For(Repo.GetByName(name)!, game.Alice, o => o, services, card).Text;

        SpellTemplateCoverage.ForgetForTests();
        factory.LookupSpellDefinitionWithSource(name, game.Alice, o => o, services.Stack, card);

        // The card's text and its sentences; a candidate is the text or a
        // sentence with words taken out.
        var real = Regex.Replace(Regex.Replace(text, @"\([^)]*\)", " "), @"\s+", " ")
            .Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c + ".").Append(text).ToHashSet(StringComparer.Ordinal);
        var kept = SpellTemplateCoverage.KeptTexts;
        kept.Should().Contain(text, "the bind was looked up");
        kept.Except(real).Should().BeEmpty("the caches hold the texts of cards and clauses only");
    }

    /// <summary>
    /// The shortcut is one-sided: a candidate it rules out is one the full
    /// bind does not keep. Every removal of a run of words from each text is
    /// bound in full and compared. (A shortcut that ruled out a candidate the
    /// bind keeps would hide a dropped run: #4730 again.)
    /// </summary>
    [Theory]
    // Two bound clauses.
    [InlineData("Return target creature to its owner's hand. Draw a card.")]
    // A rider clause that names no target of its own.
    [InlineData("Target creature gets +2/+2 until end of turn. It gains trample until end of turn.")]
    // A clause the composer drops ("It can't be regenerated").
    [InlineData("Destroy target creature. It can't be regenerated. You gain 2 life.")]
    // A clause bound with text left over.
    [InlineData("Destroy target creature or planeswalker that's green or white. You gain 1 life.")]
    // The same clause twice: a removal across the two gives the first again.
    [InlineData("Draw a card. Draw a card. You lose 2 life.")]
    public void ACandidateTheComposerRulesOut_IsOneTheFullBindDoesNotKeep(string text)
    {
        var composer = OracleSpellBinder.Registry.OrderedTemplates.OfType<ClauseCompositionTemplate>().Single();
        var full = composer.TryExtractParams(text);
        full.Should().NotBeNull("the composer binds the text");

        var words = text.Split(' ');
        int ruledOut = 0, kept = 0;
        for (var from = 0; from < words.Length; from++)
            for (var to = from + 1; to <= words.Length; to++)
            {
                if (to - from == words.Length) continue;
                var candidate = string.Join(' ', words.Where((_, i) => i < from || i >= to));
                var (cannot, gives) = SpellTemplateCoverage.AsCandidate(() =>
                    (composer.CannotGive(candidate, full!), composer.TryExtractParams(candidate)));
                var same = gives is not null && gives.Count == full!.Count
                    && gives.All(kv => full.TryGetValue(kv.Key, out var v) && v == kv.Value);
                if (same) kept++;
                if (!cannot) continue;
                ruledOut++;
                same.Should().BeFalse($"\"{candidate}\" was ruled out, and the bind gives the parameters of the whole text");
            }

        output.WriteLine($"candidates ruled out: {ruledOut}; kept by the bind: {kept}");
        ruledOut.Should().BeGreaterThan(0, "the shortcut must rule something out, or the test proves nothing");
    }
}
