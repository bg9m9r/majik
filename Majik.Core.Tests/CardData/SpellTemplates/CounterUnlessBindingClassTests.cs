using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.CardData.SpellTemplates.Templates.Counter;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// #3952 — an instant or sorcery that counters "unless" something is done
/// (Mana Leak, Logic Knot, Flusterstorm, Spell Stutter) binds the way a real
/// game binds it: its own definition first (<see cref="NamedSpellDefinitions"/>),
/// then the templates. A template may bind it only when it reads the whole
/// text: <see cref="CounterUnlessPayTemplate"/> on "counter target spell
/// unless its controller pays {N}." and nothing else. A plain counter
/// template that bound it would counter outright and never ask the payer
/// (#3538: a spell is bound fully or not at all).
/// </summary>
public sealed class CounterUnlessBindingClassTests(ITestOutputHelper output)
{
    private static readonly System.Text.RegularExpressions.Regex ClassWording = new(
        @"\bcounter\b[^.]*\bunless\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Shrink-only: spells in the class that a template binds only in
    /// part (#3538): the first template that reads them binds another sentence
    /// and drops the counter. None is implemented by a definition yet.</summary>
    private static readonly string[] BoundInPart =
    [
        "Abstruse Interference", "Anticognition", "Calculated Dismissal", "Condescend", "Countervailing Winds",
        "Crush Dissent", "Divert Disaster", "Perplex", "Phantom Interference", "Protect the Negotiators",
        "Spell Contortion", "Thassa's Intervention",
    ];

    private static readonly System.Text.RegularExpressions.Regex Sentence = new(
        @"[^.\n]+\.", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Templates that bind a text sentence by sentence or mode by mode
    /// through the registry: the counter-unless sentence is then bound by
    /// itself, so it must be whole.</summary>
    private static bool UnlessSentencesWhole(string text) =>
        Sentence.Matches(System.Text.RegularExpressions.Regex.Replace(text, @"\([^)]*\)", string.Empty))
            .Select(m => m.Value.Trim().TrimStart('•').Trim())
            .Where(x => ClassWording.IsMatch(x))
            .All(CounterUnlessPayTemplate.IsWhole);

    [Fact]
    public void NoTemplate_BindsACounterUnlessSpell_InPart()
    {
        var spells = new EmbeddedCardRepository().Search(null, false, int.MaxValue)
            .Where(c => c.TypeLine is { } tl && (tl.Contains("Instant") || tl.Contains("Sorcery")))
            .Where(c => c.OracleText is { } o && ClassWording.IsMatch(o))
            .GroupBy(c => c.Name, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        spells.Should().NotBeEmpty();

        var violations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var card in spells)
        {
            // A game binds the card's own definition first (#3776).
            if (NamedSpellDefinitions.TryGet(card.Name, out _)) continue;
            foreach (var template in OracleSpellBinder.Registry.OrderedTemplates)
            {
                if (template.TryExtractParams(card.OracleText!) is null) continue;
                if (template is CounterUnlessPayTemplate && CounterUnlessPayTemplate.IsWhole(card.OracleText)) break;
                if (template is ModalChooseOneTemplate or ClauseCompositionTemplate && UnlessSentencesWhole(card.OracleText!)) break;
                violations[card.Name] = template.Name;
                break;
            }
        }

        foreach (var (name, template) in violations) output.WriteLine($"BOUND IN PART: {name} by {template}");
        violations.Keys.Except(BoundInPart).Should().BeEmpty(
            "a counter-unless spell binds through its own definition, or a template that reads its whole text");
        BoundInPart.Except(violations.Keys).Should().BeEmpty("the list is shrink-only");
    }

    [Theory]
    [InlineData("Counter target spell unless its controller pays {X}.")]
    [InlineData("Counter target instant or sorcery spell unless its controller pays {1}.")]
    [InlineData("Counter target spell unless its controller pays {2} plus an additional {1} for each Faerie you control.")]
    [InlineData("Counter target noncreature spell unless its controller pays {1}.\nFerocious — If you control a creature with power 4 or greater, counter that spell instead.")]
    [InlineData("Counter target artifact or creature spell unless its controller pays {4}.")]
    public void ThePlainCounterTemplates_RefuseTextWithUnless(string text)
    {
        foreach (var template in new ISpellTemplate[]
                 {
                     new CounterTargetSpellTemplate(), new CounterNoncreatureTemplate(), new CounterCreatureTemplate(),
                     new CounterAndDrawTemplate(), new CounterAndGainLifeTemplate(), new CounterUnlessPayTemplate(),
                 })
            template.TryExtractParams(text).Should().BeNull($"{template.Name} would drop part of \"{text}\"");
    }

    [Theory]
    [InlineData("Counter target spell unless its controller pays {3}.")]
    [InlineData("Counter target noncreature spell unless its controller pays {1}.")]
    [InlineData("Counter target spell unless its controller pays {3}. If that spell is countered this way, exile it instead of putting it into its owner's graveyard.")]
    public void TheCounterUnlessTemplate_BindsTheWholeSentence(string text) =>
        new CounterUnlessPayTemplate().TryExtractParams(text).Should().NotBeNull();
}
