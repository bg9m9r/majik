using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4352 — the class behind "Legion Leadership on an animated manland does
/// nothing": an effect that acts only on objects of the C# <see cref="Creature"/>
/// class. A land animated by earthbend or by its own ability is a creature
/// (CR 205.1b, 613.1d), so a pump (layer 7c), a keyword grant (layer 6), a
/// combat restriction, a fight, an equip, a prevention shield and a group grant
/// ("creatures you control …") must act on it.
///
/// <para>Two guards. The behavioural one proves the shared mechanisms act on a
/// land animated by two sources (earthbend and a manland's own animation). The
/// source scan covers Majik.Core: a resolution site that tests a target by the
/// class, a battlefield walk that keeps only the class, and a continuous effect
/// that can only apply to the class. The files that still have one are a
/// shrink-only list (bg9m9r/majik#4359).</para>
/// </summary>
public sealed class EffectsOnAnimatedCreaturesGuardTests(ITestOutputHelper output)
{
    // ── Behavioural guard over the shared mechanisms ────────────────────

    private const string LandName = "Guard Mortuary 4352";

    private sealed record World(Player Alice, Player Bob, ContinuousEffectsService Svc, Land Animated, Creature Bear);

    private static World Build(string source)
    {
        var alice = new Player("Alice", 20);
        var bob = new Player("Bob", 20);
        var svc = new ContinuousEffectsService();
        var land = new Land(LandName) { Owner = alice, Controller = alice, Zone = ZoneType.Battlefield, ActiveEffects = svc };
        alice.Zones.Battlefield.AddCard(land);
        var bear = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = bob, Controller = bob, Zone = ZoneType.Battlefield, ActiveEffects = svc };
        bob.Zones.Battlefield.AddCard(bear);
        switch (source)
        {
            case "earthbend": EarthbendAction.Apply(land, alice, 1, svc); break; // 0/0 + counter = 1/1
            case "manland": AnimateLandEffect.Register(svc, land, CardSubtype.Shapeshifter, 1, 1, grantsHaste: false); break;
            default: throw new ArgumentOutOfRangeException(nameof(source));
        }
        return new World(alice, bob, svc, land, bear);
    }

    public static TheoryData<string> AnimationSources => new() { "earthbend", "manland" };

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void TargetedPumpKeywordAndSetPT_ApplyToTheAnimatedLand(string source)
    {
        var w = Build(source);
        w.Animated.GetEffectivePower().Should().Be(1);
        w.Svc.Register(new PumpUntilEndOfTurnEffect(w.Animated, 2, 2));
        w.Svc.Register(new GrantKeywordUntilEndOfTurnEffect(w.Animated, "Flying"));
        w.Animated.GetEffectivePower().Should().Be(3, "a layer-7c pump applies to the animated land (CR 613.4c)");
        CombatAbilities.HasFlying(w.Animated).Should().BeTrue("a layer-6 keyword grant applies to it (CR 613.1f)");
        w.Svc.Register(new SwitchPTEffect(w.Animated));
        w.Animated.GetEffectiveToughness().Should().Be(3);
    }

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void AnAnthem_AndAnEquipmentBoost_ApplyToTheAnimatedLand_AndNotToAPlainLand(string source)
    {
        var w = Build(source);
        var lord = new Enchantment("Glorious Anthem", "1WW") { Owner = w.Alice, Controller = w.Alice, Zone = ZoneType.Battlefield, ActiveEffects = w.Svc };
        w.Alice.Zones.Battlefield.AddCard(lord);
        var plain = new Land("Forest") { Owner = w.Alice, Controller = w.Alice, Zone = ZoneType.Battlefield, ActiveEffects = w.Svc };
        w.Alice.Zones.Battlefield.AddCard(plain);
        w.Svc.Register(new LordStaticEffect(lord, matchingSubtype: (CardSubtype?)null, matchingKeyword: null, power: 1, toughness: 1));
        w.Animated.GetEffectivePower().Should().Be(2, "\"creatures you control get +1/+1\": an animated land is a creature (CR 613.8)");
        w.Svc.Compute(plain).Should().NotBeOfType<CreatureCharacteristics>("a land that is not animated is not a creature");

        var sword = new Artifact("Bonesplitter", "1") { Owner = w.Alice, Controller = w.Alice, Zone = ZoneType.Battlefield, ActiveEffects = w.Svc };
        w.Alice.Zones.Battlefield.AddCard(sword);
        sword.AttachTo(w.Animated);
        w.Svc.Register(new AttachedBoostEffect(sword, 2, 0));
        w.Animated.GetEffectivePower().Should().Be(4, "an equipment's boost applies to the animated land it is attached to (CR 301.5c)");
    }

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void CombatRestrictions_ApplyToTheAnimatedLand(string source)
    {
        var w = Build(source);
        w.Svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock, w.Animated));
        w.Svc.HasRestriction(w.Animated, CombatRestriction.CannotBlock).Should().BeTrue();
        // The predicate form (Ensnaring Bridge): power read through the layers.
        w.Svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotAttack, p => p.GetEffectivePower() >= 1));
        w.Svc.HasRestriction(w.Animated, CombatRestriction.CannotAttack).Should().BeTrue("the predicate restricts any creature, an animated land too");
    }

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void Fight_TheAnimatedLandDealsAndIsDealtDamage(string source)
    {
        var w = Build(source);
        Fx.Fight(w.Animated, w.Bear);
        w.Bear.Damage.Should().Be(1, "the animated land deals damage equal to its power (CR 701.12a)");
        w.Animated.MarkedDamage.Should().Be(2);
    }

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void DamageToTheAnimatedLand_IsADamageIntentToACreature_SoAPreventionShieldApplies(string source)
    {
        var w = Build(source);
        var intent = DamageFunnel.IntentFor(w.Animated, 3, w.Bear, combat: false);
        intent.Should().NotBeNull("damage to a creature passes through the replacement bus (CR 615)");
        intent!.TargetCreature.Should().BeSameAs(w.Animated);
        new PreventAllDamageToCreatureShield(w.Animated).Applies(intent, Array.Empty<object>()).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(AnimationSources))]
    public void AGroupGrantScope_ReadsTheLayerFourTypes_WithoutReenteringTheLayerPass(string source)
    {
        // Agatha's Soul Cauldron's shape: "creatures you control with +1/+1
        // counters on them have …" (layer 6). Its scope runs inside the layer
        // pass that reconciles the grant; the type read must not re-enter it.
        var w = Build(source);
        if (source == "manland") w.Animated.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
        var granted = new KeywordAbility("Lifelink");
        var grant = new GrantAbilityToGroupStaticEffect(
            source: w.Animated,
            scope: p => p.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne) > 0 && CurrentTypes.IsCreature(p),
            abilityFactory: _ => new IAbility[] { granted },
            membershipProvider: () => w.Alice.Zones.Battlefield.GetCards().OfType<Permanent>());
        w.Svc.Register(grant);

        var reentries = new List<string>();
        void OnReport(Exception ex, string context)
        {
            if (context.Contains(LandName, StringComparison.Ordinal)) lock (reentries) reentries.Add(context);
        }
        Majik.Core.Game.EngineDiagnostics.Reported += OnReport;
        try { w.Svc.Compute(w.Animated); }
        finally { Majik.Core.Game.EngineDiagnostics.Reported -= OnReport; }
        grant.Bearers.Should().Contain(w.Animated, "an animated land with a +1/+1 counter is in the grant's scope");
        reentries.Should().BeEmpty("the scope reads layers 1-4 only (CR 613.8), never the pass it is part of");
    }

    // ── Source scan ──────────────────────────────────────────────────────

    /// <summary>
    /// Files that still act on a creature only when it is an object of the
    /// <see cref="Creature"/> class, with the site count. Shrink-only: lower or
    /// remove an entry when its file is fixed, never add one. Fixing a site:
    /// test the current types (<see cref="CurrentTypes"/>,
    /// <see cref="Permanent.IsEffectivelyCreature"/>), read P/T through
    /// <see cref="Permanent.GetEffectivePower"/>, and give a continuous effect an
    /// <c>AppliesTo(Permanent)</c>. Filed as bg9m9r/majik#4359.
    /// </summary>
    private static readonly Dictionary<string, int> Known = new(StringComparer.Ordinal)
    {
        ["AbzanFalconerFactory.cs"] = 1,
        ["AetherSpellbombFactory.cs"] = 1,
        ["AgadeemsAwakeningFactory.cs"] = 1,
        ["AmassAction.cs"] = 1,
        ["AngerOfTheGodsFactory.cs"] = 2,
        ["AnimateDeadFactory.cs"] = 1,
        ["AttachedColorConditionalBoostEffect.cs"] = 1,
        ["AugurOfAutumnFactory.cs"] = 1,
        ["BaseToughnessSetEffect.cs"] = 1,
        ["BeastbondOutcasterFactory.cs"] = 1,
        ["BigGameHunterFactory.cs"] = 1,
        ["BondersEnclaveFactory.cs"] = 1,
        ["CacklingCounterpartFactory.cs"] = 1,
        ["CadaverImpFactory.cs"] = 1,
        ["CardDefRuntime.cs"] = 1,
        ["ChillingGraspFactory.cs"] = 1,
        ["CleansingNovaFactory.cs"] = 1,
        ["CoilingRebirthFactory.cs"] = 1,
        ["CombatResearchFactory.cs"] = 1,
        ["CopyEffect.cs"] = 1,
        ["CranialPlatingFactory.cs"] = 3,
        ["CreateCopyTokenTemplate.cs"] = 1,
        ["CutDownFactory.cs"] = 1,
        ["DamnFactory.cs"] = 1,
        ["DecreeOfPainFactory.cs"] = 2,
        ["EarthquakeFactory.cs"] = 1,
        ["EarthshakerKhenraFactory.cs"] = 1,
        ["ElectrickeryFactory.cs"] = 1,
        ["ElectrolyzeFactory.cs"] = 1,
        ["ElspethsSmiteFactory.cs"] = 1,
        ["EngulfTheShoreFactory.cs"] = 1,
        ["EntersAsCopyReplacement.cs"] = 2,
        ["EsikasChariotFactory.cs"] = 3,
        ["FakeYourOwnDeathFactory.cs"] = 1,
        ["FesteringMummyFactory.cs"] = 2,
        ["FieryCannonadeFactory.cs"] = 1,
        ["FlameSweepFactory.cs"] = 1,
        ["ForceOfDespairFactory.cs"] = 1,
        ["ForkedBoltFactory.cs"] = 1,
        ["FumigateFactory.cs"] = 1,
        ["GarruksUprisingFactory.cs"] = 1,
        ["GavonyTownshipFactory.cs"] = 1,
        ["GhostfireBladeFactory.cs"] = 1,
        ["GiverOfRunesFactory.cs"] = 1,
        ["GlorybringerFactory.cs"] = 1,
        ["GoryosVengeanceFactory.cs"] = 1,
        ["GraveScrabblerFactory.cs"] = 2,
        ["HammerOfNazahnFactory.cs"] = 3,
        ["HeartlessSummoningFactory.cs"] = 1,
        ["HivespineWolverineFactory.cs"] = 4,
        ["IceFangCoatlFactory.cs"] = 1,
        ["IntiSeneschalOfTheSunFactory.cs"] = 1,
        ["JaceTheMindSculptorFactory.cs"] = 1,
        ["KaheeraTheOrphanguardFactory.cs"] = 1,
        ["LavaCoilFactory.cs"] = 1,
        ["LiveOrDieFactory.cs"] = 1,
        ["LoseAllAbilitiesEffect.cs"] = 1,
        ["LovestruckBeastFactory.cs"] = 1,
        ["MagmaSprayFactory.cs"] = 1,
        ["MalakirRebirthFactory.cs"] = 1,
        ["MassDamageFromSourcePowerTemplate.cs"] = 1,
        ["MasterOfEtheriumFactory.cs"] = 1,
        ["MaulOfTheSkyclavesFactory.cs"] = 3,
        ["MerfolkTricksterFactory.cs"] = 1,
        ["MimeoplasmReveredOneFactory.cs"] = 1,
        ["MizziumMortarsFactory.cs"] = 1,
        ["MostValuableSlayerFactory.cs"] = 1,
        ["MotherOfRunesFactory.cs"] = 1,
        ["MultiTargetCopyTokenTemplate.cs"] = 3,
        ["NecropedeFactory.cs"] = 2,
        ["NightshadeAssassinFactory.cs"] = 3,
        ["NikoLightOfHopeFactory.cs"] = 1,
        ["OkoThiefOfCrownsFactory.cs"] = 1,
        ["OracleActivatedAbilityBinder.cs"] = 3,
        ["OracleTriggeredAbilityBinder.cs"] = 6,
        ["OtherworldlyJourneyFactory.cs"] = 1,
        ["PersistCardFactory.cs"] = 1,
        ["PillarOfFlameFactory.cs"] = 1,
        ["PlazaOfHeroesFactory.cs"] = 1,
        ["PopulateTemplate.cs"] = 1,
        ["PowerWordKillFactory.cs"] = 2,
        ["PrismariCharmFactory.cs"] = 1,
        ["PullFactory.cs"] = 1,
        ["PuresteelPaladinFactory.cs"] = 1,
        ["PyroclasmFactory.cs"] = 1,
        ["RaffineSchemingSeerFactory.cs"] = 1,
        ["ReaveSoulFactory.cs"] = 1,
        ["RepelCalamityFactory.cs"] = 2,
        ["ReprisalFactory.cs"] = 1,
        ["RestlessRidgelineFactory.cs"] = 1,
        ["RestlessVinestalkFactory.cs"] = 1,
        ["ReveillarkFactory.cs"] = 1,
        ["RiteOfReplicationFactory.cs"] = 1,
        ["RuinationGuideFactory.cs"] = 1,
        ["SagaBinder.cs"] = 2,
        ["ScorchingDragonfireFactory.cs"] = 1,
        ["SejiriShelterFactory.cs"] = 1,
        ["SejiriSteppeFactory.cs"] = 1,
        ["ShootTheSheriffFactory.cs"] = 2,
        ["SigilOfDistinctionFactory.cs"] = 3,
        ["SkywhalersShotFactory.cs"] = 1,
        ["SlagstormFactory.cs"] = 1,
        ["SliverLegionFactory.cs"] = 1,
        ["SmiteTheMonstrousFactory.cs"] = 1,
        ["SneakAttackFactory.cs"] = 1,
        ["SpikefieldHazardFactory.cs"] = 1,
        ["SplitUpFactory.cs"] = 1,
        ["SplitskinDollFactory.cs"] = 1,
        ["SteelOverseerFactory.cs"] = 1,
        ["SubterraneanSchoonerFactory.cs"] = 1,
        ["SuppressionRayFactory.cs"] = 1,
        ["SuspendHasteEffect.cs"] = 1,
        ["SwelteringSunsFactory.cs"] = 1,
        ["SylvanAdvocateFactory.cs"] = 1,
        ["TemperedSteelFactory.cs"] = 1,
        ["ThingInTheIceFactory.cs"] = 1,
        ["ThroughTheBreachFactory.cs"] = 1,
        ["TorchTheTowerFactory.cs"] = 1,
        ["TorchTheWitnessFactory.cs"] = 1,
        ["TyvarThePummelerFactory.cs"] = 1,
        ["UndyingMaliceFactory.cs"] = 1,
        ["ValleyFloodcallerFactory.cs"] = 1,
        ["VehicleCrewEffect.cs"] = 1,
        ["VesperlarkFactory.cs"] = 1,
        ["WarScreecherFactory.cs"] = 2,
        ["WeddingAnnouncementFactory.cs"] = 1,
        ["WhileAttackingPumpEffect.cs"] = 1,
        ["WhileControllersTurnKeywordStaticEffect.cs"] = 1,
        ["WhileControllersTurnPumpEffect.cs"] = 1,
        ["WickTheWhorledMindFactory.cs"] = 1,
        ["WildfireHowlFactory.cs"] = 1,
        ["WildwoodMentorFactory.cs"] = 1,
    };

    internal sealed record Site(string File, int Line, string What);

    [Fact]
    public void NoEffect_ActsOnlyOnTheCreatureClass_BeyondTheKnownList()
    {
        var sites = ScanRepo();
        var byFile = sites.GroupBy(s => s.File).ToDictionary(g => g.Key, g => g.Count());
        var inventory = Environment.GetEnvironmentVariable("MAJIK_CREATURE_EFFECT_INVENTORY");
        if (!string.IsNullOrEmpty(inventory))
            File.WriteAllLines(inventory, byFile.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"        [\"{kv.Key}\"] = {kv.Value},"));
        output.WriteLine($"{sites.Count} sites in {byFile.Count} files");

        byFile.Where(kv => !Known.TryGetValue(kv.Key, out var n) || kv.Value > n)
            .Select(kv => $"{kv.Key}: {kv.Value} ({string.Join(", ", sites.Where(s => s.File == kv.Key).Select(s => $"line {s.Line} {s.What}"))})")
            .Should().BeEmpty("a land animated into a creature is a creature (CR 205.1b, 613.1d): test its current types, not the C# class");
        Known.Where(kv => !byFile.TryGetValue(kv.Key, out var n) || n < kv.Value)
            .Select(kv => kv.Key)
            .Should().BeEmpty("a fixed file leaves the list (shrink-only): lower or remove its entry");
    }

    [Fact]
    public void TheScan_FlagsEachShape_AndNotTheCurrentTypeForms()
    {
        const string src = """
            class F {
                void Pump(object raw) {
                    if (raw is not Creature target) return;
                    if (resolver(p.Targets[0][0]) is Creature c && c.ActiveEffects != null) { }
                    var t = ctx.ChosenTargets[0][0] as Creature;
                    foreach (var c in caster.Zones.Battlefield.GetCards().OfType<Creature>()) { }
                    if (raw is not Permanent ok || !ok.IsEffectivelyCreature()) return;
                    foreach (var c in caster.Zones.Battlefield.GetCards().Creatures()) { }
                    foreach (var c in graveyard.GetCards().OfType<Creature>()) { }
                    if (card is Creature self) { }
                }
            }
            sealed class OnlyCreatures : ContinuousEffect {
                public override bool AppliesTo(Creature c) => c.Controller == _controller;
            }
            sealed class SelfOnly : ContinuousEffect {
                public override bool AppliesTo(Creature c) => ReferenceEquals(c, _source);
            }
            sealed class Both : ContinuousEffect {
                public override bool AppliesTo(Creature c) => c.Controller == _controller;
                public override bool AppliesTo(Permanent p) => p.Controller == _controller;
            }
            """;
        Scan(src, "F.cs").Select(s => s.What).Should().BeEquivalentTo(
            "is not Creature (target)", "is Creature (target)", "as Creature (target)",
            "OfType<Creature> on a battlefield", "AppliesTo(Creature) only");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    // The effect-carrying folders: card behaviour, the shared primitives and
    // effects, keyword actions and ability shapes.
    private static readonly string[] Folders = ["CardData", "Primitives", "Effects", "Keywords", "Abilities"];

    private static List<Site> ScanRepo()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        return Folders
            .SelectMany(f => Directory.EnumerateFiles(Path.Combine(core, f), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Scan(File.ReadAllText(f), Path.GetFileName(f)))
            .ToList();
    }

    /// <summary>The expression a class test is applied to reads a chosen target:
    /// a target slot, a resolver call, or a local named for one.</summary>
    private static readonly Regex TargetExpression = new(
        @"^(raw|resolved|target|live|chosen|picked|pick|tgt|victim|obj|rawTarget|chosenTarget|resolvedTarget|liveTarget)$"
        + @"|Targets\[|ChosenTargets|[rR]esolver\(",
        RegexOptions.CultureInvariant);

    private static readonly Regex SelfOnlyBody = new(
        @"^\s*(=>\s*)?(false|ReferenceEquals\(\s*\w+\s*,\s*_?[sS]ource\w*\s*\)|ReferenceEquals\(\s*_?[sS]ource\w*\s*,\s*\w+\s*\))\s*;?\s*$",
        RegexOptions.CultureInvariant);

    internal static IEnumerable<Site> Scan(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        Site At(SyntaxNode n, string what) => new(file, n.GetLocation().GetLineSpan().StartLinePosition.Line + 1, what);

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                // `x is not Creature t` / `x is Creature t` on a target read.
                case IsPatternExpressionSyntax ip when TargetExpression.IsMatch(ip.Expression.ToString()):
                {
                    var (type, negated) = ip.Pattern switch
                    {
                        UnaryPatternSyntax { Pattern: DeclarationPatternSyntax d } => (d.Type.ToString(), true),
                        UnaryPatternSyntax { Pattern: TypePatternSyntax t } => (t.Type.ToString(), true),
                        DeclarationPatternSyntax d => (d.Type.ToString(), false),
                        TypePatternSyntax t => (t.Type.ToString(), false),
                        RecursivePatternSyntax { Type: { } rt } => (rt.ToString(), false),
                        _ => ("", false),
                    };
                    if (type == "Creature") yield return At(node, negated ? "is not Creature (target)" : "is Creature (target)");
                    break;
                }
                case BinaryExpressionSyntax b when (b.IsKind(SyntaxKind.AsExpression) || b.IsKind(SyntaxKind.IsExpression))
                    && b.Right.ToString() == "Creature" && TargetExpression.IsMatch(b.Left.ToString()):
                    yield return At(node, $"{b.OperatorToken.Text} Creature (target)");
                    break;
                // A battlefield walk that keeps only the class ("each creature you control").
                case GenericNameSyntax { Identifier.Text: "OfType" } g
                    when g.TypeArgumentList.Arguments.Count == 1 && g.TypeArgumentList.Arguments[0].ToString() == "Creature"
                    && (g.FirstAncestorOrSelf<StatementSyntax>()?.ToString() ?? g.Parent?.Parent?.ToString() ?? "").Contains("Battlefield", StringComparison.Ordinal):
                    yield return At(node, "OfType<Creature> on a battlefield");
                    break;
                // A continuous effect that can only apply to the class.
                case ClassDeclarationSyntax c:
                {
                    var appliesTo = c.Members.OfType<MethodDeclarationSyntax>()
                        .Where(m => m.Identifier.Text == "AppliesTo" && m.Modifiers.Any(SyntaxKind.OverrideKeyword)
                                    && m.ParameterList.Parameters.Count == 1)
                        .ToList();
                    var creature = appliesTo.FirstOrDefault(m => m.ParameterList.Parameters[0].Type?.ToString() == "Creature");
                    var permanent = appliesTo.Any(m => m.ParameterList.Parameters[0].Type?.ToString() == "Permanent");
                    if (creature is null || permanent) break;
                    var body = creature.ExpressionBody?.Expression.ToString() ?? creature.Body?.ToString() ?? "";
                    // "this creature gets …": the effect's own source is a Creature object.
                    if (SelfOnlyBody.IsMatch(body)) break;
                    yield return At(creature, "AppliesTo(Creature) only");
                    break;
                }
            }
        }
    }
}
