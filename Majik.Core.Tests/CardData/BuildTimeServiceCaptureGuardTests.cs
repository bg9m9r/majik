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
/// game it resolves in: <c>ResolvingGame.X(ctx, captured)</c>, the services
/// its players are seated in.
///
/// <para>#4001 / #4078 — the same class decides what a LIVE game does: the
/// dispatcher builds a card whose factory has no <c>Create(CardBuildContext)</c>
/// through <c>Create(Player)</c>, which hands every service to its effects as
/// null (692 effect-body sites in 442 factories on main before #4001), and a
/// card or token built at resolution inherits whatever its maker captured.
/// An effect that read the captured service did nothing in a real game.</para>
///
/// <para>The scan: everywhere in Majik.Core (the card factories and binders,
/// and since #4187 the keyword and primitive helpers too; not spell
/// definitions, which are bound per cast with the casting game's services),
/// inside a lambda (an effect body, which runs at resolution rather than at
/// build): an invocation of <c>Register*</c> / <c>Add*</c> on a parameter
/// typed <c>ReplacementBus</c>, <c>ContinuousEffectsService</c> or
/// <c>TriggerManager</c>; any call on a <c>ZoneService</c>, event bus or
/// <c>Stack</c>; such a service passed on; or a null check of one. The
/// rewriter (<c>scripts/resolving-game-rewriter</c>) makes every site it
/// can read the resolving game's service; the rest are a shrink-only list
/// with reasons (#4165).</para>
/// </summary>
public sealed class BuildTimeServiceCaptureGuardTests(ITestOutputHelper output)
{
    private static readonly string[] ServiceTypes =
        ["ReplacementBus", "ContinuousEffectsService", "TriggerManager", "ZoneService", "IEventBus", "EventBus", "Stack"];

    /// <summary>Services whose every call in an effect body acts on their
    /// game (a zone move, an event, the stack), not only registrations.</summary>
    private static readonly string[] AnyCallTypes = ["ZoneService", "IEventBus", "EventBus", "Stack"];

