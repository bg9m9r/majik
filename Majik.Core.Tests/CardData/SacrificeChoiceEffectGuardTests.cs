using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Guard for the class "[player] sacrifices a / an / another [kind]" as an
/// instruction (CR 701.21a; #3873, #3926): the sacrificing player chooses which
/// permanent of the kind they control, whoever owns it, through the one shared
/// choice, <c>SacrificeChoice.ChooseAsync</c>.
/// <list type="bullet">
/// <item>The inventory is read from the card data: every implemented card whose
/// text tells a player to sacrifice a permanent of a kind, outside a cost (an
/// activated ability's cost before the colon, "As an additional cost", an
/// alternative or flashback cost) and outside a trigger condition ("Whenever
/// you sacrifice …").</item>
/// <item>The code that implements each card (its factory, and for a spell
/// bound from its text the template that binds it) calls
/// <c>SacrificeChoice.ChooseAsync</c>, directly or through the factory or
/// helper it delegates to; or the card is on the shrink-only
/// <see cref="NotThroughTheChoice"/> list with its item.</item>
/// </list>
/// </summary>
public sealed class SacrificeChoiceEffectGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Cards whose sacrifice instruction does not go through the
    /// shared choice, with the item that converts them. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotThroughTheChoice = new(StringComparer.Ordinal)
    {
        ["Archon of Cruelty"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["Bristlebud Farmer"] = "#4063: pays a sacrifice cost object as the effect; asks nothing",
        ["Diabolic Edict"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["Disturbing Mirth"] = "#4063: pays a sacrifice cost object as the effect; asks nothing",
        ["It That Betrays"] = "#4063: sacrifices N permanents; the shared choice picks one",
        ["Kozilek, Butcher of Truth"] = "#4063: sacrifices N permanents; the shared choice picks one",
        ["Phyrexian Obliterator"] = "#4063: sacrifices N permanents; the shared choice picks one",
        ["Pick Your Poison"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["Plaguecrafter"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["Priest of Forgotten Gods"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["Sheoldred's Edict"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["Sudden Edict"] = "#4063: asks through ChooseFromBattlefieldAsync over SacrificeChoice.Eligible, not the shared prompt",
        ["The Huntsman's Redemption"] = "#4063: pays a sacrifice cost object as the effect; asks nothing",
        ["Ulamog's Crusher"] = "#4063: sacrifices N permanents; the shared choice picks one",
        // Highway Robbery, Kaya's Guile and Liliana's Triumph left with #4156:
        // bound in part (PartialTemplateBinds), they are not playable, so not
        // implemented; #4063 still converts them.
    };

    private static readonly Regex Verb = new(
        @"\bsacrifices?\s+(?:a|an|another|one|two|three|four|that many|x)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NotAnInstruction = new(
        @"as an additional cost|rather than pay|flashback|casualty|escape|bargain|ward\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The first sentence of <paramref name="oracle"/> that tells a
    /// player to sacrifice a permanent of a kind, or null.</summary>
    internal static string? Instruction(string? oracle)
    {
        if (string.IsNullOrEmpty(oracle)) return null;
        foreach (var sentence in Regex.Split(oracle.Replace("\r", ""), @"(?<=[.!])\s+|\n"))
        {
            if (NotAnInstruction.IsMatch(sentence)) continue;
            foreach (Match m in Verb.Matches(sentence))
            {
                var before = sentence[..m.Index].ToLowerInvariant();
                // A cost: the sacrifice comes before the ability's colon.
                if (!before.Contains(':') && sentence[(m.Index + m.Length)..].Contains(':')) continue;
                // A trigger condition: "When(ever) [a player] sacrifices …,".
                var when = Regex.Matches(before, @"\bwhen(?:ever)?\b").LastOrDefault();
                if (when is not null && !before[when.Index..].Contains(',')) continue;
                return sentence.Trim();
            }
        }
        return null;
    }

    public static IEnumerable<object[]> Inventory() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => Instruction(e.OracleText) is not null)
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => new object[] { n });

    [Fact]
    public void TheInventory_FindsTheKnownCards_AndSkipsCostsAndTriggers()
    {
        var names = Inventory().Select(r => (string)r[0]).ToList();
        names.Should().Contain(new[]
        {
            "Tribute to Hunger", "Diabolic Edict", "Smallpox", "Witherbloom Charm", "Birthing Ritual",
            "Springbloom Druid", "Liliana of the Veil", "Plaguecrafter", "Sheoldred, Whispering One",
        });
        names.Should().NotContain(new[] { "Mayhem Devil", "Yawgmoth, Thran Physician", "Lava Dart", "Village Rites" },
            "a trigger condition and a cost are not instructions");
        NotThroughTheChoice.Keys.Should().BeSubsetOf(names, "the list is shrink-only");
    }

    [Theory]
    [MemberData(nameof(Inventory))]
    public void EveryCardThatSaysSacrifice_ChoosesThroughTheSharedChoice_OrIsListed(string name)
    {
        var files = ImplementingFiles(name);
        var silent = files.Where(f => !GoesThroughTheChoice(f, new HashSet<string>(StringComparer.OrdinalIgnoreCase))).ToList();

        if (NotThroughTheChoice.ContainsKey(name))
        {
            (files.Count == 0 || silent.Count > 0).Should().BeTrue(
                $"{name} now goes through SacrificeChoice.ChooseAsync: remove it from the list");
            return;
        }
        files.Should().NotBeEmpty($"{name}'s instruction '{Instruction(Repo.GetByName(name)!.OracleText)}' is implemented somewhere");
        silent.Select(Path.GetFileName).Should().BeEmpty(
            $"{name}: '{Instruction(Repo.GetByName(name)!.OracleText)}' is a choice of the sacrificing player made through SacrificeChoice.ChooseAsync (CR 701.21a), or is listed with its item");
    }

    // ----- Where a card is implemented -----

    private static readonly Lazy<IReadOnlyList<string>> CoreFiles = new(() =>
        Directory.GetFiles(Path.Combine(RepoRoot(), "Majik.Core"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList());

    private static readonly Dictionary<string, string> Code = new(StringComparer.OrdinalIgnoreCase);

    private static string CodeOf(string file)
    {
        lock (Code)
        {
            if (!Code.TryGetValue(file, out var code))
                Code[file] = code = StripComments(File.ReadAllText(file));
            return code;
        }
    }

    /// <summary>The card's own factory (the file that names it), and for an
    /// instant or sorcery a game binds from its text, the template that binds
    /// it.</summary>
    private static IReadOnlyList<string> ImplementingFiles(string name)
    {
        var quoted = "\"" + name.Replace("\"", "\\\"") + "\"";
        var files = CoreFiles.Value
            .Where(f => CodeOf(f) is var c
                && (Regex.IsMatch(c, @"CardName\s*=\s*" + Regex.Escape(quoted)) || c.Contains("[CardName(" + quoted + ")]", StringComparison.Ordinal)))
            .ToList();

        var entity = Repo.GetByName(name)!;
        if (entity.TypeLine is { } type && (type.Contains("Instant", StringComparison.Ordinal) || type.Contains("Sorcery", StringComparison.Ordinal)))
        {
            var factory = new ScryfallCardFactory(Repo);
            var caster = new Player("Alice", 20);
            var (_, source) = factory.LookupSpellDefinitionWithSource(name, caster, o => o, card: factory.Create(name, caster));
            if (source == ScryfallCardFactory.SpellDefinitionSource.Template)
            {
                var ctx = new SpellBindContext(entity, caster, o => o, null, null);
                var template = OracleSpellBinder.Registry.OrderedTemplates.FirstOrDefault(t => t.TryBind(ctx) is not null);
                // A modal or composed spell binds each sentence through another
                // template: the one that binds the sacrifice sentence alone.
                if (template is ModalChooseOneTemplate or ClauseCompositionTemplate)
                {
                    var sentence = Instruction(entity.OracleText)!.TrimStart('•', ' ');
                    var alone = new SpellBindContext(new CardEntity
                    {
                        Name = entity.Name, ManaCost = entity.ManaCost, TypeLine = entity.TypeLine, OracleText = sentence,
                    }, caster, o => o, null, null);
                    template = OracleSpellBinder.Registry.OrderedTemplates.FirstOrDefault(t => t.TryBind(alone) is not null);
                }
                if (template is not null && FileDeclaring(template.GetType().Name) is { } templateFile)
                    files.Add(templateFile);
            }
        }
        return files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? FileDeclaring(string typeName) =>
        CoreFiles.Value.FirstOrDefault(f => Regex.IsMatch(CodeOf(f), @"\b(?:class|record)\s+" + Regex.Escape(typeName) + @"\b"));

    /// <summary>The file calls <c>SacrificeChoice.ChooseAsync</c> (or builds
    /// the same question with <c>SacrificeChoice.Decision</c>), or a type
    /// it delegates to does (Sudden Edict is Diabolic Edict's body; an edict
    /// template calls <c>Edict.Spell</c>).</summary>
    private static bool GoesThroughTheChoice(string file, HashSet<string> visited)
    {
        if (!visited.Add(file)) return false;
        var code = CodeOf(file);
        if (code.Contains("SacrificeChoice.ChooseAsync(", StringComparison.Ordinal)) return true;
        // The same question as a decision, for several players who choose in
        // APNAP order before any of them sacrifices (CR 101.4, #4780).
        if (code.Contains("SacrificeChoice.Decision(", StringComparison.Ordinal)) return true;
        foreach (Match m in Regex.Matches(code, @"\b([A-Z][A-Za-z0-9]*(?:Factory|Templates?|Edict))\.[A-Z]"))
        {
            var target = FileDeclaring(m.Groups[1].Value);
            if (target is null || string.Equals(target, file, StringComparison.OrdinalIgnoreCase)) continue;
            if (GoesThroughTheChoice(target, visited)) return true;
        }
        return false;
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
