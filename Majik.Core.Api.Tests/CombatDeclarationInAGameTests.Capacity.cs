using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

public partial class CombatDeclarationInAGameTests
{
    private static Permanent PutCapacity(LiveTable t, string name, int? additional)
    {
        var blocker = (Permanent)t.In(t.Bob, ZoneType.Battlefield, name);
        var effects = t.Bob.Game!.Services.Effects;
        effects.Register(additional is { } n ? RuleEffects.AdditionalBlocksThisTurn(blocker, n)
            : RuleEffects.UnlimitedBlocksThisTurn(blocker));
        return blocker;
    }

    private static IReadOnlyList<AttackerDeclarationDto> AttackWithAll(LiveTable t) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Select(a => new AttackerDeclarationDto(a.InstanceId, t.Bob.Id)).ToArray();

    private static BlockerDeclarationDto[] Pairs(LiveTable t, string blocker, params int[] indices) =>
        indices.Select(i => new BlockerDeclarationDto(Id(t, t.Bob, blocker), AttackWithAll(t)[i].AttackerInstanceId)).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapacityTwo_RefusesExcessAndDuplicateEdges_ThenCommitsInSubmittedOrder(bool duplicate)
    {
        var committed = new List<(Guid, Guid)>();
        var declarations = 0;
        Guid[] expected = [];
        var (table, run) = await Play(new Seat(Battlefield: ["Grizzly Bears", "Grizzly Bears", "Grizzly Bears"]),
            new Seat(Battlefield: ["Knight of Sorrows"]), AttackWithAll, null,
            t => Pairs(t, "Knight of Sorrows", duplicate ? [0, 0] : [0, 1, 2]),
            t =>
            {
                declarations.Should().Be(0);
                committed.Should().BeEmpty();
                var answer = Pairs(t, "Knight of Sorrows", 2, 0);
                expected = answer.Select(p => p.AttackerInstanceId).ToArray();
                return answer;
            },
            t =>
            {
                PutCapacity(t, "Knight of Sorrows", 1);
                t.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ => declarations++);
                t.Facade.EventBus.Subscribe<CreatureBlocksEvent>(e => committed.Add((e.Blocker.InstanceId, e.BlockedAttacker.InstanceId)));
            });
        using var facade = table.Facade;
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain(duplicate ? "more than once" : "at most 2");
        run.BlockPrompt!.BlockOptions.Should().ContainSingle().Which.MaxAttackers.Should().Be(2);
        committed.Select(p => p.Item2).Should().Equal(expected);
        declarations.Should().Be(1);
        table.Bob.LifeTotal.Should().Be(18);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task UnlimitedCapacity_CanChooseAnyNumberOfDifferentObjectsWithTheSameName(int count)
    {
        var (table, run) = await Play(new Seat(Battlefield: Enumerable.Repeat("Grizzly Bears", 5).ToArray()),
            new Seat(Battlefield: ["Palace Guard"]), AttackWithAll, null,
            t => Pairs(t, "Palace Guard", Enumerable.Range(0, count).ToArray()),
            setup: t => PutCapacity(t, "Palace Guard", null));
        using var facade = table.Facade;
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().BeEmpty();
        run.BlockPrompt!.BlockOptions.Should().ContainSingle().Which.MaxAttackers.Should().Be(5);
        table.Bob.LifeTotal.Should().Be(20 - 2 * (5 - count));
    }

