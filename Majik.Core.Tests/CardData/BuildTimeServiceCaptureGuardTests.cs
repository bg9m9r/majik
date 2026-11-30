using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// The class behind the Roiling Vortex leak found in review of #3984: an
/// effect that registers a replacement or continuous effect, or a trigger,
/// through a game service captured when the card was BUILT. Card objects
/// and their abilities are shared with the bot's simulated games (the
/// cloner shares ability references), so such an effect, resolving in a
/// simulation, registers on the LIVE game. An effect must register on the
/// game it resolves in: <c>ResolvingGame.Replacements(ctx)</c>, the
/// resolving players' bus.
///
/// <para>The scan: in the card factories and binders (not spell
/// definitions, which are bound per cast with the casting game's services),
/// an invocation of <c>Register*</c> / <c>Add*</c> on a parameter typed
/// <c>ReplacementBus</c>, <c>ContinuousEffectsService</c> or
/// <c>TriggerManager</c>, made inside a lambda (an effect body, which runs
/// at resolution rather than at build). The sites still doing it are a
/// shrink-only list, filed under the class item.</para>
/// </summary>
public sealed class BuildTimeServiceCaptureGuardTests(ITestOutputHelper output)
{
    private static readonly string[] ServiceTypes = ["ReplacementBus", "ContinuousEffectsService", "TriggerManager"];

