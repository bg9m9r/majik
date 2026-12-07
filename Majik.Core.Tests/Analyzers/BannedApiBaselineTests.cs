using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.RegularExpressions;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4467 / #4512 — the ratchet. The build already fails when a file uses a banned
/// member more often than its project's BannedApiBaseline.tsv allows; these
/// tests fail when a baseline itself grows, when a ban stops naming a real member
/// and when a guarded project stops being guarded.
/// </summary>
public sealed class BannedApiBaselineTests
{
    /// <summary>Every project with the guard, and the props file it imports.</summary>
    public static TheoryData<string, string> Guarded => new()
    {
        { "Majik.Core", "BannedApi.props" },
        { "Majik.Core.Api", "BannedApi.props" },
        { "Majik.Bot", "BannedApi.GameConstruction.props" },
        { "Majik.TestSupport", "BannedApi.Tests.props" },
        { "Majik.Core.Tests", "BannedApi.Tests.props" },
        { "Majik.Core.Api.Tests", "BannedApi.Tests.props" },
        { "Majik.Bot.Tests", "BannedApi.Tests.props" },
        { "Majik.Bot.Tests.Integration", "BannedApi.Tests.props" },
    };

    /// <summary>The engine and the bot share one set of ceilings; each test
    /// project has its own.</summary>
    private const string Production = "production";

    private static string CeilingGroup(string project) =>
        project is "Majik.Core" or "Majik.Core.Api" or "Majik.Bot" ? Production : project;

    private const string SetZone = "CardInternalExtensions.SetZone(ICard, ZoneType)";
    private const string PushForGame = "GameRegistryScope.PushForGame()";

    /// <summary>
    /// Uses per banned symbol. Lower a number when a change removes uses; never
    /// raise one. A newly banned member adds a line. A group or symbol with no
    /// line allows none.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, int>> Ceilings = new()
    {
        [Production] = new()
        {
            // Game construction (#4512). All in Majik.Core, all removed by #4669:
            // ContinuousEffectsService fallbacks in six factories and RingState;
            // TurnDriver's two bus fallbacks; the empty stacks of two contexts
            // (GameDriver mulligan, SearchSpellFactory); CardDefRuntime's two
            // stand-in controllers and PlayerService.CreatePlayer; the one read of
            // a registry fallback (CastingRestrictions, with #4519).
            ["new ContinuousEffectsService"] = 10,
            ["new EventBus"] = 2,
            ["new Stack"] = 2,
            ["new Player"] = 3,
            ["AmbientRegistryStore<TStore>.Fallback"] = 1,
            // Counters and damage have no raw uses left (#4618).
            // Life
            ["Player.GainLife(int)"] = 80,
            ["Player.LoseLife(int)"] = 99,
            ["Player.LifeTotal.set"] = 3,
            // Tap and untap: none (#4616). Fx.Tap and Fx.Untap are the funnel.
            // Printed power and toughness
            ["Creature.BasePower"] = 21,
            ["Creature.BaseToughness"] = 15,
            // Printed types
            ["ICard.HasType(CardType)"] = 1080,
            ["Card.HasType(CardType)"] = 547,
            ["ICard.HasSubtype(CardSubtype)"] = 217,
            ["Card.HasSubtype(CardSubtype)"] = 135,
            ["ICard.CardTypes"] = 13,
            ["Card.CardTypes"] = 2,
            ["Card.PrintedCardTypes"] = 3,
            ["ICard.Subtypes"] = 5,
            ["Card.Subtypes"] = 25,
            ["Card.PrintedSubtypes"] = 6,
            // Class type tests
            ["class test: Creature"] = 476,
            ["class test: Planeswalker"] = 19,
            ["class test: Land"] = 50,
            ["class test: Enchantment"] = 17,
            ["class test: Artifact"] = 10,
            // Object identity (CR 400.7, #4574): hold an ObjectRef instead
            ["Card.ZoneChangeCount"] = 21,
            ["ConditionalWeakTable keyed by a card"] = 12,
            // Blocking on a task (#4614): the choices made inside a synchronous
            // zone move or replacement (22 enters-tapped lands, the card name
            // chosen as a permanent enters, the CR 616.1 order). No Result, Wait
            // or async void is left.
            ["GetAwaiter().GetResult()"] = 24,
            // One player of several (#4782): the bot's seven "the opponent"
            // reads (#4784), the one defender of the turn driver and of the
            // attack prompt (#4781) and Scavenging Ooze's graveyard pick (#4818).
            ["one player of several"] = 11,
            // Card behaviour that can capture a game (#4624): 4,736 in
            // CardData/Factories, the rest in the binders, spell templates and
            // definitions. 9.6 to 9.9 lower this.
            ["non-static card lambda"] = 5597,
        },
        // Tests: game construction (#4512) and hand-set zones (#4665). 4.8 to
        // 4.12 lower these.
        ["Majik.Core.Tests"] = new()
        {
            [SetZone] = 9235,
            ["Card.Zone.set"] = 1160,
            ["new Player"] = 6488,
            ["new EventBus"] = 1675,
            ["new subclass of EventBus"] = 11,
            ["new ContinuousEffectsService"] = 1562,
            ["new Stack"] = 1356,
            ["new TriggerManager"] = 946,
            ["new ReplacementBus"] = 966,
            ["new ZoneService"] = 765,
            ["new StackResolver"] = 240,
            ["new CombatFlow"] = 43,
            ["new StateBasedActions"] = 54,
            ["new PriorityManager"] = 57,
            ["new TurnDriver"] = 31,
            ["new PriorityLoop"] = 16,
            ["new GameDriver"] = 10,
            [PushForGame] = 1,
        },
    };

