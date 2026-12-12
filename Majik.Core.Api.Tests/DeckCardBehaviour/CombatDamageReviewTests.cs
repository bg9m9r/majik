using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class CombatDamageReviewTests
{
    private const int Seed = 5584;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NinthIllegalDivision_LeavesTheExactSuggestionPendingUntilItIsAnswered(bool edit)
    {
        using var facade = TwoBlockers();
        using var prompts = new CombatPrompts(facade);
        var review = await ReachPromptLimit(facade, prompts);

        CheckReview(review, facade);
        var targets = review.DamageDivisionView!.Targets;
        var logCount = facade.Log.Count;
        await Refuse(facade, review, "total", (0, 1), (1, 5));
        await Refuse(facade, review, "negative", (0, -1), (1, 6));
        await Refuse(facade, review, "total", (0, int.MaxValue), (1, int.MaxValue));
        await Assert.ThrowsAsync<InvalidOperationException>(() => facade.SubmitAsync(
            new ChooseDamageDivisionCommand([new(targets[0].TargetId, 1), new(targets[1].TargetId, 4), new(Guid.Empty, 0)])
            { PlayerId = review.PlayerId }).WaitAsync(HangGuard.Bound));
        await Refuse(facade, review, "duplicate", (0, 0), (0, 1), (1, 4));
        facade.Log.Count.Should().Be(logCount);
        prompts.Reader.TryRead(out _).Should().BeFalse();
        CheckUndamaged(facade, prompts);

        await Submit(facade, review, Division(review, (0, edit ? 4 : 2), (1, edit ? 1 : 3)));
        prompts.Damage.Where(e => e.SourceCard?.Name == "Gurmag Angler")
            .Select(e => (e.TargetCard!.InstanceId, e.Amount))
            .Should().Equal((targets[0].TargetId, edit ? 4 : 2), (targets[1].TargetId, edit ? 1 : 3));
        facade.Log.Count.Should().Be(logCount + 1);
    }

    [Fact]
    public async Task PendingDivision_ReplaysTheSameOfferAndLogsAnExplicitAcceptanceOnce()
    {
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        using var facade = TwoBlockers();
        using var prompts = new CombatPrompts(facade);
        var review = await ReachPromptLimit(facade, prompts);
        CheckReview(review, facade);

        var onEntry = facade.SaveSnapshot();
        await Refuse(facade, review, "total", (0, 4), (1, 2));
        var afterRefusal = facade.SaveSnapshot();
        afterRefusal.Log.Count.Should().Be(onEntry.Log.Count);

        foreach (var snapshot in new[] { onEntry, afterRefusal })
        {
            using var replayIds = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
            CombatPrompts? restoredPrompts = null;
            using var restored = await GameFacade.FromSnapshot(snapshot, TwoBlockers,
                onFacadeCreated: f => restoredPrompts = new CombatPrompts(f)).WaitAsync(HangGuard.Bound);
            using var restoredFeed = restoredPrompts!;
            var restoredReview = await restoredFeed.Until(p => p.Label?.Contains("Confirm or correct") == true);
            restoredReview.Notice.Should().Be(review.Notice);
            CheckReview(restoredReview, restored);
            restoredReview.DamageDivisionView.Should().BeEquivalentTo(review.DamageDivisionView);
            CheckUndamaged(restored, restoredFeed);
            await Submit(restored, restoredReview, Division(restoredReview, (0, 1), (1, 4)));
            restoredFeed.Damage.Where(e => e.SourceCard?.Name == "Gurmag Angler")
                .Select(e => e.Amount).Should().Equal(1, 4);
            restored.Log.Count.Should().Be(onEntry.Log.Count + 1);
        }

        await Submit(facade, review, Division(review, (0, 1), (1, 4)));
        var accepted = facade.SaveSnapshot();
        using var finalIds = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        var replayedDamage = new List<CombatDamageDealtEvent>();
        using var completed = await GameFacade.FromSnapshot(accepted, TwoBlockers,
            onFacadeCreated: f => f.EventBus.Subscribe<CombatDamageDealtEvent>(replayedDamage.Add)).WaitAsync(HangGuard.Bound);
        prompts.Damage.Should().HaveCount(4);
        replayedDamage.Select(e => (e.SourceInstanceId, e.TargetInstanceId, e.Amount)).Should()
            .Equal(prompts.Damage.Select(e => (e.SourceInstanceId, e.TargetInstanceId, e.Amount)));
        completed.Log.Count.Should().Be(accepted.Log.Count);
        completed.GetState().Players.Should().BeEquivalentTo(accepted.State.Players);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WholeStepRepair_RemainsPendingAndOnlyAllowsEditsThatKeepTheStepLegal(bool multiPoint)
    {
        var table = multiPoint
            ? LiveTable.Create(new Seat(Battlefield: ["Memnite", "Hill Giant", "Grizzly Bears"]),
                new Seat(Battlefield: ["Knight of Sorrows", "Grizzly Bears", "Memnite"]))
            : LiveTable.Create(new Seat(Battlefield: ["Memnite", "Hill Giant"]),
                new Seat(Battlefield: ["Knight of Sorrows", "Grizzly Bears"]));
        using var facade = table.Facade;
        var trampler = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Memnite");
        var giant = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var knight = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Knight of Sorrows");
        var bears = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var other = multiPoint ? (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears") : null;
        var otherBlocker = multiPoint ? (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Memnite") : null;
        using (table.Alice.Game!.EnterScope())
        {
            EffectDef.GrantKeywords.GrantTo(trampler, "trample");
            if (multiPoint)
            {
                trampler.Counters.Add(CounterType.PlusOnePlusOne, 3);
                other!.Counters.Add(CounterType.PlusOnePlusOne, 1);
                EffectDef.GrantKeywords.GrantTo(giant, "trample");
            }
        }
        facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ =>
        {
            LiveAttack.Block(knight, giant);
            if (multiPoint) LiveAttack.Block(knight, other!);
        });

        using var prompts = new CombatPrompts(facade);
        await prompts.Start((f, p) =>
        {
            if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)))
            {
                var attackers = multiPoint ? new[] { trampler, giant, other! } : [trampler, giant];
                return new DeclareAttackersCommand(attackers.Select(a => new AttackerDeclarationDto(a.InstanceId, table.Bob.Id)).ToArray());
            }
            if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)))
            {
                BlockerDeclarationDto[] blocks = multiPoint
                    ? [new(knight.InstanceId, trampler.InstanceId), new(bears.InstanceId, trampler.InstanceId), new(otherBlocker!.InstanceId, other!.InstanceId)]
                    : [new(knight.InstanceId, trampler.InstanceId), new(bears.InstanceId, giant.InstanceId)];
                return new DeclareBlockersCommand(blocks);
            }
            return SnapshotReplayTests.NextCommand(f, p);
        });
        var review = await prompts.Until(p => p.DamageDivisionView?.Combat == true);
        for (var round = 0; round < 3; round++)
        {
            // Each round leaves Knight short. Later divisions can supply its lethal
            // damage until the assignments are judged together (CR 510.1e).
            while (review.DamageDivisionView is { } view && !review.Label!.Contains("Confirm or correct"))
            {
                var to = view.SourceCardName switch
                {
                    "Memnite" when review.PlayerId == table.Alice.Id => multiPoint
                        ? new[] { (bears.InstanceId, 2), (table.Bob.Id, 2) } : [(table.Bob.Id, 1)],
                    "Hill Giant" => [(multiPoint ? table.Bob.Id : bears.InstanceId, 3)],
                    "Grizzly Bears" when review.PlayerId == table.Alice.Id => [(otherBlocker!.InstanceId, 3)],
                    _ => view.Targets.Select(t => (t.TargetId, t.SuggestedAmount!.Value)).ToArray(),
                };
                await Submit(facade, review, new ChooseDamageDivisionCommand(to.Select(t => new DamageDivisionAllocationDto(t.Item1, t.Item2)).ToArray()));
                review = await prompts.Until(p => p.DamageDivisionView?.Combat == true);
                if (review.PlayerId == table.Alice.Id && review.DamageDivisionView!.SourceCardName == "Memnite") break;
            }
        }

        review.PlayerId.Should().Be(table.Alice.Id);
        review.Label.Should().Contain("short of lethal damage").And.Contain("Confirm or correct the suggested division");
        var proposed = review.DamageDivisionView!;
        proposed.TotalDamage.Should().Be(multiPoint ? 4 : 1);
        proposed.Targets.Select(t => (t.TargetId, t.SuggestedAmount)).Should().Equal(multiPoint
            ? [(knight.InstanceId, (int?)4), (bears.InstanceId, (int?)0), (table.Bob.Id, (int?)0)]
            : [(knight.InstanceId, (int?)1), (table.Bob.Id, (int?)0)]);
        var count = facade.Log.Count;
        for (var i = 0; i < 12; i++)
        {
            await Refuse(facade, review, multiPoint ? "step" : "lethal",
                multiPoint ? [(0, 2), (1, 2)] : [(1, 1)]);
            CheckUndamaged(facade, prompts);
        }
        facade.Log.Count.Should().Be(count);
        prompts.Reader.TryRead(out _).Should().BeFalse();
        await Submit(facade, review, multiPoint ? Division(review, (0, 3), (1, 1)) : Division(review, (0, 1)));
        // A multi-blocker still has its own choice if the step has not reached damage yet.
        while (prompts.Damage.Count == 0)
        {
            var remaining = await prompts.Until(p => p.DamageDivisionView?.Combat == true);
            await Submit(facade, remaining, Division(remaining,
                remaining.DamageDivisionView!.Targets.Select((t, i) => (i, t.SuggestedAmount!.Value)).ToArray()));
        }
        prompts.Damage.Where(e => e.SourceCard == trampler).Select(e => (e.TargetCard!.Name, e.Amount))
            .Should().Equal(multiPoint ? [(knight.Name, 3), (bears.Name, 1)] : [(knight.Name, 1)]);
    }

    [Fact]
    public async Task ArcLightning_TheOtherDivisionRouteAlsoAcceptsAnEditedCorrection()
    {
        // CR 601.2d. Both division routes reach the same channel limit.
        var table = LiveTable.Create(new Seat(Hand: ["Arc Lightning"], Battlefield: ["Mountain", "Mountain", "Mountain"]),
            new Seat());
        using var facade = table.Facade;
        var spell = table.In(table.Alice, ZoneType.Hand, "Arc Lightning");
        table.TargetAnswer = _ => new ChooseTargetsCommand([table.Alice.Id, table.Bob.Id]);
        var divisions = new List<PromptDto>();
        table.DivisionAnswer = p =>
        {
            divisions.Add(p);
            return divisions.Count <= 9 ? Division(p, (0, 0), (1, 3)) : Division(p, (0, 1), (1, 2));
        };
        var cast = false;
        await table.RunAsync(_ =>
        {
            if (cast || !table.IsMain) return null;
            cast = true;
            return LiveTable.Cast(spell);
        });

        table.Problems.Should().BeEmpty();
        divisions.Should().HaveCount(10);
        var review = divisions.Last();
        review.Notice.Should().Contain("at least 1");
        review.DamageDivisionView!.Targets.Select(t => (t.TargetId, t.SuggestedAmount))
            .Should().Equal((table.Alice.Id, (int?)2), (table.Bob.Id, (int?)1));
        table.Alice.LifeTotal.Should().Be(19);
        table.Bob.LifeTotal.Should().Be(18);
    }

    private static GameFacade TwoBlockers() =>
        LiveTable.Create(new Seat(Battlefield: ["Gurmag Angler"]),
            new Seat(Battlefield: ["Grizzly Bears", "Grizzly Bears"])).Facade;

    private static async Task<PromptDto> ReachPromptLimit(GameFacade facade, CombatPrompts prompts)
    {
        await prompts.Start((f, p) =>
        {
            if (!p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)))
                return SnapshotReplayTests.NextCommand(f, p);

            var attacker = f.Alice.Zones.Battlefield.GetCards().Single();
            return new DeclareBlockersCommand(f.Bob.Zones.Battlefield.GetCards()
                .Select(b => new BlockerDeclarationDto(b.InstanceId, attacker.InstanceId)).ToArray());
        });

        var prompt = await prompts.Until(p => p.DamageDivisionView is not null);
        for (var i = 0; i < 9; i++)
        {
            CheckUndamaged(facade, prompts);
            await Submit(facade, prompt, Division(prompt, (0, 2), (1, 4)));
            prompt = await prompts.Until(_ => true);
        }
        return prompt;
    }

    private static void CheckReview(PromptDto prompt, GameFacade facade)
    {
        prompt.PlayerId.Should().Be(facade.Alice.Id);
        prompt.Notice.Should().Contain("total");
        var view = prompt.DamageDivisionView!;
        view.TotalDamage.Should().Be(5);
        view.Targets.Select(t => t.TargetId).Should().BeEquivalentTo(
            facade.Bob.Zones.Battlefield.GetCards().Select(b => b.InstanceId));
        view.Targets.Select(t => t.SuggestedAmount).Should().Equal(2, 3);
    }

    private static void CheckUndamaged(GameFacade facade, CombatPrompts prompts)
    {
        prompts.Damage.Should().BeEmpty();
        facade.Seats.Select(p => p.LifeTotal).Should().Equal(20, 20);
        facade.Seats.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Should().OnlyContain(p => p.MarkedDamage == 0);
    }

    private static ChooseDamageDivisionCommand Division(PromptDto prompt, params (int Slot, int Amount)[] amounts) =>
        new(amounts.Select(a => new DamageDivisionAllocationDto(prompt.DamageDivisionView!.Targets[a.Slot].TargetId, a.Amount)).ToArray());

    private static async Task Refuse(GameFacade facade, PromptDto prompt, string reason, params (int, int)[] amounts)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(facade, prompt, Division(prompt, amounts)));
        error.Message.Should().ContainEquivalentOf(reason);
    }

    private static Task Submit(GameFacade facade, PromptDto prompt, GameCommand command) =>
        facade.SubmitAsync(command with { PlayerId = prompt.PlayerId }).WaitAsync(HangGuard.Bound);

    private sealed class CombatPrompts : IDisposable
    {
        private readonly GameFacade _facade;
        private readonly IDisposable _subscribe;
        private readonly Channel<PromptDto> _prompts = Channel.CreateUnbounded<PromptDto>();
        public ChannelReader<PromptDto> Reader => _prompts.Reader;
        public List<CombatDamageDealtEvent> Damage { get; } = [];

        public CombatPrompts(GameFacade facade)
        {
            _facade = facade;
            _subscribe = facade.SubscribePrompts(p => _prompts.Writer.TryWrite(p));
            facade.EventBus.Subscribe<CombatDamageDealtEvent>(Damage.Add);
        }

        public async Task Start(Func<GameFacade, PromptDto, GameCommand> answer)
        {
            await _facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(Seed));
            while (await Reader.WaitToReadAsync().AsTask().WaitAsync(HangGuard.Bound)
                && Reader.TryPeek(out var prompt) && prompt.DamageDivisionView is null)
            {
                var next = await Until(_ => true);
                await Submit(_facade, next, answer(_facade, next));
            }
        }

        public async Task<PromptDto> Until(Func<PromptDto, bool> matches)
        {
            while (true)
            {
                var prompt = await Reader.ReadAsync().AsTask().WaitAsync(HangGuard.Bound);
                if (matches(prompt)) return prompt;
            }
        }

        public void Dispose() => _subscribe.Dispose();
    }
}