    /// <summary>Files whose effect bodies still register through a build-time
    /// service, with their site counts. Shrink-only: remove a file when it is
    /// fixed, never add one.</summary>
    private static readonly Dictionary<string, int> Known = new(StringComparer.Ordinal)
    {
        ["AdantoVanguardFactory.cs"] = 1,
        ["AngerOfTheGodsFactory.cs"] = 1,
        ["ArchmagesCharmFactory.cs"] = 1,
        ["AshiokDreamRenderFactory.cs"] = 1,
        ["BeckFactory.cs"] = 1,
        ["BlinkmothNexusFactory.cs"] = 1,
        ["BoromirWardenOfTheTowerFactory.cs"] = 1,
        ["BorosCharmFactory.cs"] = 1,
        ["BurrentonForgeTenderFactory.cs"] = 1,
        ["CardDefRuntime.cs"] = 4,
        ["CaveOfTheFrostDragonFactory.cs"] = 2,
        ["CelestialColonnadeFactory.cs"] = 2,
        ["ChandraTorchOfDefianceFactory.cs"] = 1,
        ["ClauseCompositionTemplate.cs"] = 2,
        ["CrawlingBarrensFactory.cs"] = 2,
        ["CreepingTarPitFactory.cs"] = 3,
        ["DauntlessBodyguardFactory.cs"] = 1,
        ["DauntlessVeteranFactory.cs"] = 1,
        ["DeflectingPalmFactory.cs"] = 1,
        ["DenOfTheBugbearFactory.cs"] = 2,
        ["DestinySpinnerFactory.cs"] = 2,
        ["DreadStatuaryFactory.cs"] = 2,
        ["EldraziMimicFactory.cs"] = 1,
        ["EnduringCourageFactory.cs"] = 2,
        ["EscapeTunnelFactory.cs"] = 1,
        ["FacelessHavenFactory.cs"] = 2,
        ["FaerieConclaveFactory.cs"] = 2,
        ["FavoredHopliteFactory.cs"] = 1,
        ["FearOfTheDarkFactory.cs"] = 2,
        ["FestivalCrasherFactory.cs"] = 1,
        ["ForbiddingWatchtowerFactory.cs"] = 2,
        ["FoundryStreetDenizenFactory.cs"] = 1,
        ["FrostwalkBastionFactory.cs"] = 2,
        ["GalvanicIterationFactory.cs"] = 1,
        ["GhituEncampmentFactory.cs"] = 2,
        ["GingerbruteFactory.cs"] = 1,
        ["GlimpseTheImpossibleFactory.cs"] = 1,
        ["GraveyardExileBinder.cs"] = 1,
        ["GreatHallOfTheBiblioplexFactory.cs"] = 3,
        ["GuardianIdolFactory.cs"] = 2,
        ["HallOfStormGiantsFactory.cs"] = 2,
        ["HallowedMoonlightFactory.cs"] = 1,
        ["HissingQuagmireFactory.cs"] = 2,
        ["HiveOfTheEyeTyrantFactory.cs"] = 2,
        ["HostileDesertFactory.cs"] = 2,
        ["InkmothNexusFactory.cs"] = 1,
        ["JeskaiCharmFactory.cs"] = 2,
        ["KaitoBaneOfNightmaresFactory.cs"] = 1,
        ["KappaCannoneerFactory.cs"] = 1,
        ["KikiJikiMirrorBreakerFactory.cs"] = 1,
        ["KilnFiendFactory.cs"] = 1,
        ["KothOfTheHammerFactory.cs"] = 3,
        ["LairOfTheHydraFactory.cs"] = 2,
        ["LandActivatedAbilityBinder.cs"] = 5,
        ["LavaclawReachesFactory.cs"] = 2,
        ["LilianaTheLastHopeFactory.cs"] = 1,
        ["LiquimetalCoatingFactory.cs"] = 1,
        ["LlanowarLoamspeakerFactory.cs"] = 2,
        ["LumberingFallsFactory.cs"] = 2,
        ["ManlandBinder.cs"] = 14,
        ["MimeoplasmReveredOneFactory.cs"] = 2,
        ["MishrasBaubleFactory.cs"] = 1,
        ["MishrasFactoryFactory.cs"] = 2,
        ["MishrasFoundryFactory.cs"] = 2,
        ["MutavaultFactory.cs"] = 2,
        ["NecropotenceFactory.cs"] = 1,
        ["NeedleSpiresFactory.cs"] = 2,
        ["OkoThiefOfCrownsFactory.cs"] = 4,
        ["PheliaExuberantShepherdFactory.cs"] = 1,
        ["PlumecreedEscortFactory.cs"] = 1,
        ["PrizedAmalgamFactory.cs"] = 1,
        ["RagingRavineFactory.cs"] = 3,
        ["RattlechainsFactory.cs"] = 1,
        ["RestlessAnchorageFactory.cs"] = 2,
        ["RestlessApparitionFactory.cs"] = 1,
        ["RestlessBivouacFactory.cs"] = 2,
        ["RestlessBonesFactory.cs"] = 1,
        ["RestlessCottageFactory.cs"] = 2,
        ["RestlessFortressFactory.cs"] = 2,
        ["RestlessPrairieFactory.cs"] = 3,
        ["RestlessReefFactory.cs"] = 2,
        ["RestlessRidgelineFactory.cs"] = 3,
        ["RestlessSpireFactory.cs"] = 2,
        ["RestlessVentsFactory.cs"] = 2,
        ["RestlessVinestalkFactory.cs"] = 3,
        ["RoguesPassageFactory.cs"] = 1,
        ["SaffiEriksdotterFactory.cs"] = 1,
        ["SandstormSalvagerFactory.cs"] = 1,
        ["SelflessSpiritFactory.cs"] = 1,
        ["SepticRatsFactory.cs"] = 1,
        ["ShadowspearFactory.cs"] = 2,
        ["ShamblingVentFactory.cs"] = 2,
        ["ShefetDunesFactory.cs"] = 1,
        ["SimicCharmFactory.cs"] = 1,
        ["SoulstoneSanctuaryFactory.cs"] = 2,
        ["SpawningPoolFactory.cs"] = 3,
        ["SplinterTwinFactory.cs"] = 1,
        ["StalkingStonesFactory.cs"] = 2,
        ["StirringWildwoodFactory.cs"] = 2,
        ["SvogthosTheRestlessTombFactory.cs"] = 3,
        ["TeferiHeroOfDominariaFactory.cs"] = 2,
        ["TezzeretAgentOfBolasFactory.cs"] = 2,
        ["TheMycosynthGardensFactory.cs"] = 1,
        ["ThespiansStageFactory.cs"] = 1,
        ["TouchTheSpiritRealmFactory.cs"] = 1,
        ["TreetopVillageFactory.cs"] = 2,
        ["UmezawasJitteFactory.cs"] = 1,
        ["UrzasBaubleFactory.cs"] = 1,
        ["VivienChampionOfTheWildsFactory.cs"] = 1,
        ["WanderingFumaroleFactory.cs"] = 4,
        ["WerewolfPackLeaderFactory.cs"] = 3,
        ["WhirlerRogueFactory.cs"] = 1,
        ["WildwoodMentorFactory.cs"] = 1,
        ["WishclawTalismanFactory.cs"] = 1,
        ["WrennsResolveFactory.cs"] = 1,
        ["YawgmothsWillFactory.cs"] = 1,
    };

    internal sealed record Site(string File, int Line, string Service, string Call);

