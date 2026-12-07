using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #4730 guard. Blossoming Defense resolved without its hexproof because the
/// pump template matched "you control" and "and gains hexproof" with optional
/// groups it never read, and the whole-text check (#3538) looked for dropped
/// words one at a time, which cannot find a group of several words. These
/// tests keep the three parts of the fix in place: the check finds dropped
/// runs, the templates read the two riders, and every keyword-granting spell
/// a template binds grants its keywords where targeting reads them.
/// </summary>
public class DroppedRunCoverageTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>A template of the shape that caused #4730: optional groups of
    /// several words, matched and not read.</summary>
    private sealed class DropsItsRiders : ISpellTemplate
    {
        private static readonly Regex Pattern = new(
            @"target\s+creature(?:\s+you\s+control)?\s+gets\s+\+(?<p>\d+)/\+(?<t>\d+)(?:\s+and\s+gains?\s+[\w\s,-]+?)?\s+until\s+end\s+of\s+turn",
            RegexOptions.IgnoreCase);
        public int Priority => 50;
        public string Name => "DropsItsRiders";
        public BotIntent Intent => BotIntent.Buff;
        public SpellDefinition? TryBind(SpellBindContext ctx) => null;
        public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
            Pattern.Match(oracleText) is { Success: true } m
                ? new Dictionary<string, string> { ["p"] = m.Groups["p"].Value, ["t"] = m.Groups["t"].Value }
                : null;
        public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
            throw new NotSupportedException();
    }

    private static ISpellTemplate Template(string name) =>
        OracleSpellBinder.Registry.OrderedTemplates.Single(t => t.Name == name);

    private const string BlossomingDefense =
        "Target creature you control gets +2/+2 and gains hexproof until end of turn.";

    [Fact]
    public void ARunOfWordsATemplateMatchesAndDoesNotRead_IsUnaccountedFor()
    {
        var unaccounted = SpellTemplateCoverage.Unaccounted(new DropsItsRiders(), BlossomingDefense);

        // Neither rider can be found one word at a time: without "you" the
        // pattern no longer matches, and the same without "hexproof".
        unaccounted.Should().Contain("you control").And.Contain("gains hexproof");
        SpellTemplateCoverage.AccountsForAll(new DropsItsRiders(), BlossomingDefense).Should().BeFalse();
    }

    [Fact]
    public void ATemplateThatUsesEveryWord_AccountsForAll()
    {
        SpellTemplateCoverage.AccountsForAll(new DropsItsRiders(), "Target creature gets +2/+2 until end of turn.")
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("PumpCreature", BlossomingDefense, "target creature you control", "Hexproof")]
    [InlineData("PumpCreature", "Target creature gets +3/+3 and gains first strike and trample until end of turn.", null, "First strike,Trample")]
    [InlineData("PumpCreature", "Target creature gets +1/+1 and gains flying, vigilance, and haste until end of turn.", null, "Flying,Vigilance,Haste")]
    [InlineData("VarXPump", "Target creature you control gets +X/+X and gains trample until end of turn.", "target creature you control", "Trample")]
    [InlineData("GrantKeywordTilEot", "Target creature you control gains indestructible until end of turn.", "target creature you control", null)]
    public void PumpAndKeywordTemplates_ReadTheControllerAndTheGainedKeywords(
        string template, string text, string? target, string? keywords)
    {
        var t = Template(template);
        var p = t.TryExtractParams(text);

        p.Should().NotBeNull();
        p!.GetValueOrDefault("target").Should().Be(target);
        if (keywords is not null) p.GetValueOrDefault("kw").Should().Be(keywords);
        SpellTemplateCoverage.Unaccounted(t, text).Should().BeEmpty();
    }

    [Theory]
    // CR 702.16 — protection is not a keyword the engine reads from the
    // computed set; "your choice of" needs a choice.
    [InlineData("Target creature gets +1/+1 and gains protection from red until end of turn.")]
    [InlineData("Target creature gets +1/+1 and gains your choice of deathtouch or lifelink until end of turn.")]
    public void AGainedPhraseTheTemplateCannotRead_IsNotAccountedFor(string text)
    {
        var t = Template("PumpCreature");

        t.TryExtractParams(text)!.Should().NotContainKey("kw");
        SpellTemplateCoverage.Unaccounted(t, text).Should().NotBeEmpty("the spell must not be bound as a bare pump");
    }

    /// <summary>
    /// The debt list is shrink-only: each row still has a spell that needs it
    /// (its template still drops those words), and no row is added. A row
    /// whose template now reads the words, or no longer matches them, goes.
    /// </summary>
    [Theory]
    [InlineData("ReanimateFromGraveyard", 0, "Return up to two target creature cards from your graveyard to your hand.")]
    [InlineData("ReanimateToBattlefield", 0, "Return up to three target creature cards with total mana value 3 or less from your graveyard to the battlefield.")]
    [InlineData("TapTarget", 0, "Tap up to three target creatures.")]
    [InlineData("ShuffleGraveyardIntoLibrary", 0, "Target player shuffles up to four target cards from their graveyard into their library.")]
    [InlineData("SearchLandToBattlefieldTapped", 0, "Search your library for up to two basic land cards, put them onto the battlefield tapped, then shuffle.")]
    [InlineData("CounterTargetSpell", 0, "Counter target creature or Aura spell.")]
    [InlineData("MultiTargetCreaturesEachGetPump", 0, "Two target creatures each get +2/+0 and gain trample until end of turn.")]
    [InlineData("PumpThenReturn", 0, "Until end of turn, target creature gains \"When this creature dies, return it to the battlefield tapped under its owner's control with a +1/+1 counter on it.\"")]
    [InlineData("ClauseComposition", 0, "Tap up to two target creatures. Draw a card.")]
    [InlineData("ClauseComposition", 1, "Destroy target green creature. It can't be regenerated. Draw a card.")]
    [InlineData("ClauseComposition", 2, "Gain control of target creature until end of turn. Untap it. It gains trample and haste until end of turn.")]
    [InlineData("ClauseComposition", 3, "Search your library for a basic land card, reveal it, put it into your hand, then shuffle. You gain 2 life.")]
    [InlineData("ClauseComposition", 4, "Gain control of target creature until end of turn. Untap that creature. It gains haste until end of turn. Scry 1.")]
    public void KnownDroppedRun_IsStillDropped(string template, int row, string witness)
    {
        var t = Template(template);
        var run = SpellTemplateCoverage.KnownDroppedRuns[template][row];

        run.IsMatch(witness).Should().BeTrue("the witness is a spell the row is for");
        SpellTemplateCoverage.UnaccountedWithKnownDrops(t, witness).Should().NotBeEmpty(
            "a row whose template no longer drops the words leaves the list");
        SpellTemplateCoverage.Unaccounted(t, witness).Should().BeEmpty("the row keeps the spell bound as it was");
    }

    [Fact]
    public void KnownDroppedRuns_OnlyShrink()
    {
        // The rows above, one witness each. Lower this as rows go; never raise it.
        SpellTemplateCoverage.KnownDroppedRuns.Values.Sum(v => v.Count).Should().Be(13);
        SpellTemplateCoverage.KnownDroppedRuns.Keys.Should().NotContain(
            new[] { "PumpCreature", "VarXPump", "GrantKeywordTilEot" },
            "the keyword-grant templates read their riders (#4730)");
    }

    private static readonly Regex GrantsKeywords = new(
        @"^target\s+creature(?:\s+you\s+control)?\s+(?:gets\s+[+-](?:\d+|x)/[+-](?:\d+|x)\s+and\s+)?gains?\s+(?<kw>[\w\s,]+?)\s+until\s+end\s+of\s+turn\.$",
        RegexOptions.IgnoreCase);

    private static readonly Regex KnownKeyword = new(
        @"\b(flying|trample|first strike|double strike|deathtouch|lifelink|vigilance|haste|reach|menace|indestructible|hexproof|shroud|fear|intimidate|wither|infect)\b",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// The class behind #4730, over the whole pool: every instant or sorcery
    /// whose whole text is "target creature [you control] [gets ±P/±T and]
    /// gains <keywords> until end of turn" and that a template binds is cast
    /// in a game, and the creature then has each keyword in its computed
    /// characteristics (CR 613.1f), where combat and target legality read
    /// them. Hexproof and shroud are also asked of the targeting check itself.
    /// </summary>
    [Fact]
    public async Task EveryTemplateBoundKeywordGrant_GrantsItsKeywords_InAGame()
    {
        var failures = new List<string>();
        var proved = 0;
        foreach (var e in Repo.Search(null, false, int.MaxValue))
        {
            if (RefreshedCards.IsRefused(e)) continue;
            var types = TypeLineParser.Parse(e.TypeLine).Types;
            if (!types.Contains(CardType.Instant) && !types.Contains(CardType.Sorcery)) continue;
            if (e.ManaCost is null || e.ManaCost.Contains('X') || e.ManaCost.Contains('/')) continue;
            var text = (e.OracleText ?? "").Trim();
            if (GrantsKeywords.Match(text) is not { Success: true } m) continue;
            var expected = KnownKeyword.Matches(m.Groups["kw"].Value).Select(k => k.Value).ToList();
            if (expected.Count == 0) continue;

            using var game = new TestGame();
            var services = game.Services;
            var factory = new ScryfallCardFactory(Repo, services.Replacements, services.Effects,
                services.Triggers, services.EventBus, services.Zones, services.Players);
            var card = game.Place(game.Alice, e.Name, ZoneType.Hand);
            if (factory.LookupSpellDefinitionWithSource(e.Name, game.Alice, o => o, services.Stack, card).Source
                != ScryfallCardFactory.SpellDefinitionSource.Template) continue;

            var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
            game.SetTurn(game.Alice);
            game.AddMana(game.Alice, e.ManaCost.Replace("{", "").Replace("}", ""));
            try
            {
                if (!await game.CastAsync(game.Alice, card, bears))
                {
                    failures.Add($"{e.Name}: the cast was refused ({string.Join("; ", game.Script(game.Alice).ActionsReversed)})");
                    continue;
                }
                await game.ResolveAsync();
            }
            catch (Exception ex) { failures.Add($"{e.Name}: {ex.GetType().Name} {ex.Message}"); continue; }

            var keywords = bears.ActiveEffects!.Compute(bears).Keywords;
            foreach (var k in expected)
            {
                if (!keywords.Contains(k)) failures.Add($"{e.Name}: no {k} on the creature ({text})");
                var blocked = !TargetCandidateService.IsTargetableBy(bears, game.Bob, null);
                var own = TargetCandidateService.IsTargetableBy(bears, game.Alice, null);
                if (k.Equals("hexproof", StringComparison.OrdinalIgnoreCase) && !(blocked && own))
                    failures.Add($"{e.Name}: hexproof is not seen by targeting (CR 702.11b)");
                if (k.Equals("shroud", StringComparison.OrdinalIgnoreCase) && (!blocked || own))
                    failures.Add($"{e.Name}: shroud is not seen by targeting (CR 702.18a)");
            }
            proved++;
        }

        foreach (var f in failures) output.WriteLine(f);
        output.WriteLine($"proved: {proved}");
        failures.Should().BeEmpty();
        proved.Should().BeGreaterThan(30, "the sweep must not pass by matching nothing");
    }
}
