using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4225 — "At the beginning of your &lt;step&gt;" (CR 503.1a, 505.1, 513.1)
/// is the turn of the permanent's current controller (CR 108.4, 110.2), and
/// the "you" in what it does is the ability's controller, the player who
/// controlled the source when it triggered (CR 603.3a).
/// <see cref="Majik.Core.Abilities.Triggers.OnStepBegin"/> reads the source's
/// controller as the step begins; the ability's controller is stamped per
/// firing (<see cref="Majik.Core.Abilities.TriggeredAbility.ControllerWhenTriggered"/>)
/// and reaches the effects as <c>rc.Controller</c>.
///
/// <para>The guard: every triggered ability built in Majik.Core with an
/// <c>OnStepBegin(player, …)</c> condition has effects that do not use that
/// build-time player, nor a card's owner as "you". A stolen permanent's
/// upkeep trigger must not draw or cost life for its owner. Read the
/// controller from the resolution context (<c>rc.You(card)</c>), and use a
/// card's owner only for where the card goes (<c>card.Owner.Zones</c>,
/// CR 400.3).</para>
///
/// <para>The reader is syntactic (Roslyn): from the <c>effects:</c> argument
/// it follows names through the file — locals and fields to their
/// initialisers and assignments, local functions and methods to their
/// bodies — transitively, so an effect built in a local function (P1), an
/// outer effect awaiting an inner one (P2, the Echo shape) and
/// <c>card.Owner!.LoseLife</c> (P3) are all seen.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class StepTriggerYouGuardTests(ITestOutputHelper output)
{
    /// <summary>Files whose step trigger still uses the build-time player in
    /// its effects, with their item. Shrink-only.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal);

    [Fact]
    public void EveryStepTriggerEffect_ReadsTheControllerFromTheResolution()
    {
        var sites = Sites().ToList();
        output.WriteLine($"{sites.Count} step triggers");
        foreach (var s in sites) output.WriteLine($"{s.File}: {s.Player}{(s.UsesIt ? "  USES IT in: " + s.Why : "")}");

        sites.Count.Should().BeGreaterThan(40, "the inventory finds the step triggers");
        var offenders = sites.Where(s => s.UsesIt).Select(s => s.File).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        offenders.Except(Known.Keys).Should().BeEmpty(
            "a \"your <step>\" trigger's effects read \"you\" from the resolution (rc.Controller, CR 603.3a), not the player it was built for");
        Known.Keys.Except(offenders).Should().BeEmpty("the list only shrinks");
    }

    /// <summary>The guard's reader finds a captured player in an effect.</summary>
    [Fact]
    public void TheReader_FindsAnEffectThatUsesTheBuiltForPlayer()
    {
        const string bad = """
            class F { static void Create(Player owner, Card card) {
            var upkeepEffect = Effect.WithContext("x", rc => { owner.LoseLife(1); });
            var trigger = new TriggeredAbility(
                source: card,
                controller: owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { upkeepEffect });
            } }
            """;
        const string good = """
            class F { static void Create(Player owner, Card card) {
            var upkeepEffect = Effect.WithContext("x", rc => { rc.Controller.LoseLife(1); card.Owner!.Zones.Graveyard.AddCard(card); });
            var trigger = new TriggeredAbility(
                source: card,
                controller: owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { upkeepEffect });
            } }
            """;
        SitesIn("bad.cs", bad).Single().UsesIt.Should().BeTrue();
        SitesIn("good.cs", good).Single().UsesIt.Should().BeFalse();
    }

    /// <summary>P1 — the effect is built by a local function that captures
    /// the build-time player.</summary>
    [Fact]
    public void TheReader_FindsALocalFunctionThatCapturesThePlayer()
    {
        const string bad = """
            class F { static void Create(Player owner, Card card) {
            IEffect Build() => Effect.WithContext("x", rc => { owner.DrawCards(1); });
            var trigger = new TriggeredAbility(card, owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { Build() });
            } }
            """;
        SitesIn("p1.cs", bad).Single().UsesIt.Should().BeTrue();
    }

    /// <summary>P2 — an outer effect awaits an inner one that was built with
    /// the build-time player (the Echo shape), however many steps away.</summary>
    [Fact]
    public void TheReader_FindsAnInnerEffectThatUsesThePlayer()
    {
        const string bad = """
            class F { static void Create(Player controller, Permanent source) {
            var payOrSac = UpkeepPayUnlessConsequence.Build("x", controller, cost, consequence: () => { });
            var wrapped = payOrSac;
            var effect = new Effect("x", async ctx => { await wrapped.ExecuteAsync(ctx); });
            var trigger = new TriggeredAbility(source: source, controller: controller,
                condition: Triggers.OnStepBegin(controller, StepStateType.Upkeep),
                effects: new IEffect[] { effect });
            } }
            """;
        SitesIn("p2.cs", bad).Single().UsesIt.Should().BeTrue();
    }

    /// <summary>P3 — the effect treats the card's owner as "you"
    /// (<c>card.Owner!.LoseLife</c>). The owner is right only for where a card
    /// goes (its owner's graveyard, hand or library, CR 400.3).</summary>
    [Fact]
    public void TheReader_FindsTheCardsOwnerUsedAsYou()
    {
        const string bad = """
            class F { static void Create(Player owner, Card card) {
            var trigger = new TriggeredAbility(source: card, controller: owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { Effect.WithContext("x", rc => { card.Owner!.LoseLife(1); }) });
            } }
            """;
        SitesIn("p3.cs", bad).Single().UsesIt.Should().BeTrue();
    }

    /// <summary>A helper method whose parameter has the player's name is not a
    /// capture: what it is passed is checked where it is called.</summary>
    [Fact]
    public void TheReader_AllowsAHelperWhoseParameterSharesTheName()
    {
        const string good = """
            class F {
            static void Create(Player owner, Card card) {
            var trigger = new TriggeredAbility(source: card, controller: owner,
                condition: Triggers.OnStepBegin(owner, StepStateType.Upkeep),
                effects: new IEffect[] { Effect.WithContext("x", rc => Tick(card, rc.You(card))) });
            }
            static void Tick(Card card, Player owner) { owner.LoseLife(1); }
            }
            """;
        SitesIn("helper.cs", good).Single().UsesIt.Should().BeFalse();
    }

    private sealed record Site(string File, string Player, bool UsesIt, string Why = "");

    private static IEnumerable<Site> Sites()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        foreach (var f in Directory.GetFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            if (!text.Contains("OnStepBegin(", StringComparison.Ordinal)) continue;
            foreach (var s in SitesIn(Path.GetFileName(f), text)) yield return s;
        }
    }

    /// <summary>Every <c>new TriggeredAbility(…)</c> /
    /// <c>new DelayedTriggeredAbility(…)</c> with an <c>OnStepBegin(player, …)</c>
    /// condition, and whether anything its effects can reach uses that player
    /// or a card's owner as "you".</summary>
    private static IEnumerable<Site> SitesIn(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        var assigned = root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(a => a.Left is IdentifierNameSyntax)
            .Select(a => (Decl: Bind((IdentifierNameSyntax)a.Left), Value: a.Right))
            .Where(p => p.Decl is not null)
            .ToLookup(p => p.Decl!, p => (SyntaxNode)p.Value);
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (creation.Type.ToString() is not ("TriggeredAbility" or "DelayedTriggeredAbility")) continue;
            if (creation.ArgumentList is not { } args) continue;
            var step = args.Arguments
                .SelectMany(a => a.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                .FirstOrDefault(i => i.Expression.ToString().EndsWith("OnStepBegin", StringComparison.Ordinal));
            if (step?.ArgumentList.Arguments.FirstOrDefault()?.Expression is not IdentifierNameSyntax playerName) continue;
            var player = Bind(playerName);
            if (player is null) continue;
            // A trigger that works only off the battlefield (Squee, Arclight
            // Phoenix in a graveyard) has no permanent: its "you" is the
            // card's owner, the player it was built for (CR 108.3, 603.3a).
            var zones = Named(args, "activeZones");
            if (zones is not null && !zones.ToString().Contains("Battlefield", StringComparison.Ordinal)) continue;
            var effects = Named(args, "effects");
            if (effects is null) continue;
            // The trigger's source is the card itself, not a way to a player:
            // what is read off it (its controller, rc.You(card)) is per use.
            var source = (Named(args, "source") ?? args.Arguments.FirstOrDefault()?.Expression) is IdentifierNameSyntax s
                ? Bind(s) : null;
            var why = Reaches(effects, player, source, assigned);
            yield return new Site(file, playerName.Identifier.Text, why is not null, why ?? "");
        }
    }

    private static ExpressionSyntax? Named(ArgumentListSyntax args, string name) =>
        args.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == name)?.Expression;

    /// <summary>From the effects, follow every name to what it stands for —
    /// a local's initialiser and the values assigned to it, a local function
    /// or a method of the file — until something uses the build-time player
    /// (bound to the same declaration as the <c>OnStepBegin</c> argument) or a
    /// card's owner as "you". Returns where, or null.</summary>
    private static string? Reaches(SyntaxNode start, SyntaxNode player, SyntaxNode? source, ILookup<SyntaxNode, SyntaxNode> assigned)
    {
        var seen = new HashSet<SyntaxNode>();
        var work = new Stack<SyntaxNode>();
        work.Push(start);
        while (work.Count > 0)
        {
            var node = work.Pop();
            if (!seen.Add(node)) continue;
            if (OwnerAsYou(node)) return Where(node);
            foreach (var id in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id) continue; // x.Name is a member, not a local
                if (id.Parent is NameColonSyntax) continue;
                var decl = Bind(id);
                if (decl is not null && ReferenceEquals(decl, player)) return Where(node);
                if (decl is not null && ReferenceEquals(decl, source)) continue;
                // x.Member reads a value off x (a card's controller, its
                // zone): x itself is followed only when it is run as an
                // effect (x.ExecuteAsync(ctx), the Echo shape).
                if (id.Parent is MemberAccessExpressionSyntax read && read.Expression == id
                    && read.Name.Identifier.Text is not ("Execute" or "ExecuteAsync" or "Invoke" or "Resolve" or "ResolveAsync")) continue;
                switch (decl)
                {
                    case VariableDeclaratorSyntax { Initializer: { } init } v:
                        if (!IsAbility(init.Value)) work.Push(init.Value);
                        foreach (var value in assigned[v].Where(x => !IsAbility(x))) work.Push(value);
                        break;
                    case VariableDeclaratorSyntax v:
                        foreach (var value in assigned[v].Where(x => !IsAbility(x))) work.Push(value);
                        break;
                    case LocalFunctionStatementSyntax l:
                        work.Push(l);
                        break;
                    case null when id.Parent is InvocationExpressionSyntax call && call.Expression == id:
                        foreach (var m in id.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Members
                                     .OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.Text == id.Identifier.Text)
                                 ?? Enumerable.Empty<MethodDeclarationSyntax>())
                            work.Push(m);
                        break;
                }
            }
        }
        return null;
    }

    /// <summary>An ability is not a way to a player: its controller is
    /// stamped per firing, and an effect reads only its targets off it.</summary>
    private static bool IsAbility(SyntaxNode value) =>
        value is ObjectCreationExpressionSyntax { Type: var type }
        && type.ToString() is "TriggeredAbility" or "DelayedTriggeredAbility";

    /// <summary>The declaration <paramref name="id"/> names, by C# scope: the
    /// nearest enclosing lambda, local function or method parameter, local
    /// (declared in an enclosing block, a foreach, a pattern or an out var),
    /// local function, or field of the enclosing type. Null for anything else
    /// (a method, a type, a member of another type).</summary>
    private static SyntaxNode? Bind(IdentifierNameSyntax id)
    {
        var name = id.Identifier.Text;
        foreach (var scope in id.Ancestors())
        {
            switch (scope)
            {
                case SimpleLambdaExpressionSyntax l when l.Parameter.Identifier.Text == name:
                    return l.Parameter;
                case ParenthesizedLambdaExpressionSyntax l when l.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case AnonymousMethodExpressionSyntax a when a.ParameterList?.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case LocalFunctionStatementSyntax f when f.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case BaseMethodDeclarationSyntax m when m.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case ForEachStatementSyntax f when f.Identifier.Text == name:
                    return f;
                case BlockSyntax or SwitchSectionSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax
                    when LocalIn(scope, name) is { } local:
                    return local;
                case TypeDeclarationSyntax t
                    when t.Members.OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables)
                        .FirstOrDefault(v => v.Identifier.Text == name) is { } field:
                    return field;
            }
        }
        return null;
    }

    /// <summary>A local, local function or pattern / out variable named
    /// <paramref name="name"/> declared directly in <paramref name="scope"/>
    /// (not inside a nested block, lambda or local function).</summary>
    private static SyntaxNode? LocalIn(SyntaxNode scope, string name)
    {
        foreach (var n in scope.DescendantNodes(d => d == scope || !OpensScope(d)))
        {
            switch (n)
            {
                case VariableDeclaratorSyntax v when v.Identifier.Text == name && v.Parent?.Parent is LocalDeclarationStatementSyntax or UsingStatementSyntax or ForStatementSyntax:
                    return v;
                case LocalFunctionStatementSyntax f when f.Identifier.Text == name:
                    return f;
                case SingleVariableDesignationSyntax d when d.Identifier.Text == name:
                    return d;
            }
        }
        return null;
    }

    private static bool OpensScope(SyntaxNode n) =>
        n is BlockSyntax or LambdaExpressionSyntax or AnonymousMethodExpressionSyntax or LocalFunctionStatementSyntax;

    /// <summary>Where the use is: the line and the start of the node.</summary>
    private static string Where(SyntaxNode node)
    {
        var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var text = string.Join(' ', node.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return $"line {line}: {(text.Length > 80 ? text[..80] : text)}";
    }

    /// <summary>P3 — <c>x.Owner</c> (or <c>x.Owner!</c>) acted on as a player
    /// (<c>.LoseLife</c>, <c>.DrawCards</c>, <c>.ManaPool</c>, …). Where a card
    /// goes, <c>x.Owner.Zones</c>, is the owner's by rule (CR 400.3).</summary>
    private static bool OwnerAsYou(SyntaxNode node) =>
        node.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(ma =>
            ma.Name.Identifier.Text == "Owner"
            && Unwrapped(ma).Parent switch
            {
                MemberAccessExpressionSyntax next when next.Expression == Unwrapped(ma) => next.Name.Identifier.Text != "Zones",
                ConditionalAccessExpressionSyntax c when c.Expression == Unwrapped(ma) =>
                    !c.WhenNotNull.ToString().StartsWith(".Zones", StringComparison.Ordinal),
                _ => false,
            });

    /// <summary><paramref name="node"/>, or the <c>!</c> around it.</summary>
    private static SyntaxNode Unwrapped(SyntaxNode node) =>
        node.Parent is PostfixUnaryExpressionSyntax bang && bang.IsKind(SyntaxKind.SuppressNullableWarningExpression) ? bang : node;

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
