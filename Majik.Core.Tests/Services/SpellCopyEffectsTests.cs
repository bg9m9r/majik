using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Services;

/// <summary>
/// #4435 — CR 707.10 / 707.10c / 702.40a: a copy of a spell has its own
/// effects, built for its own targets. Storm's copies may choose new targets,
/// also for a spell whose target request is read from its description
/// (Grapeshot's "any target"). The real-game version of the storm case waits
/// on #3593 (storm reads no turn state in a real game); the Reverberate cases
/// are proved in <c>FactorySpellsInAGameTests.SpellCopies</c>.
/// </summary>
public class SpellCopyEffectsTests
{
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly SpellCastFlow _flow;
    private readonly StackResolver _resolver;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public SpellCopyEffectsTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        var zones = new ZoneService(_bus);
        _flow = new SpellCastFlow(_stack, zones, _bus);
        _resolver = new StackResolver(_bus, zones);
    }

    private GameContext Ctx() =>
        new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    [Fact]
    public async Task StormCopy_OfATextReadTargetSpell_IsOfferedTheLivePool_AndHitsTheNewTarget()
    {
        var bear = new Creature("Bear", "1G", 1, 1) { Owner = _bob, Controller = _bob, Zone = ZoneType.Battlefield };
        _bob.Zones.Battlefield.AddCard(bear);

        var turn = new TurnState();
        turn.RecordSpellCast(_alice, new HashSet<ManaColor> { ManaColor.Red }); // an earlier spell
        var grapeshot = GrapeshotFactory.Create(_alice);
        grapeshot.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(grapeshot);
        var storm = Majik.Core.Keywords.StormHelper.Build(grapeshot, _alice, _stack, turn);

        var caster = new ScriptedAgent();
        caster.QueueTargets(new object[] { _bob });
        caster.QueueMana(ManaPayment.Empty);
        await _flow.CastAsync(_alice, grapeshot, GrapeshotFactory.BuildSpellDefinition(x => x), caster, Ctx(), alternativeCost: null);
        var original = _stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single();
        turn.RecordSpellCast(_alice, new HashSet<ManaColor> { ManaColor.Red }); // Grapeshot itself
        storm.Condition.Matches(new SpellCastEvent(original), storm).Should().BeTrue();

        // The storm trigger resolves: the copy's controller is asked for new targets.
        var copier = new RecordingAgent(bear);
        var rc = ResolutionContext.For(_alice, copier, Ctx(), null, default, sourceCard: grapeshot);
        foreach (var e in storm.Effects) await e.ExecuteAsync(rc);

        copier.Offered.Should().NotBeNull("CR 702.40a: the copier may choose new targets for the copy");
        copier.Offered!.LegalCandidates.Should().Contain(new object[] { bear, _bob, _alice },
            "the prompt offers the pool a cast of \"any target\" would");
        copier.Offered.MinTargets.Should().Be(0, "choosing none keeps the original target");

        await _resolver.ResolveTopAsync(_stack, game: Ctx()); // the copy
        bear.Damage.Should().Be(1, "CR 707.10c: the copy acts on its new target");
        _bob.LifeTotal.Should().Be(20, "the copy does not act on the original's target");
        await _resolver.ResolveTopAsync(_stack, game: Ctx()); // the original
        _bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task CopyThatKeepsItsTarget_ActsOnIt_AndHasItsOwnEffects()
    {
        var turn = new TurnState();
        turn.RecordSpellCast(_alice, new HashSet<ManaColor> { ManaColor.Red });
        var grapeshot = GrapeshotFactory.Create(_alice);
        grapeshot.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(grapeshot);
        var caster = new ScriptedAgent();
        caster.QueueTargets(new object[] { _bob });
        caster.QueueMana(ManaPayment.Empty);
        await _flow.CastAsync(_alice, grapeshot, GrapeshotFactory.BuildSpellDefinition(x => x), caster, Ctx(), alternativeCost: null);
        var original = _stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single();

        var keeps = new ScriptedAgent();
        keeps.QueueTargets(Array.Empty<object>());
        await SpellCopier.PushCopyOfTopSpellAsync(_stack, original, keeps, Ctx());
        var copy = (Majik.Core.Spells.Spell)_stack.Top!;

        copy.Effects.Should().NotBeEmpty();
        copy.Effects.Should().NotIntersectWith(original.Effects, "CR 707.10: the copy's effects are built for the copy");
        await _resolver.ResolveTopAsync(_stack, game: Ctx());
        _bob.LifeTotal.Should().Be(19, "declining keeps the original's target");
    }

    [Fact]
    public async Task CopyRetarget_ThatChangesTheNumberOfTargets_KeepsTheSlot()
    {
        var grapeshot = GrapeshotFactory.Create(_alice);
        grapeshot.SetZone(ZoneType.Hand);
        _alice.Zones.Hand.AddCard(grapeshot);
        var caster = new ScriptedAgent();
        caster.QueueTargets(new object[] { _bob });
        caster.QueueMana(ManaPayment.Empty);
        await _flow.CastAsync(_alice, grapeshot, GrapeshotFactory.BuildSpellDefinition(x => x), caster, Ctx(), alternativeCost: null);
        var original = _stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single();

        // CR 707.10 / 115.7 — the number of targets is copied; two picks for a
        // one-target slot are not a legal new choice, so the slot is kept.
        var greedy = new ScriptedAgent();
        greedy.QueueTargets(new object[] { _alice, _bob });
        await SpellCopier.PushCopyOfTopSpellAsync(_stack, original, greedy, Ctx());
        var copy = (Majik.Core.Spells.Spell)_stack.Top!;

        copy.ChosenTargets.Should().Equal(_bob);
        await _resolver.ResolveTopAsync(_stack, game: Ctx());
        _bob.LifeTotal.Should().Be(19);
        _alice.LifeTotal.Should().Be(20);
    }

    /// <summary>
    /// Guard over every copy source: an effect that copies a spell goes
    /// through <see cref="SpellCopier.PushCopyAsync"/>, so its copy's
    /// controller is offered new targets from the live pool and the copy's
    /// effects are built for its own targets. Copies are built only in
    /// <c>SpellCopier</c>.
    /// </summary>
    [Fact]
    public void EveryCopySource_GoesThroughPushCopyAsync()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var files = Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => Path.GetFileName(f) != "SpellCopier.cs")
            .Select(f => (Name: Path.GetFileName(f), Code: StripComments(File.ReadAllText(f))))
            .ToList();

        files.Where(f => Regex.IsMatch(f.Code, @"SpellCopier\.PushCopyOfTopSpell(Async)?\s*\("))
            .Select(f => f.Name)
            .Should().BeEmpty("a copy source calls SpellCopier.PushCopyAsync (CR 707.10c new targets, own effects)");
        files.Where(f => Regex.IsMatch(f.Code, @"(?<![.\w])IsCopy\s*=\s*true"))
            .Select(f => f.Name)
            .Should().BeEmpty("copies of spells are built only by SpellCopier");
        files.Count(f => f.Code.Contains("SpellCopier.PushCopyAsync(")).Should().BeGreaterThanOrEqualTo(8,
            "storm, Twincast/Reverberate, Galvanic Iteration, Doublecast, Pyromancer Ascension, Sea Gate Stormcaller, Leyline of Resonance, Mirrorpool");
    }

    private static string StripComments(string code) =>
        Regex.Replace(code, @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    /// <summary>Answers a target prompt with <paramref name="pick"/> and keeps the prompt.</summary>
    private sealed class RecordingAgent(object pick) : Majik.Core.Tests.Helpers.DelegatingAgent
    {
        public TargetRequest? Offered { get; private set; }

        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, System.Threading.CancellationToken ct = default)
        {
            Offered = request;
            return Task.FromResult<IReadOnlyList<object>>(new[] { pick });
        }
    }
}
