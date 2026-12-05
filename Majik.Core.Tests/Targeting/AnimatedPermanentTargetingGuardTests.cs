using FluentAssertions;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4348 — the class behind "Agatha's Soul Cauldron did not offer the land
/// Badgermole Cub earthbended": a creature-target candidate pool or legality
/// check that classifies by the C# class the engine built the object as
/// (<c>OfType&lt;Creature&gt;()</c>, <c>is Creature</c>) or by its printed types
/// (<c>Card.HasType(CardType.Creature)</c>) instead of its current
/// characteristics. CR 205.1b / 613.1d: an animated land is a creature, so it
/// is a legal "target creature".
///
/// <para>Two guards. The behavioural one proves the shared mechanisms — the
/// central candidate pool (<see cref="TargetCandidateService"/>), its
/// resolution re-check predicate, and the data-driven
/// <see cref="TargetFilters"/> — offer and accept a land animated by two
/// different sources (earthbend, and a manland's own animation). The source
/// scan covers every bespoke candidate gatherer in Majik.Core: a
/// <c>CandidateGatherer</c> that tests the class or the printed type is a
/// site; the files that still have one are a shrink-only list (#4351).</para>
/// </summary>
public sealed class AnimatedPermanentTargetingGuardTests(ITestOutputHelper output)
{
    // ── Behavioural guard over the shared mechanisms ────────────────────

    private sealed record World(GameContext Ctx, Player Alice, Player Bob, Permanent Animated, Permanent PlainLand);

