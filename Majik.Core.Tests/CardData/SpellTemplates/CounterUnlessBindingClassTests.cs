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
/// then the templates. A plain counter template never binds it: it would
/// counter outright and never ask the payer. <see cref="CounterUnlessPayTemplate"/>
/// binds it fully on "counter target spell unless its controller pays {N}."
/// (or {X}.) and nothing else; on a text with a rider it binds in part,
/// asking the printed base amount, and the spell is listed in
/// <see cref="PartialTemplateBinds"/>: castable and listed until the owner
/// decides whether such a spell is castable at all (#3538).
/// </summary>
[Trait("Category", "Guard")]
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
        // #3538: Condescend binds whole ("pays {X}.", #4011); eight more bind in part
        // through the counter-unless template, asking the base amount, and are listed.
        "Phantom Interference", "Thassa's Intervention",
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
            .Where(c => !RefreshedCards.IsRefused(c))
            .GroupBy(c => c.Name, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        spells.Should().NotBeEmpty();

        var violations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var heldOutright = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var card in spells)
        {
            // A game binds the card's own definition first (#3776).
            if (NamedSpellDefinitions.TryGet(card.Name, out _)) continue;
            foreach (var template in OracleSpellBinder.Registry.OrderedTemplates)
            {
                if (template.TryExtractParams(card.OracleText!) is null) continue;
                if (template is CounterUnlessPayTemplate && CounterUnlessPayTemplate.IsWhole(card.OracleText)) break;
                // In part, asking the base amount: castable and listed (#3538;
                // PartialTemplateBindsTests holds every partial bind to the list).
                if (template is CounterUnlessPayTemplate) break;
                if (template is ModalChooseOneTemplate or ClauseCompositionTemplate && UnlessSentencesWhole(card.OracleText!)) break;
                // Held by owner decision #4123: a plain counter binds it, counters
                // outright and never asks; it must be on the partial list.
                if (template.Intent.HasFlag(Majik.Core.Cards.BotIntent.Counter) && template is not CounterUnlessPayTemplate)
                {
                    PartialTemplateBinds.Contains(card.Name).Should().BeTrue(
                        $"{card.Name} is bound by {template.Name}, which never asks for the payment: it is listed partial (#4123)");
                    heldOutright.Add(card.Name);
                    break;
                }
                violations[card.Name] = template.Name;
                break;
            }
        }

        foreach (var (name, template) in violations) output.WriteLine($"BOUND IN PART: {name} by {template}");
        heldOutright.Should().BeEquivalentTo(new[] { "Perplex", "Spell Rupture" },
            "only the spells held by #4123 are countered outright by a plain counter template (shrink-only)");
        violations.Keys.Except(BoundInPart).Should().BeEmpty(
            "a counter-unless spell binds through its own definition, or a template that reads its whole text");
        BoundInPart.Except(violations.Keys).Should().BeEmpty("the list is shrink-only");
    }

    [Theory]
    [InlineData("Counter target spell unless its controller pays {X}.")]
    [InlineData("Counter target spell unless its controller pays {3}.")]
    [InlineData("Counter target instant or sorcery spell unless its controller pays {1}.")]
    [InlineData("Counter target spell unless its controller pays {2} plus an additional {1} for each Faerie you control.")]
    [InlineData("Counter target noncreature spell unless its controller pays {1}.\nFerocious — If you control a creature with power 4 or greater, counter that spell instead.")]
    [InlineData("Counter target artifact or creature spell unless its controller pays {4}.")]
    public void ThePlainCounterTemplates_RefuseTextWithUnless(string text)
    {
        foreach (var template in new ISpellTemplate[]
                 {
                     new CounterTargetSpellTemplate(), new CounterNoncreatureTemplate(), new CounterCreatureTemplate(),
                     new CounterAndDrawTemplate(), new CounterAndGainLifeTemplate(),
                 })
            template.TryExtractParams(text).Should().BeNull($"{template.Name} would drop part of \"{text}\"");
    }

    [Theory]
    [InlineData("Counter target spell unless its controller pays {3}.")]
    [InlineData("Counter target noncreature spell unless its controller pays {1}.")]
    [InlineData("Counter target spell unless its controller pays {3}. If that spell is countered this way, exile it instead of putting it into its owner's graveyard.")]
    [InlineData("Counter target spell unless its controller pays {X}.")]
    [InlineData("Counter target instant or sorcery spell unless its controller pays {3}.")]
    [InlineData("Counter target artifact or creature spell unless its controller pays {4}.")]
    [InlineData("Counter target creature or planeswalker spell unless its controller pays {3}. If that spell is countered this way, exile it instead of putting it into its owner's graveyard.")]
    [InlineData("Counter target nonartifact spell unless its controller pays {2}.")]
    [InlineData("Counter target spell unless its controller pays {X}, where X is your devotion to blue.")]
    public void TheCounterUnlessTemplate_BindsTheWholeSentence(string text)
    {
        new CounterUnlessPayTemplate().TryExtractParams(text).Should().NotBeNull();
        CounterUnlessPayTemplate.IsWhole(text).Should().BeTrue();
    }

    /// <summary>A rider is never read, so the spell binds in part: it asks the
    /// printed base amount (never a default) and is counted partial, never full.
    /// An amount the text defines ("{X}, where X is ...") or a payment that is
    /// not mana is not bound at all.</summary>
    [Theory]
    [InlineData("Counter target spell unless its controller pays {2} plus an additional {1} for each Faerie you control.", "2")]
    [InlineData("Counter target noncreature spell unless its controller pays {1}.\nFerocious — If you control a creature with power 4 or greater, counter that spell instead.", "1")]
    [InlineData("Counter target spell unless its controller pays {X}, where X is the greatest power among creatures you control.", null)]
    [InlineData("Counter target creature or battle spell unless its controller pays {4}. If they do, you incubate 2.", "4")]
    [InlineData("Counter target spell unless its controller discards their hand.", null)]
    public void TheCounterUnlessTemplate_BindsARider_InPart_AskingTheBaseAmount(string text, string? amount)
    {
        var p = new CounterUnlessPayTemplate().TryExtractParams(text);
        if (amount is null) { p.Should().BeNull(); return; }
        p.Should().NotBeNull();
        p!["n"].Should().Be(amount);
        CounterUnlessPayTemplate.IsWhole(text).Should().BeFalse("a rider makes the bind partial, never full");
    }
}
