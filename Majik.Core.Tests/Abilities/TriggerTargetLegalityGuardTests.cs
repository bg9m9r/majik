using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4252 — every triggered ability reaches the stack through one place,
/// <c>TriggerManager.PutPendingTriggersOnStackAsync</c>, and that place
/// removes a trigger with a required target and no legal choice (CR 603.3d)
/// before it pushes. Every stack push in the engine is listed here with what
/// it pushes, so a new push site (a new kind of trigger put on the stack
/// some other way) fails this test until it is shown to apply CR 603.3d.
/// The CR 608.2b half lives in <c>TriggeredAbility.ResolveAsync</c>, which
/// every trigger resolves through.
/// </summary>
[Trait("Category", "Guard")]
public sealed class TriggerTargetLegalityGuardTests
{
    /// <summary>Every stack push site: file and count, with what it pushes.</summary>
    private static readonly Dictionary<string, (int Count, string Pushes)> KnownPushSites = new(StringComparer.Ordinal)
    {
        ["Stack/OntoTheStack.cs"] = (2, "the one way onto the stack (#5300), called by the sites below: one overload announces the object as cast or activated"),
    };

    /// <summary>Every caller of the one way onto the stack: file and count, with what it puts there.</summary>
    private static readonly Dictionary<string, (int Count, string Puts)> KnownPutSites = new(StringComparer.Ordinal)
    {
        ["Abilities/TriggerManager.cs"] = (2, "triggers: the async drain (checked below) and the sync drain, which the live path suppresses (PriorityManager.SuppressInternalTriggerDrain)"),
        ["Game/Activating/BecomeActivated.cs"] = (1, "an activated or loyalty ability (CR 601.2i)"),
        ["Game/Casting/BecomeCast.cs"] = (1, "a spell (CR 601.2i)"),
        ["Services/SpellCopier.cs"] = (2, "a copy of a spell (CR 707.10)"),
    };

    private static readonly Regex StackPush = new(@"\b_?[sS]tack\.Push\(", RegexOptions.Compiled);
    private static readonly Regex StackPut = new(@"\bOntoTheStack\.(?:Put(?:SpellCopy)?|CopyActivation(?:Async)?)\(", RegexOptions.Compiled);

    [Fact]
    public void EveryStackPush_IsAKnownSite()
    {
        Sites(StackPush).Should().BeEquivalentTo(KnownPushSites.ToDictionary(k => k.Key, k => k.Value.Count),
            "a new way onto the stack must apply CR 603.3d to triggers (#4252) and announce targets (#5300) before it is listed");
        Sites(StackPut).Should().BeEquivalentTo(KnownPutSites.ToDictionary(k => k.Key, k => k.Value.Count),
            "a new way onto the stack must apply CR 603.3d to triggers (#4252) before it is listed");
    }