    /// <summary>
    /// The sites the rewriter (<c>scripts/resolving-game-rewriter</c>) cannot
    /// rewrite mechanically: the code reading the service has no resolution
    /// context. Per file: the site count and why. Shrink-only: lower or remove
    /// an entry when its file is fixed, never add one. Filed as #4165.
    /// </summary>
    private static readonly Dictionary<string, (int Sites, string Reason)> Known = new(StringComparer.Ordinal)
    {
        ["ArenaOfGloryFactory.cs"] = (4, "Exert callback subscribes at build on the captured bus: no resolution context (#4165)"),
        ["ArtistsTalentFactory.cs"] = (1, "Class level-up callback OnLevelUp(from, to) has no resolution context (#4165)"),
        ["BanditsTalentFactory.cs"] = (1, "Class level-up callback OnLevelUp(from, to) has no resolution context (#4165)"),
        ["BloodthirstyAdversaryFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["BontusLastReckoningFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["BlockLegality.cs"] = (1, "Combat rules, not an effect body: a LINQ predicate reading the game's layers service at declaration (correct; #4187)"),
        ["BriaRiptideRogueFactory.cs"] = (1, "Granted-ability factory (abilityFactory: bearer => ..) has no resolution context (#4165)"),
        ["CaretakersTalentFactory.cs"] = (3, "Class level-up callback OnLevelUp(from, to) has no resolution context (#4165)"),
        ["ChillingGraspFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["CombatCelebrantFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["CombatDeclarationRules.cs"] = (2, "Combat rules, not an effect body: LINQ predicates reading the game's layers service at declaration (correct; #4187)"),
        ["CryptcallerChariotFactory.cs"] = (1, "Event subscription made at build on the captured bus (#4165)"),
        ["EffectDefinition.cs"] = (1, "JSON effect factory delegate has no resolution context (#4165)"),
        ["FlashbackFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["FrostLynxFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["FrostwalkBastionFactory.cs"] = (2, "One event subscription made at build on the captured bus; one helper handler (correct) (#4165)"),
        ["GlorybringerFactory.cs"] = (2, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["GoryosVengeanceFactory.cs"] = (2, "Splice delegate (controller => ..) has no resolution context (#4165)"),
        ["InnkeepersTalentFactory.cs"] = (1, "Class level-up callback OnLevelUp(from, to) has no resolution context (#4165)"),
        ["KaldraCompleatFactory.cs"] = (1, "Granted-ability factory (abilityFactory: bearer => ..) has no resolution context (#4165)"),
        ["KariZevSkyshipRaiderFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["KeywordBinder.cs"] = (1, "A LINQ predicate run at build in a binder given the live game's services, not an effect body (correct; #4165)"),
        ["MaraudingMakoFactory.cs"] = (2, "Event subscription made at build on the captured bus (#4165)"),
        ["PayUnlessCounterRider.cs"] = (1, "Passes the stack to OracleSpellBinder.LiveStack(stack, ctx, ..), which returns the resolving game's (correct; #4187)"),
        ["Proliferate.cs"] = (2, "ProliferateEffect passes its services to Proliferate.RunAsync(ctx, ..), which reads ResolvingGame (correct; #4187)"),
        ["ProwessFactory.cs"] = (1, "The pump registers on the layers service the trigger is bound to (BoundServices identifies a prowess trigger by it); the simulated copy is #4165 (#4187)"),
        ["SagaBinder.cs"] = (19, "Saga chapter handler (chapter => ..) has no resolution context; the binder receives the live game's services at build, the simulated copy is #4148 (#4165)"),
        ["SengirVampireFactory.cs"] = (2, "Event subscription made at build on the captured bus (#4165)"),
        ["SleepFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["SplinterTwinFactory.cs"] = (3, "Granted-ability factory (abilityFactory: bearer => ..) has no resolution context (#4165)"),
        ["StormchasersTalentFactory.cs"] = (1, "Class level-up callback OnLevelUp(from, to) has no resolution context (#4165)"),
        ["TamiyoInquisitiveStudentFactory.cs"] = (1, "Trigger condition (e, _) => .. reads the captured bus (#4165)"),
        ["ThroughTheBreachFactory.cs"] = (2, "Splice delegate (controller => ..) has no resolution context (#4165)"),
        ["TidebinderMageFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
        ["UnderworldBreachFactory.cs"] = (2, "Event subscription made at build on the captured bus (#4165)"),
        ["VoiceOfResurgenceFactory.cs"] = (2, "Trigger condition (e, _) => .. reads the captured stack (#4165)"),
        ["WallOfFrostFactory.cs"] = (1, "Helper: receives the service as a parameter at resolution; its handler unsubscribes from the bus it subscribed on (correct; #4165)"),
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
            // #4078: an effect body that tests a build-time service for null
            // does nothing on a card built with none (a token made at
            // resolution), and acts on the live game in a simulation.
            foreach (var id in method.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!services.TryGetValue(id.Identifier.ValueText, out var nullType) || !InAnEffectBody(id, method)) continue;
                var isNullCheck = id.Parent switch
                {
                    BinaryExpressionSyntax be => be.Left == id && be.Right.IsKind(SyntaxKind.NullLiteralExpression),
                    IsPatternExpressionSyntax ip => ip.Expression == id,
                    _ => false,
                };
                if (isNullCheck)
                    yield return new Site(file, id.GetLocation().GetLineSpan().StartLinePosition.Line + 1, nullType, "null check");
            }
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
                    && (AnyCallTypes.Contains(type) || name.StartsWith("Register", StringComparison.Ordinal) || name.StartsWith("Add", StringComparison.Ordinal)))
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
        var core = Path.Combine(RepoRoot(), "Majik.Core");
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

        byFile.Where(kv => !Known.TryGetValue(kv.Key, out var k) || kv.Value > k.Sites)
            .Select(kv => $"{kv.Key}: {kv.Value}")
            .Should().BeEmpty("an effect registers on the game it resolves in (ResolvingGame), never a bus captured at build");
        Known.Where(kv => !byFile.TryGetValue(kv.Key, out var n) || n < kv.Value.Sites)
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

    /// <summary>#4078: the effect reads the resolving game's service, so a
    /// null check of the captured one (Mutavault's animate on a token built
    /// at resolution) is flagged; the hoisted local is not.</summary>
    [Fact]
    public void TheScan_FlagsANullCheckOfACapturedService_InAnEffectBody()
    {
        const string flagged = """
            class F {
                static void Create(ContinuousEffectsService? effects, ZoneService? zones) {
                    var e = Effect.WithContext("x", rc => { if (effects == null) return; });
                    var f = Effect.WithContext("y", rc => { if (zones is not { } z) return; });
                }
            }
            """;
        Scan(flagged, "F.cs").Select(s => s.Call).Should().Equal("null check", "null check");

        const string hoisted = """
            class F {
                static void Create(ContinuousEffectsService? effects) {
                    if (effects == null) { }
                    var e = Effect.WithContext("x", rc => {
                        var effectsInPlay = ResolvingGame.Effects(rc, effects);
                        if (effectsInPlay == null) return;
                        effectsInPlay.Register(null);
                    });
                }
            }
            """;
        Scan(hoisted, "F.cs").Should().BeEmpty();
    }
}