    internal static IEnumerable<Site> Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var method in root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
        {
            if (method.ParameterList is null) continue;
            // A spell definition is bound per cast with the casting game's
            // services (the bind context), so what it captures is that game's.
            if (method is MethodDeclarationSyntax { ReturnType: var rt } && rt.ToString().EndsWith("SpellDefinition", StringComparison.Ordinal)) continue;
            var services = method.ParameterList.Parameters
                .Where(p => p.Type is not null && ServiceTypes.Contains(p.Type.ToString().TrimEnd('?').Split('.').Last()))
                .ToDictionary(p => p.Identifier.ValueText, p => p.Type!.ToString().TrimEnd('?').Split('.').Last());
            if (services.Count == 0) continue;
            foreach (var inv in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!InAnEffectBody(inv, method)) continue;
                var (receiver, name) = inv.Expression switch
                {
                    MemberAccessExpressionSyntax m => (m.Expression, m.Name.Identifier.ValueText),
                    MemberBindingExpressionSyntax b when inv.Parent is ConditionalAccessExpressionSyntax c
                        => (c.Expression, b.Name.Identifier.ValueText),
                    _ => ((ExpressionSyntax?)null, ""),
                };
                if (receiver is IdentifierNameSyntax id && services.TryGetValue(id.Identifier.ValueText, out var type)
                    && (name.StartsWith("Register", StringComparison.Ordinal) || name.StartsWith("Add", StringComparison.Ordinal)))
                    yield return new Site(file, inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1, type, name);

                // The service handed on from an effect body to a helper that
                // registers through it (ManlandBinder's granted abilities).
                foreach (var arg in inv.ArgumentList.Arguments)
                {
                    if (arg.Expression is not IdentifierNameSyntax passed || !services.TryGetValue(passed.Identifier.ValueText, out var passedType)) continue;
                    if (IsResolvingGame(inv)) continue;
                    yield return new Site(file, arg.GetLocation().GetLineSpan().StartLinePosition.Line + 1, passedType, "passed to " + inv.Expression);
                }
            }
        }
    }

    private static bool IsResolvingGame(InvocationExpressionSyntax inv) =>
        inv.Expression is MemberAccessExpressionSyntax { Expression: var on } && on.ToString().EndsWith("ResolvingGame", StringComparison.Ordinal);

    /// <summary>Inside a lambda of the method: an effect body, run at
    /// resolution. A battlefield registration (<c>WhileOnBattlefield</c>) is
    /// not one: the card makes it from its own zone, and a simulated copy of
    /// the card has none (it carries the live game's over, #4029).</summary>
    private static bool InAnEffectBody(SyntaxNode node, SyntaxNode method)
    {
        var lambda = node.Ancestors().TakeWhile(a => a != method).OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault();
        if (lambda is null) return false;
        return lambda.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax host } }
            || !(host.Expression.ToString().EndsWith("AddBattlefieldRegistration", StringComparison.Ordinal)
                 || host.Expression.ToString().EndsWith("WhileOnBattlefield", StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    internal static List<Site> ScanRepo()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core", "CardData");
        return Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Scan(File.ReadAllText(f), Path.GetFileName(f)))
            .ToList();
    }

    [Fact]
    public void NoEffectBody_RegistersThroughAServiceCapturedAtBuild_BeyondTheKnownList()
    {
        var sites = ScanRepo();
        var byFile = sites.GroupBy(s => s.File).ToDictionary(g => g.Key, g => g.Count());
        var inventory = Environment.GetEnvironmentVariable("MAJIK_CAPTURE_INVENTORY");
        if (!string.IsNullOrEmpty(inventory))
            File.WriteAllLines(inventory, sites.Select(s => $"{s.File}\t{s.Line}\t{s.Service}\t{s.Call}"));
        output.WriteLine($"{sites.Count} sites in {byFile.Count} files");

        byFile.Where(kv => !Known.TryGetValue(kv.Key, out var n) || kv.Value > n)
            .Select(kv => $"{kv.Key}: {kv.Value}")
            .Should().BeEmpty("an effect registers on the game it resolves in (ResolvingGame), never a bus captured at build");
        Known.Where(kv => !byFile.TryGetValue(kv.Key, out var n) || n < kv.Value)
            .Select(kv => kv.Key)
            .Should().BeEmpty("a fixed file leaves the list (shrink-only): lower or remove its entry");
    }

    [Fact]
    public void TheScan_FlagsARegistrationInAnEffectBody_AndNotOneAtBuild()
    {
        const string src = """
            class F {
                static void Create(ReplacementBus? replacements, TriggerManager triggers) {
                    triggers.RegisterTriggeredAbility(null);
                    var e = new Effect("x", () => { replacements?.Register(null); });
                }
            }
            """;
        var sites = Scan(src, "F.cs").ToList();
        sites.Should().ContainSingle().Which.Call.Should().Be("Register");
    }
}