    [Fact]
    public void Baseline_NeverGrows()
    {
        var grown = Projects()
            .GroupBy(CeilingGroup)
            .SelectMany(group => group
                .SelectMany(p => Rows(p, "BannedApiBaseline.tsv"))
                .GroupBy(r => r[0])
                .Select(g => (
                    Symbol: g.Key,
                    Uses: g.Sum(r => int.Parse(r[2])),
                    Ceiling: Ceilings.GetValueOrDefault(group.Key)?.GetValueOrDefault(g.Key) ?? 0))
                .Where(s => s.Uses > s.Ceiling)
                .Select(s => $"{group.Key}: {s.Symbol}: {s.Uses} uses, ceiling {s.Ceiling}"));

        grown.Should().BeEmpty("the baseline only shrinks: use the replacement that the build error names");
    }

    [Theory]
    [MemberData(nameof(Guarded))]
    public void BaselineAndFunnelRows_NameRealFiles_OncePerSymbol(string project, string props)
    {
        var baseline = Rows(project, "BannedApiBaseline.tsv").ToList();
        var funnels = Rows(project, "BannedApiFunnels.tsv").ToList();
        var rows = baseline.Concat(funnels).ToList();

        rows.Where(r => !File.Exists(Path.Combine(RepoRoot(), project, r[1]))).Select(r => r[1])
            .Should().BeEmpty("a row for a file that is gone must be removed");
        rows.GroupBy(r => (r[0], r[1])).Where(g => g.Count() > 1).Select(g => g.Key)
            .Should().BeEmpty("a symbol and file are listed once: baseline or funnel, not both");
        baseline.Where(r => int.Parse(r[2]) <= 0).Should().BeEmpty();
        funnels.Where(r => string.IsNullOrWhiteSpace(r[2])).Should().BeEmpty("a funnel says why");
        File.ReadAllText(Path.Combine(RepoRoot(), project, project + ".csproj"))
            .Should().Contain($"Majik.Core.Analyzers\\{props}", "{0} keeps its guard", project);
    }

    [Theory]
    [InlineData("BannedApi.props", "BannedSymbols.txt", "BannedApi.GameConstruction.props")]
    [InlineData("BannedApi.Tests.props", "CountedBans.Tests.txt", "BannedApi.GameConstruction.props")]
    [InlineData("BannedApi.GameConstruction.props", "CountedBans.GameConstruction.txt", "BannedApiBaseline.tsv")]
    public void EachGuardProps_CarriesItsLists(string props, string list, string other)
    {
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core.Analyzers", props))
            .Should().Contain(list).And.Contain(other);
    }

    /// <summary>BannedApiAnalyzers ignores an id that resolves to nothing, so a
    /// typo or a rename would lift the ban silently.</summary>
    [Theory]
    [InlineData("BannedSymbols.txt")]
    [InlineData("CountedBans.GameConstruction.txt")]
    [InlineData("CountedBans.Tests.txt")]
    public void EveryBannedSymbol_ResolvesToAMember_AndSaysWhatToUse(string list)
    {
        var compilation = CoreMetadata();
        var entries = Entries(list);

        entries.Should().NotBeEmpty();
        entries.Where(e => DocumentationCommentId.GetSymbolsForDeclarationId(e.Id, compilation).Length != 1)
            .Select(e => e.Id)
            .Should().BeEmpty();
        entries.Where(e => string.IsNullOrWhiteSpace(e.Message)).Select(e => e.Id)
            .Should().BeEmpty("the message names the funnel or layered read");
        if (list != "BannedSymbols.txt")
        {
            entries.Where(e => !e.Message.Contains("GameBuilder") && !e.Message.Contains("TestGame")).Select(e => e.Id)
                .Should().BeEmpty("the message names the entry point to use instead");
        }
    }

