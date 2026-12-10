using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;
using static Majik.Core.Tests.Helpers.SyntaxScope;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #5204 — a granted ability's "you" is the player who controls the bearer when
/// the ability is used (CR 109.5, 113.8, 603.3a), which can be another player
/// than at the grant: Kataki's artifact, an equipped or enchanted creature that
/// is taken. So the code that builds a granted ability may hold a player only
/// to say who the ability is built for (its <c>controller:</c> argument, which
/// the ability replaces with the live controller). Its condition and effects
/// read "you" as they run: <c>rc.Controller</c> / <c>rc.You(bearer)</c>, or
/// <c>bearer.Controller</c> inside the lambda.
///
/// <para>The reader is syntactic (Roslyn): from the builder of every
/// <c>GrantedAbility.Triggered/Activated/ActivatedSet/Of/Other</c> it follows
/// names through the file and looks at every use of a player taken before the
/// ability runs: a <c>Player</c> parameter, a local set from a
/// <c>.Controller</c> or <c>.Owner</c> outside any lambda, or such a read in an
/// argument.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class GrantedAbilityPlayerCaptureGuardTests(ITestOutputHelper output)
{
    /// <summary>Helpers in other files that take the player only as the one the
    /// ability is built for, or as the fallback of a live read.</summary>
    private static readonly string[] Reviewed =
    [
        "Exalted.Build",                       // source.Controller ?? controller; the game's combat
        "WardTriggerWiring.Build",             // permanent.Controller ?? owner
        "ToResolveEffect()",                   // ctx.Controller ?? controller
        "Triggers.OnStepBegin",                // the source's controller (StepTriggerYouGuardTests)
        "ExileUntilSourceLeaves.For",          // the return trigger's built-for controller; stamped per firing
        "YouOf",
        "CascadeAction.BuildTriggerEffect",    // reads rc.YouOf(controller) (#5277)
        "GrantedActivatedAbilities.For",       // a "you control" grant: it is made again on a change
        "ArgumentNullException.ThrowIfNull",
    ];

    [Fact]
    public void NoGrantedAbility_UsesAPlayerTakenBeforeItRuns()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var sites = new List<(string File, int Line, string? Why)>();
        foreach (var f in Directory.GetFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            if (!text.Contains("GrantedAbility.", StringComparison.Ordinal)) continue;
            sites.AddRange(SitesIn(Path.GetFileName(f), text));
        }

        foreach (var s in sites) output.WriteLine($"{s.File}:{s.Line} {s.Why}");
        sites.Count.Should().BeGreaterThan(20, "the inventory finds the grants");
        sites.Where(s => s.Why is not null).Select(s => $"{s.File}:{s.Line} -> {s.Why}").Should().BeEmpty(
            "a granted ability reads \"you\" as it runs (rc.Controller, rc.You(bearer)), not the player at the grant");
    }

    [Theory]
    // The player in an effect.
    [InlineData("""
        class F { static void M(Player caster, Creature c) {
            var g = GrantedAbility.Of(Build(c, caster), "x"); }
        static TriggeredAbility Build(Creature c, Player caster) => new TriggeredAbility(c, caster, cond,
            effects: new[] { new Effect("x", rc => CreateTreasure(caster)) }); }
        """, true)]
    // The bearer's controller at the grant, in a condition.
    [InlineData("""
        class F { static void M() { var g = GrantedAbility.Triggered("x", Build); }
        static IAbility Build(Permanent b) { var you = b.Controller!;
            return new TriggeredAbility(b, you, Triggers.OnLandEntersUnderControl(you)); } }
        """, true)]
    [InlineData("""
        class F { static void M() { var g = GrantedAbility.Triggered("x",
            b => new TriggeredAbility(b, b.Controller!, Triggers.OnCardDrawnByPlayer(b.Controller!))); } }
        """, true)]
    // Built for the bearer's controller; read live.
    [InlineData("""
        class F { static void M(Player owner) { var g = GrantedAbility.Activated("x", b => Build(b, owner)); }
        static IAbility Build(Permanent b, Player owner) => new ActivatedAbility(
            source: b, controller: b.Controller ?? owner,
            effects: new[] { new Effect("x", rc => { var o = b.Owner; Make(rc.Controller ?? owner); }) }); }
        """, false)]
    public void TheReader_FindsAPlayerTakenAtTheGrant(string code, bool captures) =>
        SitesIn("sample.cs", code).Single().Why.Should().Match(why => (why != null) == captures);

    // ------------------------------------------------------------------
    // #5238 — the same rule for every triggered and activated ability
    // ------------------------------------------------------------------

    private const string AbilityTable = "Majik.Core.Tests/Effects/ability-you-capture-sites.tsv";

    /// <summary>
    /// #5238 — "you" in an ability is its controller as it resolves (CR 109.5,
    /// 603.3a), which is not the player the card was built for (its owner) nor
    /// the source's controller read after it has left the battlefield (a dies
    /// or leaves trigger of a stolen creature: CR 603.10a, 400.3). The effects
    /// of every <c>new TriggeredAbility(…)</c> and <c>new ActivatedAbility(…)</c>
    /// read "you" off the resolution (<c>rc.Controller</c>, <c>rc.You(card)</c>).
    /// A delayed trigger is made by the ability that resolves (CR 603.7d): its
    /// controller is that ability's, so it is no site.
    ///
    /// <para>What is found: in the effects (followed through locals, local
    /// functions and the methods of the file, as <see cref="Captured"/> does) a
    /// use of a <c>Player</c> the building method holds (a parameter, or a
    /// local read from <c>.Controller</c> / <c>.Owner</c>), of the source's
    /// <c>.Controller</c> (a trigger only: an activated ability's source is
    /// where it was activated, so <c>x.Controller ?? owner</c> stands there), or
    /// a card's <c>.Owner</c> acted on as a player
    /// (<see cref="SyntaxScope.OwnerAsYou"/>). One site is one ability.</para>
    ///
    /// <para>The sites left in the card factories are counted per file in
    /// <c>ability-you-capture-sites.tsv</c> and only fall; the shared data
    /// runtime (<c>CardDefRuntime</c>, <c>OptionalManaRider</c>) has none. A new
    /// site fails.</para>
    /// </summary>
    [Fact]
    public void NoNewAbility_ReadsYouFromThePlayerItWasBuiltFor()
    {
        var found = AbilityScan();
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_ABILITY_YOU_SITES") == "1")
        {
            File.WriteAllLines(Path.Combine(RepoRoot(), AbilityTable),
                new[] { "# kind\tfile\tcount (#5238; shrink-only; MAJIK_UPDATE_ABILITY_YOU_SITES=1)" }
                    .Concat(found.OrderBy(kv => kv.Key.Kind, StringComparer.Ordinal).ThenBy(kv => kv.Key.File, StringComparer.Ordinal)
                        .Select(kv => $"{kv.Key.Kind}\t{kv.Key.File}\t{kv.Value}")));
        }

        var listed = AbilityRows(File.ReadAllText(Path.Combine(RepoRoot(), AbilityTable)));
        foreach (var d in Details.Where(d => !d.Contains(" CardData/Factories/", StringComparison.Ordinal))) output.WriteLine(d);
        foreach (var kind in new[] { "triggered", "activated", "effect" })
        {
            var ofKind = found.Where(kv => kv.Key.Kind == kind).ToList();
            output.WriteLine($"{kind}: {ofKind.Sum(kv => kv.Value)} abilities in {ofKind.Count} files");
        }

        found.Where(kv => kv.Value > listed.GetValueOrDefault(kv.Key))
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({kv.Value}, listed {listed.GetValueOrDefault(kv.Key)})")
            .Should().BeEmpty(
                "an ability's effects read \"you\" off the resolution (rc.Controller, rc.You(card); CR 109.5, 603.3a), " +
                "not the player the card was built for or the source's controller after it left the battlefield");
        listed.Where(kv => found.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({found.GetValueOrDefault(kv.Key)} of {kv.Value})")
            .Should().BeEmpty($"a listed site is gone: lower or remove its entry; {GeneratedTables.HowToRegenerate("abilityyou")}");
    }

    [Fact]
    public void TheAbilitySitesTotals_OnlyFall() =>
        Ratchet.Rises("ability-you-capture-sites", tree => AbilityRows(tree.Read(AbilityTable) ?? Ratchet.Working.Read(AbilityTable))
                .GroupBy(kv => kv.Key.Kind, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value), StringComparer.Ordinal))
            .Should().BeEmpty("an ability reads \"you\" off the resolution, never off the player it was built for (#5238)");

    [Theory]
    // The build-time player in an effect of a trigger or an activated ability.
    [InlineData("TriggeredAbility", "Effect.WithContext(\"x\", rc => { owner.LoseLife(1); })", true)]
    [InlineData("ActivatedAbility", "Effect.WithContext(\"x\", rc => { Make(owner); })", true)]
    // The fallback of a live read: wrong after the source left (a trigger), right for an activation.
    [InlineData("TriggeredAbility", "Effect.WithContext(\"x\", rc => { Make(card.Controller ?? owner); })", true)]
    [InlineData("ActivatedAbility", "Effect.WithContext(\"x\", rc => { Make(card.Controller ?? owner); })", false)]
    // The source's controller, and its owner as a player.
    [InlineData("TriggeredAbility", "Effect.WithContext(\"x\", rc => { Make(card.Controller!); })", true)]
    [InlineData("ActivatedAbility", "Effect.WithContext(\"x\", rc => { card.Owner!.LoseLife(1); })", true)]
    // Read off the resolution; the owner only for where a card goes; a target's controller.
    [InlineData("TriggeredAbility", "Effect.WithContext(\"x\", rc => { Make(rc.You(card)); card.Owner!.Zones.Graveyard.AddCard(card); })", false)]
    [InlineData("TriggeredAbility", "Effect.WithContext(\"x\", rc => { Make(rc.Controller); Make(target.Controller); })", false)]
    // A local function and a method of the file are followed.
    [InlineData("TriggeredAbility", "Build(card)", false)]
    [InlineData("TriggeredAbility", "Build(owner)", true)]
    public void TheAbilityReader_FindsAPlayerTakenAtTheBuild(string type, string effect, bool captures)
    {
        var code = $$"""
            class F { static void Create(Player owner, Card card, Permanent target) {
            var a = new {{type}}(source: card, controller: owner, {{(type == "TriggeredAbility" ? "condition: Triggers.OnDies(card)," : "")}}
                effects: new IEffect[] { {{effect}} });
            }
            static IEffect Build(Player who) => Effect.WithContext("x", rc => { who.LoseLife(1); }); }
            """;
        AbilitySitesIn("CardData/Factories/sample.cs", code).Count(s => s.Why is not null).Should().Be(captures ? 1 : 0);
    }

    [Theory]
    // A shared builder's effect, in either form, outside the card factories.
    [InlineData("Binders/B.cs", "Effect.WithContext(\"x\", rc => Fx.Mill(controller, 1))", 1)]
    [InlineData("Binders/B.cs", "new Effect(\"x\", () => Fx.Mill(controller, 1))", 1)]
    [InlineData("Binders/B.cs", "Effect.WithContext(\"x\", rc => Fx.Mill(rc.You(card), 1))", 0)]
    [InlineData("CardData/Factories/F.cs", "Effect.WithContext(\"x\", rc => Fx.Mill(controller, 1))", 0)]
    public void TheAbilityReader_FindsASharedEffectTakenAtTheBuild(string file, string effect, int sites)
    {
        var code = $$"""
            class B { static IEffect Build(Card card, Player controller) => {{effect}}; }
            """;
        AbilitySitesIn(file, code).Count(s => s.Why is not null).Should().Be(sites);
    }

    [Theory]
    // #5274 — a spell template's bind context names the player it was bound
    // for (ctx.Caster), read directly or through a local; a copy's or another
    // caster's "you" is the resolving controller.
    [InlineData("Effect.WithContext(\"x\", rc => Fx.Mill(ctx.Caster, 1))", 1)]
    [InlineData("new Effect(\"x\", () => { var c = ctx.Caster; Fx.Mill(c, 1); })", 1)]
    [InlineData("Effect.WithContext(\"x\", rc => Fx.Mill(target.Controller ?? ctx.Caster, 1))", 0)]
    [InlineData("Effect.WithContext(\"x\", rc => Fx.Mill(rc.YouOf(ctx.Caster), 1))", 0)]
    public void TheAbilityReader_FindsATemplatesBoundCaster(string effect, int sites)
    {
        var code = $$"""
            class T { static IEffect Build(SpellBindContext ctx, Card target) => {{effect}}; }
            """;
        AbilitySitesIn("CardData/SpellTemplates/T.cs", code).Count(s => s.Why is not null).Should().Be(sites);
    }

    [Fact]
    public void TheAbilityReader_FindsATemplatesBoundCasterLocal()
    {
        const string code = """
            class T { static SpellDefinition Build(SpellBindContext ctx) {
                var caster = ctx.Caster;
                return new SpellDefinition(EffectFactory: _ => new IEffect[] { new Effect("x", () => Fx.Mill(caster, 1)) });
            } }
            """;
        AbilitySitesIn("CardData/SpellTemplates/T.cs", code).Count(s => s.Why is not null).Should().Be(1);
    }

    [Fact]
    public void TheAbilityReader_LeavesADelayedTriggerToItsMaker()
    {
        const string code = """
            class F { static void Create(Player owner, Card card) {
            var a = new DelayedTriggeredAbility(source: card, controller: owner, condition: c, about: x,
                effects: new IEffect[] { Effect.WithContext("x", rc => { owner.LoseLife(1); }) });
            } }
            """;
        AbilitySitesIn("CardData/Factories/sample.cs", code).Should().BeEmpty();
    }

    private static Dictionary<(string Kind, string File), int> AbilityRows(string? table) =>
        Ratchet.Rows(table).ToDictionary(f => (Kind: f[0], File: f[1]), f => int.Parse(f[2]));

    private static readonly List<string> Details = [];

    private static Dictionary<(string Kind, string File), int> AbilityScan()
    {
        Details.Clear();
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var found = new Dictionary<(string Kind, string File), int>();
        foreach (var f in Directory.GetFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(core, f).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            if (!text.Contains("Ability(", StringComparison.Ordinal) && !text.Contains("Effect(", StringComparison.Ordinal)
                && !text.Contains("WithContext(", StringComparison.Ordinal)) continue;
            foreach (var site in AbilitySitesIn(rel, text).Where(s => s.Why is not null))
            {
                var key = (site.Kind, rel);
                Details.Add($"{site.Kind} {rel}:{site.Line} {site.Why}");
                found[key] = found.GetValueOrDefault(key) + 1;
            }
        }
        return found;
    }

    private sealed record AbilitySite(string Kind, int Line, string? Why);

    private static IEnumerable<AbilitySite> AbilitySitesIn(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        if (!file.StartsWith("CardData/Factories/", StringComparison.Ordinal))
        {
            // Effect.WithContext(…) is the context-reading form of new Effect(…):
            // the shared builders are held to the same rule whichever they use.
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "WithContext" } m
                    || !m.Expression.ToString().EndsWith("Effect", StringComparison.Ordinal)) continue;
                var at = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                yield return new AbilitySite("effect", at, TakenAtTheBuild(call, call.ArgumentList, null, trigger: false));
            }
        }
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            var type = creation.Type.ToString();
            if (type is "Effect" && !file.StartsWith("CardData/Factories/", StringComparison.Ordinal)
                && creation.ArgumentList is { } effectArgs)
            {
                // The shared builders (runtime, binders, templates) make effects
                // that abilities run: the same rule holds for each of them.
                var at = creation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                yield return new AbilitySite("effect", at, TakenAtTheBuild(creation, effectArgs, null, trigger: false));
                continue;
            }
            if (type is not ("TriggeredAbility" or "ActivatedAbility")) continue;
            if (creation.ArgumentList is not { } args) continue;
            var effects = args.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "effects")?.Expression;
            if (effects is null) continue;
            var sourceArg = args.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "source")?.Expression
                ?? args.Arguments.FirstOrDefault(a => a.NameColon is null)?.Expression;
            var source = sourceArg is IdentifierNameSyntax s ? Bind(s) : null;
            var line = creation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            yield return new AbilitySite(type == "TriggeredAbility" ? "triggered" : "activated", line,
                TakenAtTheBuild(creation, effects, source, trigger: type == "TriggeredAbility"));
        }
    }

    /// <summary>The first use in <paramref name="effects"/> (and what it reaches)
    /// of a player the building method holds, of the source's controller (a
    /// trigger), or of a card's owner as a player; null when there is none.</summary>
    private static string? TakenAtTheBuild(SyntaxNode creation, SyntaxNode effects, SyntaxNode? source, bool trigger)
    {
        var seen = new HashSet<SyntaxNode>();
        var work = new Stack<SyntaxNode>();
        work.Push(effects);
        while (work.Count > 0)
        {
            var node = work.Pop();
            if (!seen.Add(node)) continue;
            if (OwnerAsYou(node)) return Where(node);
            foreach (var id in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id) continue;
                if (id.Parent is NameColonSyntax) continue;
                var decl = Bind(id);
                if (decl is not null && (ReferenceEquals(decl, source) ||
                    decl is VariableDeclaratorSyntax { Initializer.Value: IdentifierNameSyntax alias } &&
                    source is not null && ReferenceEquals(Bind(alias), source)))
                {
                    if (trigger && id.Parent is MemberAccessExpressionSyntax read && read.Expression == id
                        && read.Name.Identifier.Text == "Controller")
                        return Where(read);
                    continue;
                }
                // A spell template's bind context: its Caster is the player the
                // template was bound for, not the spell's controller as it resolves.
                if (decl is ParameterSyntax { Type: { } bindType } && bindType.ToString() == "SpellBindContext"
                    && id.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Caster" } casterRead
                    && casterRead.Expression == id && !effects.Span.Contains(decl.Span)
                    && !FallbackOfALiveRead(id)
                    && !(casterRead.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax helper }
                        && Reviewed.Any(r => helper.Expression.ToString().EndsWith(r, StringComparison.Ordinal))))
                    return Where(casterRead);
                if (HeldByTheBuilder(decl, creation, effects))
                {
                    if (!trigger && FallbackOfALiveRead(id)) continue;
                    if (IsNullCheck(id) || GivenToAReviewedHelper(id)) continue;
                    return Where(id.Ancestors().FirstOrDefault(a => a is InvocationExpressionSyntax) ?? id);
                }
                switch (decl)
                {
                    case VariableDeclaratorSyntax { Initializer: { } init }:
                        work.Push(init.Value);
                        break;
                    case LocalFunctionStatementSyntax local:
                        work.Push(local);
                        break;
                    case null when id.Parent is InvocationExpressionSyntax call && call.Expression == id:
                        foreach (var method in MethodsNamed(id)) work.Push(method);
                        break;
                }
            }
        }
        return null;
    }

    /// <summary>A <c>Player</c> parameter, or a local read from <c>.Controller</c>
    /// / <c>.Owner</c>, of a method that builds the ability (outside what it
    /// does as it resolves).</summary>
    private static bool HeldByTheBuilder(SyntaxNode? decl, SyntaxNode creation, SyntaxNode effects) =>
        decl is not null
        && !effects.Span.Contains(decl.Span)
        // Declared by a method (or local function) the ability is built in: not
        // by a helper it only calls, whose parameter takes what it is given.
        && decl.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or LambdaExpressionSyntax)
            is { } holder
        && creation.Ancestors().Contains(holder)
        && (IsEarlierPlayer(decl) || IsBoundCaster(decl));

    /// <summary>A local read from a spell template's <c>ctx.Caster</c>: the player
    /// the template was bound for (#5274).</summary>
    private static bool IsBoundCaster(SyntaxNode decl) =>
        decl is VariableDeclaratorSyntax { Initializer.Value: MemberAccessExpressionSyntax { Name.Identifier.Text: "Caster" } read }
        && read.Expression.ToString() == "ctx";

    /// <summary><c>x.Controller ?? player</c>: a live read, the player only its fallback.</summary>
    private static bool FallbackOfALiveRead(IdentifierNameSyntax id)
    {
        for (SyntaxNode node = id; node.Parent is ExpressionSyntax parent; node = parent)
        {
            if (parent is BinaryExpressionSyntax coalesce && coalesce.IsKind(SyntaxKind.CoalesceExpression)
                && coalesce.Right == node && coalesce.Left.ToString().Contains(".Controller", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>The player is handed to a helper that only keeps it as the player
    /// the ability is built for (<see cref="Reviewed"/>).</summary>
    private static bool GivenToAReviewedHelper(IdentifierNameSyntax id) =>
        Value(id).Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
        && Reviewed.Any(r => call.Expression.ToString().EndsWith(r, StringComparison.Ordinal));

    private static bool IsNullCheck(IdentifierNameSyntax id) =>
        Value(id).Parent is BinaryExpressionSyntax test
            && (test.IsKind(SyntaxKind.EqualsExpression) || test.IsKind(SyntaxKind.NotEqualsExpression))
        || id.Parent is IsPatternExpressionSyntax;

    private static IEnumerable<(string File, int Line, string? Why)> SitesIn(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax member
                || !member.Expression.ToString().EndsWith("GrantedAbility", StringComparison.Ordinal)) continue;
            var index = member.Name.Identifier.Text switch
            {
                "Triggered" or "Activated" or "ActivatedSet" or "Other" => 1,
                "Of" => 0,
                _ => -1,
            };
            if (index < 0 || call.ArgumentList.Arguments.Count <= index) continue;
            var line = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            yield return (file, line, Captured(call.ArgumentList.Arguments[index].Expression));
        }
    }

    /// <summary>The first use, in what the builder reaches, of a player taken
    /// before the ability runs; null when there is none.</summary>
    private static string? Captured(ExpressionSyntax builder)
    {
        var seen = new HashSet<SyntaxNode>();
        // Later: reached from a condition or effect, so what it reads is read as it runs.
        var work = new Stack<(SyntaxNode Node, bool Later)>();
        work.Push((builder, false));
        while (work.Count > 0)
        {
            var (node, later) = work.Pop();
            if (!seen.Add(node)) continue;
            foreach (var read in node.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>())
            {
                if (read.Name.Identifier.Text is not ("Controller" or "Owner")) continue;
                if (later || RunsLater(read, builder)) continue;
                var value = Value(read);
                if (value.Parent is ArgumentSyntax argument && !MayTake(argument)) return Where(argument.Parent!.Parent!);
            }
            foreach (var id in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id) continue;
                if (id.Parent is NameColonSyntax) continue;
                var decl = Bind(id);
                if (IsEarlierPlayer(decl) && !(later && decl is VariableDeclaratorSyntax))
                {
                    if (!MayUse(id)) return Where(id.Ancestors().FirstOrDefault(a => a is InvocationExpressionSyntax or MemberAccessExpressionSyntax) ?? id);
                    continue;
                }
                var next = later || RunsLater(id, builder);
                switch (decl)
                {
                    // A card is no way to a player: what is read off it is looked at where it is read.
                    case VariableDeclaratorSyntax { Initializer: { } init }
                        when !init.Value.ToString().Contains("CardDefinitionFactory.Build", StringComparison.Ordinal):
                        work.Push((init.Value, next));
                        break;
                    case LocalFunctionStatementSyntax local:
                        work.Push((local, next));
                        break;
                    case null:
                        foreach (var method in MethodsNamed(id)) work.Push((method, next));
                        break;
                }
            }
        }
        return null;
    }

    private static IEnumerable<MethodDeclarationSyntax> MethodsNamed(IdentifierNameSyntax id) =>
        id.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Members
            .OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.Text == id.Identifier.Text)
        ?? Enumerable.Empty<MethodDeclarationSyntax>();

    /// <summary>A player fixed before the ability runs.</summary>
    private static bool IsEarlierPlayer(SyntaxNode? decl) => decl switch
    {
        ParameterSyntax p => p.Type?.ToString().TrimEnd('?') == "Player",
        VariableDeclaratorSyntax { Initializer.Value: var value } v =>
            !v.Ancestors().Any(a => a is LambdaExpressionSyntax)
            && value.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
                .Any(m => m.Name.Identifier.Text is "Controller" or "Owner"
                    && Value(m) == value),
        _ => false,
    };

    /// <summary>Whether <paramref name="node"/> is in a lambda inside what is
    /// built (a condition or an effect), not in the builder itself.</summary>
    private static bool RunsLater(SyntaxNode node, ExpressionSyntax builder) =>
        node.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => l != builder);

    /// <summary>The expression <paramref name="node"/>'s player is the value of:
    /// around it any <c>!</c>, parentheses and <c>??</c>.</summary>
    private static ExpressionSyntax Value(ExpressionSyntax node)
    {
        while (node.Parent is ExpressionSyntax parent
               && (parent is ParenthesizedExpressionSyntax
                   || parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)
                   || parent.IsKind(SyntaxKind.CoalesceExpression)))
        {
            node = parent;
        }
        return node;
    }

    private static bool MayUse(IdentifierNameSyntax id)
    {
        // "x.Controller ?? player": a live read, the player only its fallback.
        for (SyntaxNode node = id; node.Parent is ExpressionSyntax parent; node = parent)
        {
            if (parent is BinaryExpressionSyntax coalesce && coalesce.IsKind(SyntaxKind.CoalesceExpression)
                && coalesce.Right == node && coalesce.Left.ToString().Contains(".Controller", StringComparison.Ordinal))
                return true;
        }
        var value = Value(id);
        return value.Parent switch
        {
            ArgumentSyntax argument => MayTake(argument),
            // Kept under another name: that name is read the same way.
            EqualsValueClauseSyntax => true,
            // A null check.
            BinaryExpressionSyntax test => test.IsKind(SyntaxKind.EqualsExpression) || test.IsKind(SyntaxKind.NotEqualsExpression),
            IsPatternExpressionSyntax => true,
            _ => false,
        };
    }

    /// <summary>Whether a player may be passed here: as the player an ability is
    /// built for, to a method of this file (read there), or to a reviewed
    /// helper.</summary>
    private static bool MayTake(ArgumentSyntax argument)
    {
        var list = (BaseArgumentListSyntax)argument.Parent!;
        switch (list.Parent)
        {
            case ObjectCreationExpressionSyntax creation when creation.Type.ToString().EndsWith("Ability", StringComparison.Ordinal):
                return argument.NameColon?.Name.Identifier.Text == "controller"
                    || (argument.NameColon is null && list.Arguments.IndexOf(argument) == 1);
            case ImplicitObjectCreationExpressionSyntax:
                return argument.NameColon?.Name.Identifier.Text == "controller";
            case InvocationExpressionSyntax call:
                var callee = call.Expression.ToString();
                if (call.Expression is InvocationExpressionSyntax made)
                    callee = made.Expression.ToString() + "()";
                if (Reviewed.Any(r => callee.EndsWith(r, StringComparison.Ordinal))) return true;
                return call.Expression is IdentifierNameSyntax name && MethodsNamed(name).Any();
            default:
                return false;
        }
    }

    private static string Where(SyntaxNode node)
    {
        var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var text = string.Join(' ', node.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return $"line {line}: {(text.Length > 100 ? text[..100] : text)}";
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