    [Theory]
    [InlineData(2, false, false, 2)]
    [InlineData(3, false, false, 2)]
    [InlineData(3, true, false, 2)]
    [InlineData(3, true, true, 3)]
    public async Task Lure_MaximumCountsPairsAndMenaceCountsDifferentBlockers(int attackers, bool menace, bool helper, int maximum)
    {
        PromptDto? prompt = null;
        var (table, run) = await Play(new Seat(Battlefield: Enumerable.Repeat("Grizzly Bears", attackers).ToArray()),
            new Seat(Battlefield: helper ? ["Knight of Sorrows", "Grizzly Bears"] : ["Knight of Sorrows"]),
            AttackWithAll, null, _ => [], _ => prompt!.DefaultBlocks!, t =>
            {
                PutCapacity(t, "Knight of Sorrows", 1);
                var creatures = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToArray();
                foreach (var attacker in creatures)
                    attacker.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", attacker, t.Alice));
                if (menace) creatures[0].AddAbility(new KeywordAbility("Menace", creatures[0], t.Alice));
                t.Facade.SubscribePrompts(p =>
                {
                    if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) prompt = p;
                });
            });
        using var facade = table.Facade;
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle();
        prompt!.RequirementsToObey.Should().Be(maximum);
        prompt.DefaultBlocks.Should().HaveCount(maximum);
    }

    [Fact]
    public async Task TargetedRequirement_OverlapsLureAndMakesAVoluntaryMenaceHelperNecessary()
    {
        PromptDto? prompt = null;
        var (table, run) = await Play(new Seat(Battlefield: ["Mirran Crusader", "Insolent Neonate", "Serra Angel"]),
            new Seat(Battlefield: ["Palace Guard", "Grizzly Bears"]), AttackWithAll, null,
            t => Pairs(t, "Palace Guard", 0, 1), _ => prompt!.DefaultBlocks!, t =>
            {
                var blocker = PutCapacity(t, "Palace Guard", null);
                t.Bob.Game!.Services.Effects.Register(RuleEffects.BlockEachAttackerThisTurn(blocker));
                var lure = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mirran Crusader");
                lure.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", lure, t.Alice));
                t.Facade.SubscribePrompts(p =>
                {
                    if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) prompt = p;
                });
            });
        using var facade = table.Facade;
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().ContainSingle().Which.Should().Contain("2 or more creatures");
        prompt!.RequirementsToObey.Should().Be(3);
        prompt.DefaultBlocks.Should().HaveCount(3);
        prompt.BlockOptions!.Single(o => o.MaxAttackers == 2).RequirementWeights.Should().Equal(2, 1);
    }
    [Theory]
    [InlineData(true, 1, 0)]
    [InlineData(false, 1, 1)]
    [InlineData(false, 2, 0)]
    [InlineData(true, 0, 1)]
    public async Task MultiBlock_CostScopeDeterminesTheTotalAndRefusalPaysNothing(bool blockerWide, int lands, int refusals)
    {
        Permanent[] mana = [];
        var (table, run) = await Play(new Seat(Battlefield: ["Grizzly Bears", "Centaur Courser"]),
            new Seat(Battlefield: ["Knight of Sorrows", .. Enumerable.Repeat("Wastes", lands)]), AttackWithAll, null,
            t => Pairs(t, "Knight of Sorrows", 0, 1), _ =>
            {
                mana.Should().OnlyContain(l => !l.IsTapped);
                return [];
            }, t =>
            {
                PutCapacity(t, "Knight of Sorrows", 1);
                mana = t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Where(l => l.Name == "Wastes").ToArray();
                var costs = t.Bob.Game!.Services.AttackRestrictions;
                if (blockerWide) costs.Register(BlockCost.PerBlocker(_ => 1));
                else costs.Register(new BlockCost((_, _) => 1));
                foreach (var a in t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>())
                    a.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", a, t.Alice));
            });
        using var facade = table.Facade;
        run.Problems.Should().BeEmpty();
        run.Refusals.Should().HaveCount(refusals);
        run.BlockPrompt!.RequirementsToObey.Should().Be(0);
        mana.Count(l => l.IsTapped).Should().Be(refusals == 0 ? lands : 0);
        table.Bob.LifeTotal.Should().Be(refusals == 0 ? 20 : 15);
    }

    [Fact]
    public async Task SeveralPairsFromOneCreatureStillCannotBlockAlone()
    {
        var (table, run) = await Play(new Seat(Battlefield: ["Grizzly Bears", "Centaur Courser"]),
            new Seat(Battlefield: ["Mogg Flunkies"]), AttackWithAll, null,
            t => Pairs(t, "Mogg Flunkies", 0, 1), setup: t => PutCapacity(t, "Mogg Flunkies", 1));
        using var facade = table.Facade;
        run.Refusals.Should().ContainSingle().Which.Should().Contain("alone");
        run.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(15);
    }


    [Fact]
    public async Task BlockOfferIncludesTheDefendersPlayerPlaneswalkerAndBattleGroup()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Invasion of Gobakhan // Lightshield Array"],
                Battlefield: ["Grizzly Bears", "Grizzly Bears", "Grizzly Bears", "Grizzly Bears"]),
            new Seat(Battlefield: ["Palace Guard", "Gideon Jura"]), new Seat(Battlefield: ["Centaur Courser"]));
        using var facade = table.Facade;
        var guard = PutCapacity(table, "Palace Guard", null);
        var attackers = table.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Grizzly Bears")
            .Select(c => c.InstanceId).ToArray();
        var walker = Id(table, table.Bob, "Gideon Jura");
        var siege = (Permanent)table.In(table.Alice, ZoneType.Hand, "Invasion of Gobakhan");
        var setup = new ScriptedAgent();
        setup.QueueChoice(_ => [table.Bob]);
        using (facade.Game.EnterScope())
            await facade.Game.Services.Zones.MoveCardAsync(siege, ZoneType.Hand, ZoneType.Battlefield,
                ResolutionContext.For(table.Alice, setup, game: null, chosenTargets: null), table.Alice);
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand(
            [new(attackers[0], table.Bob.Id), new(attackers[1], walker), new(attackers[2], siege.InstanceId),
                new(attackers[3], table.Carol.Id)]) : null;
        table.Blocks.AddRange(attackers.Take(3).Select(a => (guard.InstanceId, a)));
        table.Blocks.Add((Id(table, table.Carol, "Centaur Courser"), attackers[3]));
        var declared = new List<Guid>();
        facade.EventBus.Subscribe<CreatureBlocksEvent>(e => declared.Add(e.BlockedAttacker.InstanceId));

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        var offers = table.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))).ToArray();
        offers.Select(p => p.PlayerId).Should().Equal(table.Bob.Id, table.Carol.Id);
        offers[0].BlockOptions.Should().ContainSingle().Which.AttackerIds.Should().Equal(attackers.Take(3));
        offers[1].AttackerIds.Should().Equal(attackers[3]);
        declared.Should().Equal(attackers);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReplayPreservesOrderedPairsWithRepeatedBlockerAndSameNameAttackers(int count)
    {
        LiveTable Position()
        {
            var t = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Grizzly Bears"]),
                new Seat(Battlefield: ["Palace Guard"]));
            var guard = PutCapacity(t, "Palace Guard", count - 1);
            var attackers = AttackWithAll(t).Select(a => a.AttackerInstanceId).ToArray();
            t.Attack.AddRange(attackers);
            t.Blocks.AddRange(attackers.Reverse().Take(count).Select(a => (guard.InstanceId, a)));
            return t;
        }

        var table = Position();
        using var facade = table.Facade;
        GameSnapshot? snapshot = null;
        table.Observe = p =>
        {
            if (count == 2 ? p.DamageDivisionView?.SourceCardName == "Palace Guard"
                : facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.DeclareBlockers
                    && p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
                snapshot ??= facade.SaveSnapshot();
        };
        await table.RunAsync(_ => null, maxTurns: 1);
        table.Problems.Should().BeEmpty();
        snapshot.Should().NotBeNull();
        var saved = System.Text.Json.JsonSerializer.Deserialize<GameSnapshot>(
            System.Text.Json.JsonSerializer.Serialize(snapshot))!;
        using var restored = await GameFacade.FromSnapshot(saved, () => Position().Facade)
            .WaitAsync(Majik.TestSupport.HangGuard.Bound);
        var blocker = restored.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single();
        var expected = restored.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Reverse().Take(count);
        restored.Alice.Game!.Combat!.Blocks.Where(b => b.Blocker == blocker.Ref)
            .Select(b => b.Attacker).Should().Equal(expected.Select(a => a.Ref));
    }

    [Fact(Skip = "Blocked by Majik-Gaming/majik#5009")]
    public async Task ConcedingBetweenDefendersDiscardsTheDepartedSeatsProposal()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Centaur Courser"]),
            new Seat(Battlefield: ["Palace Guard"]), new Seat(Battlefield: ["Grizzly Bears"]));
        using var facade = table.Facade;
        var guard = PutCapacity(table, "Palace Guard", null);
        var bears = Id(table, table.Alice, "Grizzly Bears");
        var courser = Id(table, table.Alice, "Centaur Courser");
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id
            ? new DeclareAttackersCommand([new(bears, table.Bob.Id), new(courser, table.Carol.Id)]) : null;
        table.Blocks.Add((guard.InstanceId, bears));
        table.Blocks.Add((Id(table, table.Carol, "Grizzly Bears"), courser));
        var committed = new List<Guid>();
        facade.EventBus.Subscribe<CreatureBlocksEvent>(e => committed.Add(e.BlockedAttacker.InstanceId));
        Task? concession = null;
        table.Observe = p =>
        {
            if (p.PlayerId == table.Carol.Id && p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)))
                concession = facade.ConcedeAsync(table.Bob.Id);
        };
        await table.RunAsync(_ => null, maxTurns: 1);
        (await Task.WhenAny(concession!, Task.Delay(Majik.TestSupport.HangGuard.Bound))).Should().BeSameAs(concession);
        await concession!;
        table.Problems.Should().BeEmpty();
        table.Bob.HasLost.Should().BeTrue();
        committed.Should().Equal(courser);
    }
}
