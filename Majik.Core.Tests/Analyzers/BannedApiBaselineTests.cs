using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Majik.TestSupport;
using System.Text.RegularExpressions;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4467 / #4512 — the ratchet. The build already fails when a file uses a banned
/// member more often than its project's BannedApiBaseline.tsv allows; these
/// tests fail when a baseline itself grows, when a ban stops naming a real member
/// and when a guarded project stops being guarded.
/// </summary>
[Trait("Category", "Guard")]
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

    /// <summary>The engine and the bot are counted together; each test
    /// project on its own.</summary>
    private const string Production = "production";

    private static string CeilingGroup(string project) =>
        project is "Majik.Core" or "Majik.Core.Api" or "Majik.Bot" ? Production : project;

    /// <summary>
    /// #4869 — uses per banned symbol, summed over a group's baselines, against
    /// the same sum on main: no total is checked in, so two changes that each
    /// lower one never meet on a line. A rise fails; a newly banned member is a
    /// row in <c>ratchet-growth.tsv</c> (see <see cref="Ratchet"/>).
    /// </summary>
    [Fact]
    public void Baseline_NeverGrows()
    {
        Ratchet.Rises("banned-api", Totals).Should().BeEmpty(
            "the baseline only shrinks: use the replacement that the build error names");
    }

    /// <summary>"group: symbol" to its uses in a tree's baselines.</summary>
    private static IReadOnlyDictionary<string, int> Totals(Ratchet.ITree tree) =>
        Projects()
            .SelectMany(p => Ratchet.Rows(tree.Read($"{p}/BannedApiBaseline.tsv"))
                .Select(r => (Key: $"{CeilingGroup(p)}: {r[0]}", Uses: int.Parse(r[2]))))
            .GroupBy(r => r.Key)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Uses));

    /// <summary>The comparison with main fails on a rise, takes a growth row
    /// for exactly that rise and asks for the row back once it is spent.</summary>
    [Fact]
    public void TheComparisonWithMain_FailsOnARise_AndTakesAGrowthRowOnce()
    {
        var main = new Dictionary<string, int> { ["a"] = 5, ["b"] = 2 };
        IReadOnlyList<string> Compare(Dictionary<string, int> now, params Ratchet.Growth[] growth) =>
            Ratchet.Compare("test", now, main, growth);

        Compare(new() { ["a"] = 5, ["b"] = 1 }).Should().BeEmpty("level and lower pass");
        Compare(new() { ["b"] = 2 }).Should().BeEmpty("a key that is gone passes");
        Compare(new() { ["a"] = 6, ["b"] = 2 }).Should().ContainSingle().Which.Should().Contain("a: 6, and 5 on main");
        Compare(new() { ["a"] = 5, ["b"] = 2, ["c"] = 1 }).Should().ContainSingle("a new key is a rise from none");

        Compare(new() { ["a"] = 7, ["b"] = 2 }, new Ratchet.Growth("a", 5, 7)).Should().BeEmpty();
        Compare(new() { ["a"] = 8, ["b"] = 2 }, new Ratchet.Growth("a", 5, 7)).Should().ContainSingle("over the row");
        Compare(new() { ["a"] = 7, ["b"] = 2 }, new Ratchet.Growth("a", 4, 7)).Should().ContainSingle("the row is for another main");
        Compare(new() { ["a"] = 5, ["b"] = 2, ["c"] = 3 }, new Ratchet.Growth("c", 0, 3)).Should().BeEmpty("a newly banned member");
        Compare(new() { ["a"] = 5, ["b"] = 2 }, new Ratchet.Growth("a", 5, 7)).Should().ContainSingle()
            .Which.Should().Contain("spent");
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
    [InlineData("BannedApi.props", "BannedSymbols.txt", "BannedApi.Payment.props")]
    [InlineData("BannedApi.Payment.props", "CountedBans.Payment.txt", "AdditionalFiles")]
    [InlineData("BannedApi.Payment.props", "CountedBans.Stack.txt", "AdditionalFiles")]
    [InlineData("BannedApi.Tests.props", "CountedBans.Diagnostics.txt", "BannedApi.GameConstruction.props")]
    [InlineData("BannedApi.PlayerPick.props", "PlayerPickGuard.txt", "AdditionalFiles")]
    [InlineData("BannedApi.Diagnostics.props", "CountedBans.Diagnostics.txt", "Majik.Core.Analyzers.csproj")]
    public void EachGuardProps_CarriesItsLists(string props, string list, string other)
    {
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core.Analyzers", props))
            .Should().Contain(list).And.Contain(other);
    }

    /// <summary>#4599 — the bot pays costs too, and imports no engine list.</summary>
    [Fact]
    public void TheBot_HasThePaymentGuard()
    {
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Bot", "Majik.Bot.csproj"))
            .Should().Contain(@"Majik.Core.Analyzers\BannedApi.Payment.props");
    }

    /// <summary>#4784 — and the engine's one-player rule, outside Frozen/.</summary>
    [Fact]
    public void TheBot_HasThePlayerPickGuard()
    {
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Bot", "Majik.Bot.csproj"))
            .Should().Contain(@"Majik.Core.Analyzers\BannedApi.PlayerPick.props");
        File.ReadLines(Path.Combine(RepoRoot(), "Majik.Bot", "BannedApiFunnels.tsv"))
            .Where(l => l.StartsWith("one player of several", StringComparison.Ordinal))
            .Should().OnlyContain(l => l.Contains("	Frozen/", StringComparison.Ordinal));
    }

    /// <summary>#5023 — the legacy server's tests have no counted baseline, so
    /// they are not in <see cref="Guarded"/>; they keep the sink ban.</summary>
    [Fact]
    public void TheServerTests_KeepTheFaultSinkGuard()
    {
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Server.Tests", "Majik.Server.Tests.csproj"))
            .Should().Contain("Majik.Core.Analyzers\\BannedApi.Diagnostics.props");
    }

    /// <summary>BannedApiAnalyzers ignores an id that resolves to nothing, so a
    /// typo or a rename would lift the ban silently.</summary>
    [Theory]
    [InlineData("BannedSymbols.txt")]
    [InlineData("CountedBans.GameConstruction.txt")]
    [InlineData("CountedBans.Tests.txt")]
    [InlineData("CountedBans.Payment.txt")]
    [InlineData("CountedBans.Stack.txt")]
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
        if (list == "CountedBans.Payment.txt")
        {
            entries.Where(e => !e.Message.Contains("Payment.")).Select(e => e.Id)
                .Should().BeEmpty("the message names the one payment path");
        }
        else if (list == "CountedBans.Stack.txt")
        {
            entries.Where(e => !e.Message.Contains("Pipeline")).Select(e => e.Id)
                .Should().BeEmpty("the message names the way onto the stack");
        }
        else if (list != "BannedSymbols.txt")
        {
            entries.Where(e => !e.Message.Contains("GameBuilder") && !e.Message.Contains("TestGame")).Select(e => e.Id)
                .Should().BeEmpty("the message names the entry point to use instead");
        }
    }

    /// <summary>#4600 — every cost of the game is paid through
    /// <c>Payment</c> (CR 601.2h, 602.2b, 605.3a, 508.1j, 118.3): no use of a
    /// payment ban is baselined, in the engine, its API or the bot. A new
    /// bypass is not a row to add; it is a TotalCost to pay.</summary>
    [Theory]
    [InlineData("Majik.Core")]
    [InlineData("Majik.Core.Api")]
    [InlineData("Majik.Bot")]
    public void NoPaymentBypass_IsBaselined(string project)
    {
        var banned = PaymentBans();

        Rows(project, "BannedApiBaseline.tsv")
            .Where(r => banned.Any(b => r[0].StartsWith(b, StringComparison.Ordinal)))
            .Select(r => $"{r[0]} in {r[1]}")
            .Should().BeEmpty("pay it through Payment (a TotalCost and a PaymentPlan)");
    }

    /// <summary>#4600 — the ways through the payment bans are Payment itself,
    /// the player's own pool, and a cost whose two faces call each other; and
    /// the source search is constructed in one place.</summary>
    [Fact]
    public void ThePaymentBans_AreOpenOnlyToPayment()
    {
        var banned = PaymentBans();
        var open = new[] { "Majik.Core", "Majik.Core.Api" }
            .SelectMany(project => Rows(project, "BannedApiFunnels.tsv").Select(r => (Project: project, Symbol: r[0], File: r[1])))
            .Where(r => banned.Any(b => r.Symbol.StartsWith(b, StringComparison.Ordinal)))
            .ToList();

        open.Should().OnlyContain(r => r.Project == "Majik.Core" && (r.File.StartsWith("Payments/", StringComparison.Ordinal)
            || r.File == "Players/Player.cs"
            || (r.Symbol == "IAdditionalCost.Pay(Player)" && r.File.StartsWith("Costs/", StringComparison.Ordinal))));
        open.Where(r => r.Symbol == "new ManaPaymentResolver").Select(r => r.File)
            .Should().Equal("Payments/PaymentContext.cs");
    }

    /// <summary>#4608 — a spell or ability gets onto the stack as the last
    /// stage of its proposal (CR 601.2i, 602.2b), a triggered ability from the
    /// trigger drain (CR 603.3) and a copy from the copier (CR 707.10), each
    /// through OntoTheStack.Put. Nothing else pushes, and no use is baselined.</summary>
    [Fact]
    public void TheStackPushBan_IsOpenOnlyToTheCommitStages()
    {
        const string push = "Stack.Push(";
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" })
        {
            Rows(project, "BannedApiBaseline.tsv")
                .Where(r => r[0].StartsWith(push, StringComparison.Ordinal))
                .Select(r => $"{r[0]} in {r[1]}")
                .Should().BeEmpty("a spell or ability is pushed by its pipeline's last stage, never from elsewhere");
        }

        Rows("Majik.Core", "BannedApiFunnels.tsv")
            .Where(r => r[0].StartsWith(push, StringComparison.Ordinal))
            .Select(r => r[1])
            .Should().BeEquivalentTo(
                // #5300 — the one way onto the stack, which announces the
                // object's targets; BecomeCast, BecomeActivated, the trigger
                // drain and SpellCopier call it.
                "Stack/OntoTheStack.cs");
    }

    /// <summary>The names a baseline row starts with for each member of
    /// CountedBans.Payment.txt.</summary>
    private static List<string> PaymentBans() =>
        Entries("CountedBans.Payment.txt").Select(e =>
        {
            var member = e.Id[2..e.Id.IndexOf('(')];
            var parts = member.Split('.');
            return parts[^1] == "#ctor" ? $"new {parts[^2]}" : $"{parts[^2]}.{parts[^1]}(";
        }).ToList();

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