    private static Dictionary<string, int> Sites(Regex call)
    {
        var root = CoreRoot();
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith("bin/", StringComparison.Ordinal) && !rel.StartsWith("obj/", StringComparison.Ordinal))
            .Select(rel => (rel, n: File.ReadAllLines(Path.Combine(root, rel)).Count(l => call.IsMatch(l) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal))))
            .Where(x => x.n > 0)
            .ToDictionary(x => x.rel, x => x.n, StringComparer.Ordinal);
    }

    [Fact]
    public void TheAsyncTriggerDrain_RemovesATriggerWithNoLegalTarget_BeforeItPushes()
    {
        var text = File.ReadAllText(Path.Combine(CoreRoot(), "Abilities", "TriggerManager.cs"));
        var start = text.IndexOf("PutPendingTriggersOnStackAsync(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var push = text.IndexOf("OntoTheStack.Put(_stack, ability, _eventBus);", start, StringComparison.Ordinal);
        var check = text.IndexOf("NoLegalChoice(ta.TargetRequests, legalCounts)", start, StringComparison.Ordinal);
        check.Should().BeGreaterThan(start, "the drain checks CR 603.3d").And.BeLessThan(push, "before the push");
    }

    [Theory]
    [InlineData("Boros Reckoner", typeof(BorosReckonerTrigger), false)]
    [InlineData("Boros Reckoner", typeof(BorosReckonerTrigger), true)]
    [InlineData("Screaming Nemesis", typeof(ScreamingNemesisFactory.ScreamingNemesisTrigger), false)]
    [InlineData("Screaming Nemesis", typeof(ScreamingNemesisFactory.ScreamingNemesisTrigger), true)]
    public async Task LethalDamageFiringsRetainTheDeclaredRequest(string card, Type triggerType, bool copied)
    {
        using var game = new TestGame(carol: new());
        var source = (Permanent)game.Place(game.Bob, card);
        if (copied)
        {
            var firstCopy = (Permanent)game.Place(game.Bob, "Mutavault");
            CopyEffects.RegisterCopy(game.Services.Effects, firstCopy, source);
            var secondCopy = (Permanent)game.Place(game.Bob, "Mutavault");
            CopyEffects.RegisterCopy(game.Services.Effects, secondCopy, firstCopy);
            source = secondCopy;
        }
        var declaration = Assert.Single(source.Abilities.OfType<TriggeredAbility>());
        var sourceObject = source.Ref;
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var firings = new List<(TriggeredAbility Ability, IReadOnlyList<IReadOnlyList<object>> Targets)>();
        game.Services.EventBus.Subscribe<StackObjectAddedEvent>(e =>
        {
            if (e.StackObject is TriggeredAbility firing) firings.Add((firing, firing.ChosenTargets));
        });
        var damage = game.Record<DamageDealtEvent>();
        game.AddMana(game.Alice, "{R}");
        game.Script(game.Bob).QueueTargets([game.Carol]);

        (await game.CastAsync(game.Alice, bolt, source)).Should().BeTrue();
        await game.ResolveAsync();

        var (firing, targets) = Assert.Single(firings);
        Assert.IsType(triggerType, firing);
        Assert.Equal(sourceObject, firing.SourceObject);
        var request = Assert.Single(firing.TargetRequests);
        Assert.Equal(Assert.Single(declaration.TargetRequests), request);
        Assert.Equal(1, request.MinTargets);
        Assert.Equal(1, request.MaxTargets);
        Assert.Same(game.Carol, Assert.Single(Assert.Single(targets)));
        Assert.Single(game.Script(game.Bob).TargetRequestsSeen);
        Assert.Equal(ZoneType.Graveyard, source.Zone);
        Assert.Equal(17, game.Carol.LifeTotal);
        Assert.Single(damage, e => e.SourceCard == source && e.TargetPlayer == game.Carol && e.Amount == 3);
    }

    [Theory]
    [InlineData("Boros Reckoner", true)]
    [InlineData("Screaming Nemesis", false)]
    public async Task ACopyOffersLegalDamageTargetsRelativeToItself(string card, bool canTargetSelf)
    {
        using var game = new TestGame(carol: new());
        var siege = await game.EnterAsync(game.Alice, "Invasion of Alara // Awaken the Maelstrom");
        await game.ResolveAsync();
        var walker = game.Place(game.Alice, "Jace Beleren");
        var land = (Permanent)game.Place(game.Alice, "Mutavault");
        TypeEffects.RegisterLandAnimation(game.Services.Effects, land, null, 2, 2, grantsHaste: false);
        var bogle = game.Place(game.Alice, "Slippery Bogle");
        var sphinx = game.Place(game.Alice, "Sphinx of the Steel Wind");
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        game.Services.Effects.Register(AbilityEffects.GrantUntilEndOfTurn(bears, "Shroud"));
        var original = (Permanent)game.Place(game.Bob, card);
        var copy = (Permanent)game.Place(game.Bob, "Mutavault");
        CopyEffects.RegisterCopy(game.Services.Effects, copy, original);
        var shock = game.Place(game.Alice, "Shock", ZoneType.Hand);
        game.AddMana(game.Alice, "{R}");
        game.Script(game.Bob).QueueTargets([game.Carol]);

        (await game.CastAsync(game.Alice, shock, copy)).Should().BeTrue();
        await game.ResolveAsync();

        // CR 115.4, 707.2: "another" excludes this copy, not its template.
        var offered = Assert.Single(game.Script(game.Bob).TargetRequestsSeen).LegalCandidates;
        Assert.Equal(canTargetSelf, offered.Contains(copy));
        Assert.Contains(original, offered);
        Assert.Contains(land, offered);
        Assert.Contains(walker, offered);
        Assert.Contains(siege, offered);
        Assert.Contains(game.Carol, offered);
        Assert.DoesNotContain(bogle, offered);
        Assert.DoesNotContain(sphinx, offered);
        Assert.DoesNotContain(bears, offered);
        Assert.Equal(18, game.Carol.LifeTotal);
    }

    [Fact]
    public async Task DamageToObliteratorMakesTheDamagingControllerSacrificeWithoutTargeting()
    {
        using var game = new TestGame(alice: new(Deck: ["Wastes"]), carol: new());
        var source = (Permanent)game.Place(game.Bob, "Phyrexian Obliterator");
        var attacker = (Permanent)game.Place(game.Alice, "Gurmag Angler");
        for (var i = 0; i < 5; i++) game.Place(game.Alice, "Mountain");
        var sacrifices = game.Record<PermanentSacrificedEvent>();
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new(attacker, game.Bob)]));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new(source, attacker)]));

        await game.RunTurnAsync(game.Alice);

        Assert.Equal(ZoneType.Graveyard, source.Zone);
        Assert.Equal(ZoneType.Graveyard, attacker.Zone);
        Assert.Empty(game.Script(game.Bob).TargetRequestsSeen);
        Assert.Empty(game.Script(game.Alice).TargetRequestsSeen);
        Assert.Equal(5, sacrifices.Count);
        Assert.All(sacrifices, e => Assert.Same(game.Alice, e.SacrificingPlayer));
    }

    [Fact]
    public async Task ARequiredFiringWithNoLegalTargetsNeverGoesOnTheStack()
    {
        using var game = new TestGame(carol: new());
        var source = game.Place(game.Bob, "Screaming Nemesis");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var shroud = new PlayerShroudEffect(null, null, () => game.Players);
        shroud.Attach();
        try
        {
            game.AddMana(game.Alice, "{R}");
            var stack = game.Record<StackObjectAddedEvent>();

            (await game.CastAsync(game.Alice, bolt, source)).Should().BeTrue();
            await game.ResolveAsync();

            Assert.Equal(ZoneType.Graveyard, source.Zone);
            Assert.Empty(game.Script(game.Bob).TargetRequestsSeen);
            Assert.DoesNotContain(stack, e => e.StackObject is TriggeredAbility);
        }
        finally
        {
            shroud.Detach();
        }
    }

    private static string CoreRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj"))) dir = dir.Parent;
        var tests = dir?.FullName ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests.");
        return Path.Combine(Directory.GetParent(tests)!.FullName, "Majik.Core");
    }
}