    /// <summary>#4512 — an overload added to a banned type or method must be
    /// banned with it.</summary>
    [Fact]
    public void EveryWayToBuildAGameByHand_IsBanned()
    {
        var compilation = CoreMetadata();
        var banned = Entries("CountedBans.GameConstruction.txt").Select(e => e.Id).ToHashSet();

        var constructors = Majik.Core.Analyzers.ServiceSubclassAnalyzer.GameTypes.SelectMany(name =>
            compilation.GetTypeByMetadataName(name)?.InstanceConstructors.AsEnumerable()
            ?? throw new InvalidOperationException($"{name} is not a type of Majik.Core"));
        var members = new[]
            {
                ("Majik.Core.Game.GameRegistryScope", "PushForGame"),
                ("Majik.Core.Players.Player", "AttachGame"),
                ("Majik.Core.Game.AmbientRegistryStore`1", "Fallback"),
            }
            .SelectMany(m =>
            {
                var found = compilation.GetTypeByMetadataName(m.Item1)!.GetMembers(m.Item2);
                found.Should().NotBeEmpty("{0}.{1} exists, or its line here and in the list goes", m.Item1, m.Item2);
                return found;
            });

        constructors.Cast<ISymbol>().Concat(members)
            .Select(s => s.GetDocumentationCommentId()!)
            .Where(id => !banned.Contains(id))
            .Should().BeEmpty("add the line to CountedBans.GameConstruction.txt");
    }

    /// <summary>MJKB02 finds its setters by name and reports nothing when one is
    /// gone, so a rename would lift the ban silently.</summary>
    [Fact]
    public void RawSetterAnalyzer_SettersResolve()
    {
        var core = typeof(Majik.Core.Cards.Card).Assembly;

        Majik.Core.Analyzers.RawSetterAnalyzer.Setters
            .Where(s => core.GetType(s.Type)?.GetProperty(s.Property) is null)
            .Select(s => $"{s.Type}.{s.Property}")
            .Should().BeEmpty();
    }

    /// <summary>#4574 — MJKB03 finds its types by metadata name and reports
    /// nothing when one is missing, so a rename would lift the ban silently.</summary>
    [Fact]
    public void CardKeyedTableAnalyzer_TypesResolve()
    {
        var core = typeof(Majik.Core.Cards.Card).Assembly;
        Majik.Core.Analyzers.CardKeyedTableAnalyzer.CardTypes.Where(name => core.GetType(name) is null)
            .Should().BeEmpty("every card type MJKB03 checks a key against exists in Majik.Core");
        typeof(System.Runtime.CompilerServices.ConditionalWeakTable<,>).FullName
            .Should().Be(Majik.Core.Analyzers.CardKeyedTableAnalyzer.Table);
    }

    /// <summary>#4782 — the ban finds the player type by metadata name and
    /// reports nothing when it is missing, so a rename would lift it silently.</summary>
    [Fact]
    public void OnePlayerPickAnalyzer_PlayerTypeResolves()
    {
        typeof(Majik.Core.Cards.Card).Assembly.GetType(Majik.Core.Analyzers.OnePlayerPickAnalyzer.PlayerType)
            .Should().Be(typeof(Majik.Core.Players.Player));
    }

    /// <summary>#4458 — MJKB07 finds the move event by metadata name and reports
    /// nothing when it is missing, so a rename would lift the ban silently.</summary>
    [Fact]
    public void DestinationCardAnalyzer_NamesResolve()
    {
        var core = typeof(Majik.Core.Cards.Card).Assembly;
        var moved = core.GetType(Majik.Core.Analyzers.DestinationCardAnalyzer.Event)!;

        new[] { "Card", "ToZone", "ArrivedCard", "DepartedCard" }.Where(p => moved.GetProperty(p) is null)
            .Should().BeEmpty();
        core.GetType(Majik.Core.Analyzers.DestinationCardAnalyzer.Zones)!
            .GetField("Battlefield").Should().NotBeNull();
    }

    /// <summary>#4624 — MJKB09 finds card code by namespace and the types it
    /// treats specially by name, so a rename or a factory elsewhere would lift
    /// the ban silently.</summary>
    [Fact]
    public void CardLambdaAnalyzer_NamesResolve_AndCoversEveryCardFactory()
    {
        var core = typeof(Majik.Core.Cards.Card).Assembly;

        Majik.Core.Analyzers.CardLambdaAnalyzer.BehaviourInterfaces
            .Where(name => core.GetType(name) is null)
            .Should().BeEmpty();
        Majik.Core.Analyzers.CardLambdaAnalyzer.ValueReturningKeepers
            .Where(name => core.GetType(name[..name.LastIndexOf('.')])
                ?.GetMethods().Any(m => m.Name == name[(name.LastIndexOf('.') + 1)..]) != true)
            .Should().BeEmpty();

        var factories = core.GetTypes()
            .Where(t => t.GetCustomAttributes(inherit: false).Any(a => a.GetType().Name == "CardNameAttribute"))
            .ToList();
        factories.Should().NotBeEmpty();
        factories
            .Where(t => !t.Namespace!.StartsWith(
                Majik.Core.Analyzers.CardLambdaAnalyzer.CardNamespace, StringComparison.Ordinal))
            .Should().BeEmpty("a card factory outside the card namespaces is not checked");
    }

