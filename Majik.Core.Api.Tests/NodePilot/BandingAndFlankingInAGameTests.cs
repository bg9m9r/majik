using FluentAssertions;
using Majik.Core.Api.BotReplay;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Definitions;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

[Trait("Category", "DeckCardBehaviour")]
[Trait("NotAGuard", "Plays banding and flanking in real combat.")]
public sealed class BandingAndFlankingInAGameTests
{
    private static void Grant(Permanent creature, string keyword)
    {
        using var scope = creature.Controller!.Game!.EnterScope();
        EffectDef.GrantKeywords.GrantTo(creature, keyword);
    }

    [Fact]
    public async Task Flanking_TriggersForEachInstanceAndEachBlockerWithoutFlanking_CR702_25()
    {
        using var game = CombatKeywordLinesInAGameTests.NewGame();
        var attacker = CombatKeywordLinesInAGameTests.Other(game, game.Alice, "Craw Wurm");
        var first = CombatKeywordLinesInAGameTests.Other(game, game.Bob, "Hill Giant");
        var second = CombatKeywordLinesInAGameTests.Other(game, game.Bob, "Grizzly Bears");
        var immune = CombatKeywordLinesInAGameTests.Other(game, game.Bob, "Gray Ogre");
        Grant(attacker, "flanking");
        Grant(attacker, "flanking");
        Grant(immune, "flanking");

        var fought = await CombatKeywordLinesInAGameTests.Fight(game, game.Alice, [attacker],
            (first, attacker), (second, attacker), (immune, attacker));

        fought.DealtBy(first, attacker).Should().Be(1);
        fought.DealtBy(second, attacker).Should().Be(0);
        fought.DealtBy(immune, attacker).Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlockingWithBanding_DefendingSeatAssignsAnAttackersDamage_CR702_22j(bool fourSeats)
    {
        var attacking = new Seat(Battlefield: ["Craw Wurm"]);
        var defending = new Seat(Battlefield: ["Hill Giant", "Grizzly Bears"]);
        var table = fourSeats
            ? LiveTable.Create(attacking, defending, new Seat(), new Seat())
            : LiveTable.Create(attacking, defending);
        var attacker = table.In(table.Alice, ZoneType.Battlefield, "Craw Wurm");
        var defender = table.Bob;
        var first = (Permanent)table.In(defender, ZoneType.Battlefield, "Hill Giant");
        var second = table.In(defender, ZoneType.Battlefield, "Grizzly Bears");
        Grant(first, "banding");
        table.Attack.Add(attacker.InstanceId);
        table.Blocks.Add((first.InstanceId, attacker.InstanceId));
        table.Blocks.Add((second.InstanceId, attacker.InstanceId));

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.CombatDivisions.Should().ContainSingle().Which.PlayerId.Should().Be(defender.Id);
    }

    // The CR 702.22h example: a blocker may block the flying creature and
    // thereby block the swampwalker even though the defender has a Swamp.
    [Fact]
    public async Task DeclaredBand_BlockedThroughTheFlyingMember_CR702_22h()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Storm Crow", "Grizzly Bears"]),
            new Seat(Battlefield: ["Giant Spider", "Swamp"]));
        var flyer = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Storm Crow");
        var walker = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var blocker = table.In(table.Bob, ZoneType.Battlefield, "Giant Spider");
        Grant(flyer, "banding");
        Grant(walker, "swampwalk");
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(flyer.InstanceId, table.Bob.Id) { Band = 1 },
            new(walker.InstanceId, table.Bob.Id) { Band = 1 },
        ]) : null;
        table.Blocks.Add((blocker.InstanceId, flyer.InstanceId));
        table.Facade.EventBus.Subscribe<AttackersDeclaredEvent>(e =>
        {
            e.Combat.BandmatesOf(flyer).Should().Equal(walker);
            var copy = SandboxGame.From(table.Facade.Seats, new GameRandom(5),
                _ => new Majik.Core.Players.Agents.DeterministicBotAgent());
            var copyOfFlyer = copy.State.PlayerFor(table.Alice).Zones.Battlefield.GetCards()
                .OfType<Permanent>().Single(p => p.InstanceId == flyer.InstanceId);
            var copyCombat = CombatStatus.Of(copyOfFlyer)!;
            copyCombat.BandmatesOf(copyOfFlyer).Select(a => a.InstanceId).Should().Equal(walker.InstanceId);
        });

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(20);
        var choice = table.CombatDivisions.Should().ContainSingle().Which;
        choice.PlayerId.Should().Be(table.Alice.Id);
        choice.DamageDivisionView!.Targets.Select(t => t.TargetId)
            .Should().BeEquivalentTo(new[] { flyer.InstanceId, walker.InstanceId });
        CombatStatus.Of(flyer).Should().BeNull("the combat ended");
    }

    [Fact]
    public async Task Flanking_AlsoTriggersOnABlockerPutOntoTheBattlefield_CR509_3d()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Craw Wurm"]),
            new Seat(Battlefield: ["Brimaz, King of Oreskos"]));
        var wurm = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Craw Wurm");
        var brimaz = table.In(table.Bob, ZoneType.Battlefield, "Brimaz, King of Oreskos");
        Grant(wurm, "flanking");
        table.Attack.Add(wurm.InstanceId);
        table.Blocks.Add((brimaz.InstanceId, wurm.InstanceId));

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        wurm.Zone.Should().Be(ZoneType.Battlefield);
        table.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Should().NotContain(c => c.IsToken);
    }

    [Fact]
    public async Task ADeclaredBandPersistsAfterBandingIsLost_ButNoLongerAssignsIncomingDamage()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Hill Giant"]),
            new Seat(Battlefield: ["Craw Wurm"]));
        var leader = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var follower = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var blocker = table.In(table.Bob, ZoneType.Battlefield, "Craw Wurm");
        Grant(leader, "banding");
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(leader.InstanceId, table.Bob.Id) { Band = 1 },
            new(follower.InstanceId, table.Bob.Id) { Band = 1 },
        ]) : null;
        table.Blocks.Add((blocker.InstanceId, leader.InstanceId));
        table.Facade.EventBus.Subscribe<AttackersDeclaredEvent>(_ =>
            leader.ActiveEffects!.Register(AbilityEffects.RemoveUntilEndOfTurn(leader, "banding")));

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(20);
        table.CombatDivisions.Should().ContainSingle().Which.PlayerId.Should().Be(table.Bob.Id);
    }

    [Fact]
    public async Task BandingDefender_AssignsDoubleStrikeAndDeathtouchTrampleInBothSteps()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Craw Wurm"]),
            new Seat(Battlefield: ["Memnite", "Darksteel Myr"]));
        var wurm = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Craw Wurm");
        var myr = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Darksteel Myr");
        foreach (var keyword in new[] { "double strike", "deathtouch", "trample" })
            Grant(wurm, keyword);
        Grant(myr, "banding");
        table.Attack.Add(wurm.InstanceId);
        table.Blocks.Add((myr.InstanceId, wurm.InstanceId));
        table.Blocks.Add((table.In(table.Bob, ZoneType.Battlefield, "Memnite").InstanceId, wurm.InstanceId));
        var asked = new List<PromptDto>();
        table.DivisionAnswer = p =>
        {
            if (p.DamageDivisionView is not { Combat: true } view) return null;
            asked.Add(p);
            return new ChooseDamageDivisionCommand(view.Targets.Select(t =>
                new DamageDivisionAllocationDto(t.TargetId, t.TargetId == myr.InstanceId ? view.TotalDamage : 0)).ToArray());
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        asked.Should().HaveCount(2).And.OnlyContain(p => p.PlayerId == table.Bob.Id);
        table.Bob.LifeTotal.Should().Be(20);
        myr.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BandsWithOther_UsesThePrintedQualityForFormationAndDamage(bool losesBanding)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Grizzly Bears", "Grizzly Bears"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var attackers = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Where(c => c.Name == "Grizzly Bears").ToArray();
        var blocker = table.In(table.Bob, ZoneType.Battlefield, "Hill Giant");
        Grant(attackers[0], "Bands with other creatures named Grizzly Bears");
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand(
            attackers.Select(a => new AttackerDeclarationDto(a.InstanceId, table.Bob.Id) { Band = 5 }).ToList()) : null;
        table.Blocks.Add((blocker.InstanceId, attackers[1].InstanceId));
        if (losesBanding)
        {
            // CR 702.22b — losing ordinary banding also removes "bands with other".
            table.Facade.EventBus.Subscribe<AttackersDeclaredEvent>(_ =>
                attackers[0].ActiveEffects!.Register(AbilityEffects.RemoveUntilEndOfTurn(attackers[0], "banding")));
        }

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(20);
        var assigner = losesBanding ? table.Bob : table.Alice;
        table.CombatDivisions.Should().ContainSingle().Which.PlayerId.Should().Be(assigner.Id);
    }

    [Fact]
    public async Task AnEffectWithoutABlocker_MakesTheWholeBandBlocked_CR702_22i()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Hill Giant", "Grizzly Bears"]), new Seat());
        var a = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var b = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        Grant(a, "Banding");
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(a.InstanceId, table.Bob.Id) { Band = 2 },
            new(b.InstanceId, table.Bob.Id) { Band = 2 },
        ]) : null;
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(e => e.Combat.MakeBlocked(a));

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ARecordedBandAttackingASiege_ReplaysTheBandAndItsProtector()
    {
        var script = new List<BotDecisionRecord>();
        async Task<(Guid? Defender, int? Band, int Blocked)> Play(bool recording)
        {
            using var ids = DeterministicIdScope.Push(new DeterministicIdSource(5450));
            using var game = new TestGame(alice: new(Deck: ["Wastes"]), carol: new(), dave: new());
            var a = (Permanent)game.Place(game.Alice, "Hill Giant");
            var b = (Permanent)game.Place(game.Alice, "Grizzly Bears");
            var blocker = (Permanent)game.Place(game.Carol, "Darksteel Myr");
            Grant(a, "banding");
            game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
            var siege = (Battle)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
            game.Script(game.Alice).QueueAttackers(new CombatPlan([
                new(a, siege) { Band = 8 }, new(b, siege) { Band = 8 },
            ]));
            game.Script(game.Carol).QueueBlockers(new BlockPlan([new(blocker, b)]));
            game.SetAgent(game.Alice, recording
                ? new RecordingPlayerAgent(game.Script(game.Alice), record =>
                {
                    script.Add(record);
                    return Task.CompletedTask;
                })
                : new ScriptedPlayerAgent(script));

            (Guid? Defender, int? Band, int Blocked) observed = default;
            game.Services.EventBus.Subscribe<BlockersDeclaredEvent>(e => observed = (
                e.Combat.DefendingPlayerOf(a)?.Id,
                e.Combat.AttackOf(a)?.Band,
                e.Combat.AttackersBlockedBy(blocker).Count));
            await game.RunTurnAsync(game.Alice);
            observed.Defender.Should().Be(game.Carol.Id);
            return observed;
        }

        var original = await Play(recording: true);
        original.Band.Should().Be(8);
        original.Blocked.Should().Be(2);
        (await Play(recording: false)).Should().Be(original);
    }
}