    /// <summary>Alice controls a land animated by <paramref name="animate"/> and a
    /// plain land; Bob controls a creature. A layers service is wired.</summary>
    private static World Build(Action<Land, Player, ContinuousEffectsService> animate)
    {
        var alice = new Player("Alice", 20);
        var bob = new Player("Bob", 20);
        var svc = new ContinuousEffectsService();
        Land MakeLand(string name)
        {
            var land = new Land(name) { Owner = alice, Controller = alice, Zone = ZoneType.Battlefield, ActiveEffects = svc };
            alice.Zones.Battlefield.AddCard(land);
            return land;
        }
        var animated = MakeLand("Underground Mortuary");
        var plain = MakeLand("Forest");
        var bear = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = bob, Controller = bob, Zone = ZoneType.Battlefield, ActiveEffects = svc };
        bob.Zones.Battlefield.AddCard(bear);
        animate(animated, alice, svc);
        var ctx = new GameContext(alice, new[] { alice, bob }, alice, 1, StepStateType.PreCombatMain, new Majik.Core.Stack.Stack());
        return new World(ctx, alice, bob, animated, plain);
    }

    public static TheoryData<string> AnimationSources => new() { "earthbend", "manland" };

    private static World BuildWith(string source) => source switch
    {
        // CR 701.59a — earthbend 1: a 0/0 creature with haste, still a land, with a +1/+1 counter.
        "earthbend" => Build((land, alice, svc) => EarthbendAction.Apply(land, alice, 1, svc)),
        // A manland's own ability (Mutavault): a 2/2 creature until end of turn, still a land.
        "manland" => Build((land, _, svc) => AnimateLandEffect.Register(svc, land, CardSubtype.Shapeshifter, 2, 2, grantsHaste: false)),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static readonly string[] CreatureTargetDescriptions =
    [
        "target creature",
        "target creature you control",
        "up to one target creature",
        "any target",
        "target creature or player",
        "target creature or planeswalker",
        "target nonblack creature",
        "target creature with power 2 or less",
        "target artifact, creature, or land",
    ];

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void TheCentralPool_OffersTheAnimatedLand_ForEveryCreatureTarget_AndNotThePlainLand(string source)
    {
        var w = BuildWith(source);
        w.Animated.IsEffectivelyCreature().Should().BeTrue($"{source} animated the land");
        foreach (var d in CreatureTargetDescriptions)
        {
            var pool = TargetCandidateService.GatherCandidates(d, w.Ctx, w.Alice);
            pool.Should().Contain(w.Animated, $"\"{d}\": an animated land is a creature (CR 205.1b, 613.1d)");
            if (!d.Contains("land")) pool.Should().NotContain(w.PlainLand, $"\"{d}\": a land that is not animated is not a creature");
        }
    }

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void TheResolutionRecheck_KeepsTheAnimatedLandLegal(string source)
    {
        var w = BuildWith(source);
        foreach (var d in CreatureTargetDescriptions)
        {
            var legal = TargetCandidateService.BuildLegalityPredicate(d);
            legal.Should().NotBeNull(d);
            legal!(w.Animated).Should().BeTrue($"\"{d}\": still a creature as the spell resolves (CR 608.2b)");
        }
        TargetCandidateService.BuildLegalityPredicate("target creature")!(w.PlainLand).Should().BeFalse();
    }

    [Fact]
    public void AManlandWhoseAnimationEnded_IsNoLongerACreatureTarget()
    {
        // CR 514.2 / 613.1d — "until end of turn" ends at cleanup: the land is
        // no longer a creature, so neither the pool, the re-check nor the
        // data-driven filter treats it as one.
        var w = Build((land, _, svc) => AnimateLandEffect.Register(svc, land, CardSubtype.Shapeshifter, 2, 2,
            grantsHaste: false, expiresAtEndOfTurn: true));
        w.Animated.IsEffectivelyCreature().Should().BeTrue("animated until end of turn");
        TargetCandidateService.GatherCandidates("target creature", w.Ctx, w.Alice).Should().Contain(w.Animated);
        w.Animated.ActiveEffects!.ExpireEndOfTurn();
        w.Animated.IsEffectivelyCreature().Should().BeFalse("the animation ended");
        foreach (var d in CreatureTargetDescriptions.Where(d => !d.Contains("land")))
        {
            TargetCandidateService.GatherCandidates(d, w.Ctx, w.Alice).Should().NotContain(w.Animated, d);
            TargetCandidateService.BuildLegalityPredicate(d)!(w.Animated).Should().BeFalse(d);
        }
        foreach (var f in CreatureFilters)
            TargetFilters.Matches(f, w.Animated).Should().BeFalse(f);
    }

    private static readonly string[] CreatureFilters =
    [
        "creature", "creature_you_control", "creature_you_dont_control", "any", "any_target",
        "creature_or_player", "creature_or_planeswalker_you_control", "creature_enchantment_or_planeswalker",
        "non_fox_creature",
    ];

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void TheDataDrivenFilters_MatchTheAnimatedLand(string source)
    {
        var w = BuildWith(source);
        foreach (var f in CreatureFilters)
        {
            TargetFilters.Matches(f, w.Animated).Should().BeTrue($"filter \"{f}\": an animated land is a creature");
            TargetFilters.Matches(f, w.PlainLand).Should().BeFalse($"filter \"{f}\": a plain land is not");
        }
        TargetFilters.Matches("noncreature_artifact_or_enchantment", w.Animated).Should().BeFalse();
    }

    // ── Source scan over every candidate gatherer ───────────────────────

    /// <summary>
    /// Files whose candidate gatherers still classify a creature (or
    /// planeswalker) target by class or printed type, with the site count.
    /// Shrink-only: lower or remove an entry when its file is fixed, never add
    /// one. Each needs its gatherer AND its resolution re-check moved to
    /// <see cref="CurrentTypes"/>, and an effect that can act on a non-Creature
    /// permanent (#4352): filed as #4351.
    /// </summary>
    private static readonly Dictionary<string, int> Known = new(StringComparer.Ordinal)
    {
        ["AbolethSpawnFactory.cs"] = 1,
        ["AbradeFactory.cs"] = 1,
        ["AbueloAncestralEchoFactory.cs"] = 1,
        ["AcrobaticManeuverFactory.cs"] = 1,
        ["ApostlesBlessingFactory.cs"] = 1,
        ["BakeIntoAPieFactory.cs"] = 1,
        ["BalefulMasteryFactory.cs"] = 2,
        ["BantCharmFactory.cs"] = 1,
        ["BedevilFactory.cs"] = 2,
        ["BefoulFactory.cs"] = 1,
        ["BigGameHunterFactory.cs"] = 1,
        ["BileBlightFactory.cs"] = 1,
        ["BitterTriumphFactory.cs"] = 2,
        ["BituminousBlastFactory.cs"] = 1,
        ["BloodchiefsThirstFactory.cs"] = 2,
        ["BoneShardsFactory.cs"] = 2,
        ["CaretakersTalentFactory.cs"] = 1,
        ["CastDownFactory.cs"] = 1,
        ["CatharticPyreFactory.cs"] = 2,
        ["CharmingPrinceFactory.cs"] = 1,
        ["CloudshiftFactory.cs"] = 1,
        ["CoilingRebirthFactory.cs"] = 1,
        ["ColossalSkyturtleFactory.cs"] = 1,
        ["CranialPlatingFactory.cs"] = 1,
        ["CutDownFactory.cs"] = 1,
        ["DarkBanishingFactory.cs"] = 1,
        ["DarkWitheringFactory.cs"] = 1,
        ["DeadGoneFactory.cs"] = 2,
        ["DeadshotMinotaurFactory.cs"] = 1,
        ["DefibrillatingCurrentFactory.cs"] = 2,
        ["DefileFactory.cs"] = 1,
        ["DemonicDreadFactory.cs"] = 1,
        ["DesertFactory.cs"] = 1,
        ["DisfigureFactory.cs"] = 1,
        ["DismemberFactory.cs"] = 1,
        ["DispatchFactory.cs"] = 1,
        ["DoomBladeFactory.cs"] = 1,
        ["DreadboreFactory.cs"] = 2,
        ["DrownInTheLochFactory.cs"] = 1,
        ["EarthshakerKhenraFactory.cs"] = 1,
        ["EatenAliveFactory.cs"] = 2,
        ["EldraziDisplacerFactory.cs"] = 1,
        ["EphemerateFactory.cs"] = 1,
        ["EquipActivatedAbility.cs"] = 1,
        ["EsikasChariotFactory.cs"] = 1,
        ["EyeblightsEndingFactory.cs"] = 1,
        ["FadingHopeFactory.cs"] = 1,
        ["FaebloomTrickFactory.cs"] = 1,
        ["FatefulAbsenceFactory.cs"] = 2,
        ["FearOfFallingFactory.cs"] = 1,
        ["FearOfMissingOutFactory.cs"] = 1,
        ["FeedTheSwarmFactory.cs"] = 1,
        ["FelidarSaviorFactory.cs"] = 1,
        ["FellFactory.cs"] = 1,
        ["FellTheProfaneFactory.cs"] = 2,
        ["FeloniousRageFactory.cs"] = 1,
        ["FesteringMummyFactory.cs"] = 1,
        ["FieryImpulseFactory.cs"] = 1,
        ["FireProphecyFactory.cs"] = 1,
        ["FlameOfAnorFactory.cs"] = 1,
        ["FloodpitsDrownerFactory.cs"] = 2,
        ["FootstepsOfTheGoryoFactory.cs"] = 1,
        ["FrenziedGoblinFactory.cs"] = 1,
        ["FrostLynxFactory.cs"] = 1,
        ["GalvanizeFactory.cs"] = 1,
        ["GetOutFactory.cs"] = 1,
        ["GhorClanRampagerFactory.cs"] = 1,
        ["GhostlyFlickerFactory.cs"] = 1,
        ["GiverOfRunesFactory.cs"] = 1,
        ["GlorybringerFactory.cs"] = 1,
        ["GoForTheThroatFactory.cs"] = 1,
        ["GraspOfDarknessFactory.cs"] = 1,
        ["GraveScrabblerFactory.cs"] = 1,
        ["GristFactory.cs"] = 2,
        ["HagraMaulingFactory.cs"] = 1,
        ["HammerOfNazahnFactory.cs"] = 1,
        ["HanweirBattlementsFactory.cs"] = 1,
        ["HardEvidenceFactory.cs"] = 1,
        ["HeartlessActFactory.cs"] = 2,
        ["HeatedDebateFactory.cs"] = 2,
        ["HelpingHandFactory.cs"] = 1,
        ["HerosDownfallFactory.cs"] = 2,
        ["HivespineWolverineFactory.cs"] = 2,
        ["IndomitableCreativityFactory.cs"] = 1,
        ["InfernalGraspFactory.cs"] = 1,
        ["InnkeepersTalentFactory.cs"] = 1,
        ["IntiSeneschalOfTheSunFactory.cs"] = 1,
        ["JaceTheMindSculptorFactory.cs"] = 1,
        ["JeskaiCharmFactory.cs"] = 2,
        ["KabiraTakedownFactory.cs"] = 2,
        ["KaitoBaneOfNightmaresFactory.cs"] = 1,
        ["KeldonMaraudersFactory.cs"] = 1,
        ["KessigMalcontentsFactory.cs"] = 1,
        ["LandActivatedAbilityBinder.cs"] = 3,
        ["LastGaspFactory.cs"] = 1,
        ["LiveOrDieFactory.cs"] = 2,
        ["LongRoadHomeFactory.cs"] = 1,
        ["MagmaticSinkholeFactory.cs"] = 2,
        ["ManlandBinder.cs"] = 2,
        ["MarchOfOtherworldlyLightFactory.cs"] = 1,
        ["MarchOfWretchedSorrowFactory.cs"] = 2,
        ["MaulOfTheSkyclavesFactory.cs"] = 1,
        ["MightOfTheMeekFactory.cs"] = 1,
        ["MimeoplasmReveredOneFactory.cs"] = 1,
        ["MomentOfCravingFactory.cs"] = 1,
        ["MortifyFactory.cs"] = 1,
        ["MotherOfRunesFactory.cs"] = 1,
        ["MurderFactory.cs"] = 1,
        ["MurderousRiderFactory.cs"] = 2,
        ["NahirisWrathFactory.cs"] = 2,
        ["NamelessInversionFactory.cs"] = 1,
        ["NecropedeFactory.cs"] = 1,
        ["NekrataalFactory.cs"] = 1,
        ["NightshadeAssassinFactory.cs"] = 1,
        ["NikoLightOfHopeFactory.cs"] = 1,
        ["OliphantFactory.cs"] = 1,
        ["OracleActivatedAbilityBinder.cs"] = 1,
        ["OracleTriggeredAbilityBinder.cs"] = 1,
        ["OriginOfMetalbendingFactory.cs"] = 1,
        ["OtherworldlyJourneyFactory.cs"] = 1,
        ["PhlageFactory.cs"] = 2,
        ["PiaNalaarFactory.cs"] = 2,
        ["PlummetFactory.cs"] = 1,
        ["PowerWordKillFactory.cs"] = 1,
        ["PullFactory.cs"] = 1,
        ["PushFactory.cs"] = 1,
        ["PutrefyFactory.cs"] = 1,
        ["QuicksandFactory.cs"] = 1,
        ["QuirionBeastcallerFactory.cs"] = 1,
        ["RavenousChupacabraFactory.cs"] = 1,
        ["RealityShiftFactory.cs"] = 1,
        ["ReaveSoulFactory.cs"] = 1,
        ["RecklessRageFactory.cs"] = 2,
        ["ReflectorMageFactory.cs"] = 1,
        ["RepelCalamityFactory.cs"] = 1,
        ["ReprisalFactory.cs"] = 1,
        ["RestlessRidgelineFactory.cs"] = 1,
        ["RestlessVinestalkFactory.cs"] = 1,
        ["RestorationAngelFactory.cs"] = 1,
        ["RipApartFactory.cs"] = 2,
        ["RoastFactory.cs"] = 1,
        ["SandstormVergeFactory.cs"] = 1,
        ["SavorFactory.cs"] = 1,
        ["ScorchingDragonfireFactory.cs"] = 2,
        ["SejiriShelterFactory.cs"] = 1,
        ["SejiriSteppeFactory.cs"] = 1,
        ["ServantOfTheScaleFactory.cs"] = 1,
        ["ShacklegeistFactory.cs"] = 1,
        ["ShootTheSheriffFactory.cs"] = 1,
        ["ShriekmawFactory.cs"] = 1,
        ["SigilOfDistinctionFactory.cs"] = 1,
        ["SipOfHemlockFactory.cs"] = 1,
        ["SkredFactory.cs"] = 1,
        ["SkywhalersShotFactory.cs"] = 1,
        ["SlipThroughSpaceFactory.cs"] = 1,
        ["SmiteTheMonstrousFactory.cs"] = 1,
        ["SmotherFactory.cs"] = 1,
        ["SnakeskinVeilFactory.cs"] = 1,
        ["SnuffOutFactory.cs"] = 1,
        ["SolitarySanctuaryFactory.cs"] = 2,
        ["SolitudeFactory.cs"] = 1,
        ["SparkHarvestFactory.cs"] = 2,
        ["SpatialContortionFactory.cs"] = 1,
        ["SpellstutterSpriteFactory.cs"] = 1,
        ["SpikeFeederFactory.cs"] = 1,
        ["SpitefulPranksterFactory.cs"] = 1,
        ["SplashLasherFactory.cs"] = 1,
        ["SplashPortalFactory.cs"] = 1,
        ["StabFactory.cs"] = 1,
        ["StarPupilFactory.cs"] = 1,
        ["SternScoldingFactory.cs"] = 1,
        ["SuncleanserFactory.cs"] = 1,
        ["SunlanceFactory.cs"] = 1,
        ["SwordsToPlowsharesFactory.cs"] = 1,
        ["TakeOutTheTrashFactory.cs"] = 2,
        ["TakeVengeanceFactory.cs"] = 1,
        ["TeeteringPeaksFactory.cs"] = 1,
        ["TerrorFactory.cs"] = 1,
        ["TidebinderMageFactory.cs"] = 1,
        ["TorchTheTowerFactory.cs"] = 2,
        ["TorchTheWitnessFactory.cs"] = 1,
        ["TouchTheSpiritRealmFactory.cs"] = 2,
        ["TragicSlipFactory.cs"] = 1,
        ["UlcerateFactory.cs"] = 1,
        ["UltimatePriceFactory.cs"] = 1,
        ["UnburialRitesFactory.cs"] = 1,
        ["UnsubstantiateFactory.cs"] = 1,
        ["VendettaFactory.cs"] = 1,
        ["ViashinoPyromancerFactory.cs"] = 1,
        ["VictimOfNightFactory.cs"] = 1,
        ["VraskasContemptFactory.cs"] = 2,
        ["WeddingInvitationFactory.cs"] = 1,
        ["WildwoodMentorFactory.cs"] = 1,
        ["WitheringTormentFactory.cs"] = 1,
    };

    internal sealed record Site(string File, int Line, string What);

    [Fact]
    public void NoCandidateGatherer_ClassifiesACreatureByClassOrPrintedType_BeyondTheKnownList()
    {
        var sites = ScanRepo();
        var byFile = sites.GroupBy(s => s.File).ToDictionary(g => g.Key, g => g.Count());
        var inventory = Environment.GetEnvironmentVariable("MAJIK_CREATURE_TARGET_INVENTORY");
        if (!string.IsNullOrEmpty(inventory))
            File.WriteAllLines(inventory, byFile.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"        [\"{kv.Key}\"] = {kv.Value},"));
        output.WriteLine($"{sites.Count} sites in {byFile.Count} files");

        byFile.Where(kv => !Known.TryGetValue(kv.Key, out var n) || kv.Value > n)
            .Select(kv => $"{kv.Key}: {kv.Value} ({string.Join(", ", sites.Where(s => s.File == kv.Key).Select(s => $"line {s.Line} {s.What}"))})")
            .Should().BeEmpty("a creature target is a creature by its current types (CR 205.1b, 613.1d): use CurrentTypes / IsEffectivelyCreature");
        Known.Where(kv => !byFile.TryGetValue(kv.Key, out var n) || n < kv.Value)
            .Select(kv => kv.Key)
            .Should().BeEmpty("a fixed file leaves the list (shrink-only): lower or remove its entry");
    }

    [Fact]
    public void TheScan_FlagsAClassFilterInAGatherer_AndNotTheCurrentTypeOne()
    {
        const string src = """
            class F {
                static object Create() => new TargetRequest("target creature", 1, 1, null,
                    CandidateGatherer: ctx => ctx.Battlefield.OfType<Creature>().Where(c => c.HasType(CardType.Creature)).ToList());
                static object Good() => new TargetRequest("target creature", 1, 1, null,
                    CandidateGatherer: ctx => ctx.Cards.Creatures().ToList());
                static object Group() => new TargetRequest("target creature", 1, 1, null,
                    CandidateGatherer: Gather);
                static List<object> Gather(GameContext ctx) => ctx.Cards.Where(c => c is Creature).ToList();
                static object NotAGatherer() => cards.OfType<Creature>();
                static object Graveyard() => new TargetRequest("target creature card in a graveyard", 1, 1, null,
                    CandidateGatherer: ctx => ctx.Graveyard.Where(c => c.HasType(CardType.Creature)).ToList());
            }
            """;
        Scan(src, "F.cs").Select(s => s.What).Should().Equal("OfType<Creature>", "HasType(CardType.Creature)", "is Creature");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static List<Site> ScanRepo()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        return Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Scan(File.ReadAllText(f), Path.GetFileName(f)))
            .ToList();
    }

    private static readonly string[] ClassNames = ["Creature", "Planeswalker"];

    /// <summary>Every <c>CandidateGatherer:</c> (and
    /// <c>TargetRequest.ControllerScoped</c>'s <c>select:</c>) argument: a
    /// lambda's body, or the body of a method of the same file it names; and
    /// the bodies of same-file methods those call (one level). Flags
    /// <c>OfType&lt;Creature|Planeswalker&gt;</c>, <c>is</c>/<c>as</c> those
    /// classes, and <c>HasType(CardType.Creature|Planeswalker)</c>.</summary>
    internal static IEnumerable<Site> Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .GroupBy(m => m.Identifier.Text)
            .ToDictionary(g => g.Key, g => g.ToList());

        IEnumerable<SyntaxNode> BodiesOf(string name) =>
            methods.TryGetValue(name, out var ms)
                ? ms.Select(m => (SyntaxNode?)m.Body ?? m.ExpressionBody).OfType<SyntaxNode>()
                : Enumerable.Empty<SyntaxNode>();

        var bodies = new List<SyntaxNode>();
        foreach (var arg in root.DescendantNodes().OfType<ArgumentSyntax>())
        {
            var name = arg.NameColon?.Name.Identifier.Text;
            if (name != "CandidateGatherer" && !(name == "select" && IsControllerScoped(arg))) continue;
            var direct = arg.Expression switch
            {
                LambdaExpressionSyntax l => new SyntaxNode[] { l.Body },
                IdentifierNameSyntax id => BodiesOf(id.Identifier.Text).ToArray(),
                MemberAccessExpressionSyntax ma => BodiesOf(ma.Name.Identifier.Text).ToArray(),
                _ => Array.Empty<SyntaxNode>(),
            };
            foreach (var body in direct)
            {
                bodies.Add(body);
                // One level into same-file helpers the gatherer calls (CreaturesWhere(ctx, ..)).
                foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                    if (call.Expression is IdentifierNameSyntax callee)
                        bodies.AddRange(BodiesOf(callee.Identifier.Text));
            }
        }

        var seen = new HashSet<SyntaxNode>();
        foreach (var body in bodies.Distinct())
        {
            // Printed types are the right read off the battlefield (a creature card
            // in a graveyard, CR 109.2): HasType counts only in a gatherer that
            // reads a battlefield.
            var readsBattlefield = body.ToString().Contains("Battlefield", StringComparison.Ordinal);
            foreach (var node in body.DescendantNodesAndSelf())
            {
                if (!seen.Add(node)) continue;
                var what = node switch
                {
                    GenericNameSyntax { Identifier.Text: "OfType" } g
                        when g.TypeArgumentList.Arguments.Count == 1 && ClassNames.Contains(g.TypeArgumentList.Arguments[0].ToString())
                        => $"OfType<{g.TypeArgumentList.Arguments[0]}>",
                    BinaryExpressionSyntax b when (b.IsKind(SyntaxKind.IsExpression) || b.IsKind(SyntaxKind.AsExpression))
                        && ClassNames.Contains(b.Right.ToString())
                        => $"{b.OperatorToken.Text} {b.Right}",
                    DeclarationPatternSyntax d when ClassNames.Contains(d.Type.ToString()) => $"is {d.Type}",
                    TypePatternSyntax t when ClassNames.Contains(t.Type.ToString()) => $"is {t.Type}",
                    RecursivePatternSyntax r when r.Type is { } rt && ClassNames.Contains(rt.ToString()) => $"is {rt}",
                    ConstantPatternSyntax c when ClassNames.Contains(c.Expression.ToString()) => $"is {c.Expression}",
                    InvocationExpressionSyntax i when readsBattlefield
                        && i.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "HasType" }
                        && i.ArgumentList.Arguments.Count == 1
                        && i.ArgumentList.Arguments[0].ToString() is "CardType.Creature" or "CardType.Planeswalker"
                        => $"HasType({i.ArgumentList.Arguments[0]})",
                    _ => null,
                };
                if (what != null)
                    yield return new Site(file, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, what);
            }
        }
    }

    private static bool IsControllerScoped(ArgumentSyntax arg) =>
        arg.Parent?.Parent is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ControllerScoped" } };
}