    /// <summary>
    /// The baseline is the only way to allow a use. A <c>#pragma</c>, a
    /// <c>[SuppressMessage]</c>, a <c>NoWarn</c> or an editorconfig severity
    /// would silence a ban without a counted row; a file marked generated
    /// (<c>*.g.cs</c>, <c>&lt;auto-generated&gt;</c>) is not analysed at all;
    /// turning analyzers or warnings-as-errors off lifts every ban at once.
    /// </summary>
    [Fact]
    public void NoBanIsSilencedOutsideTheBaseline()
    {
        var root = RepoRoot();
        var ids = new Regex(@"RS0030|MJKB0\d|MJKSUP0\d");
        var bareDisable = new Regex(@"#pragma\s+warning\s+disable\s*(//.*)?$", RegexOptions.Multiline);
        var generated = new Regex(@"<auto-generated", RegexOptions.IgnoreCase);
        var switchedOff = new Regex(
            @"<(RunAnalyzers|RunAnalyzersDuringBuild|TreatWarningsAsErrors)>\s*false|<WarningsNotAsErrors>|<NoWarn>[^<]*(RS0030|MJKB)",
            RegexOptions.IgnoreCase);

        var guardedFiles = Projects()
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();
        var rootConfig = Directory.EnumerateFiles(root)
            .Where(f => Path.GetFileName(f) is ".editorconfig" or "Directory.Build.props" or "Directory.Build.targets"
                        || f.EndsWith(".globalconfig", StringComparison.OrdinalIgnoreCase));

        var offenders = new List<string>();
        foreach (var file in guardedFiles.Concat(rootConfig))
        {
            var name = Path.GetFileName(file);
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (name.EndsWith(".tsv", StringComparison.Ordinal) || name.EndsWith(".gz", StringComparison.Ordinal)) continue;
            if (Regex.IsMatch(name, @"\.(g|generated|designer|g\.i)\.cs$", RegexOptions.IgnoreCase))
            {
                offenders.Add($"{relative}: generated-code file name (not analysed)");
                continue;
            }

            if (!(name.EndsWith(".cs", StringComparison.Ordinal) || name.EndsWith("proj", StringComparison.Ordinal)
                  || name.EndsWith(".props", StringComparison.Ordinal) || name.EndsWith(".targets", StringComparison.Ordinal)
                  || name.EndsWith("config", StringComparison.Ordinal)))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            // The two files that test the guard name the ids they test.
            var testsTheGuard = relative.StartsWith("Majik.Core.Tests/Analyzers/BannedApi", StringComparison.Ordinal);
            if (!testsTheGuard && ids.IsMatch(text)) offenders.Add($"{relative}: names a banned-API diagnostic id");
            if (!testsTheGuard && name.EndsWith(".cs", StringComparison.Ordinal) && bareDisable.IsMatch(text))
                offenders.Add($"{relative}: #pragma warning disable with no id");
            if (!testsTheGuard && name.EndsWith(".cs", StringComparison.Ordinal) && generated.IsMatch(text))
                offenders.Add($"{relative}: marked <auto-generated> (not analysed)");
            if (!testsTheGuard && switchedOff.IsMatch(text)) offenders.Add($"{relative}: turns analyzers or warnings-as-errors off");
        }

        offenders.Should().BeEmpty(
            "a banned use is allowed only by a row in BannedApiBaseline.tsv or BannedApiFunnels.tsv; use the replacement the error names");
    }

    private static IEnumerable<string> Projects() => Guarded.Select(row => (string)row[0]);

    private static List<(string Id, string Message)> Entries(string list) =>
        File.ReadAllLines(Path.Combine(RepoRoot(), "Majik.Core.Analyzers", list))
            .Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal))
            .Select(l => l.Split(';', 2))
            .Select(e => (e[0], e.Length > 1 ? e[1] : string.Empty))
            .ToList();

    private static CSharpCompilation CoreMetadata()
    {
        var core = MetadataReference.CreateFromFile(typeof(Majik.Core.Cards.Card).Assembly.Location);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => !p.EndsWith("Majik.Core.dll", StringComparison.OrdinalIgnoreCase))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .Append(core);
        return CSharpCompilation.Create(
            "ZzBannedSymbols",
            references: references,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
    }

    private static IEnumerable<string[]> Rows(string project, string file) =>
        File.ReadAllLines(Path.Combine(RepoRoot(), project, file))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
