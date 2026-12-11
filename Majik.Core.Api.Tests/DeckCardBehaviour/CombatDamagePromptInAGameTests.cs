using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Definitions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class CombatDamagePromptInAGameTests
{
    [Fact]
    public async Task ReopenedTrampleOverPlaneswalkersExplainsTheLoyaltyShortfall()
    {
        const string thrasta = "Thrasta, Tempest's Roar";
        const string liliana = "Liliana of the Veil";
        var table = LiveTable.Create(new Seat(Battlefield: [thrasta, "Hill Giant"]),
            new Seat(Battlefield: [liliana, "Memnite"]));
        var trampler = table.In(table.Alice, ZoneType.Battlefield, thrasta);
        var giant = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var walker = table.In(table.Bob, ZoneType.Battlefield, liliana);
        var memnite = table.In(table.Bob, ZoneType.Battlefield, "Memnite");
        EffectDef.GrantKeywords.GrantTo(giant, "Trample");
        table.AttackAnswer = _ => new DeclareAttackersCommand([
            new(trampler.InstanceId, walker.InstanceId), new(giant.InstanceId, walker.InstanceId),
        ]);
        table.Blocks.Add((memnite.InstanceId, giant.InstanceId));
        var prompts = new List<PromptDto>();
        table.DivisionAnswer = p =>
        {
            if (p.DamageDivisionView is not { Combat: true } view) return null;
            var toWalker = 0;
            if (view.SourceCardName == thrasta)
            {
                prompts.Add(p);
                toWalker = prompts.Count == 1 ? 1 : 3;
            }
            return new ChooseDamageDivisionCommand(view.Targets.Select(t => new DamageDivisionAllocationDto(t.TargetId,
                t.TargetId == walker.InstanceId ? toWalker : view.TotalDamage - toWalker)).ToArray());
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        prompts.Should().HaveCount(2);
        prompts[1].Label.Should().Contain("loyalty");
        table.Bob.LifeTotal.Should().Be(16);
    }

    [Fact]
    public async Task TrampleCountsDamageToAnAttackedPlaneswalkerBlockingADifferentAttacker()
    {
        const string thrasta = "Thrasta, Tempest's Roar";
        const string liliana = "Liliana of the Veil";
        var table = LiveTable.Create(new Seat(Battlefield: [thrasta, "Hill Giant"]), new Seat(Battlefield: [liliana]));
        var trampler = table.In(table.Alice, ZoneType.Battlefield, thrasta);
        var giant = table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var walker = (Permanent)table.In(table.Bob, ZoneType.Battlefield, liliana);
        var effects = table.Facade.Game.Services.Effects;
        effects.Register(TypeEffects.AddType(walker, CardType.Creature));
        effects.Register(PtEffects.AnimatedBasePt(walker, 2, 4, untilEndOfTurn: false));

        // The Giant attacks Bob. Its one blocker is the planeswalker Thrasta attacks.
        table.AttackAnswer = _ => new DeclareAttackersCommand([
            new(trampler.InstanceId, walker.InstanceId), new(giant.InstanceId, table.Bob.Id),
        ]);
        table.Blocks.Add((walker.InstanceId, giant.InstanceId));

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        var rows = table.CombatDivisions.Should().ContainSingle().Which.DamageDivisionView!.Targets;
        rows.Single(r => r.TargetId == walker.InstanceId).MinimumAmount.Should().Be(0);
        rows.Single(r => r.TargetId == table.Bob.Id).SuggestedAmount.Should().Be(7);
        table.Bob.LifeTotal.Should().Be(13);
    }

    [Fact]
    public async Task TrampleOverPlaneswalkers_UsesTheOnlyLegalDivisionWithoutPrompting()
    {
        const string thrasta = "Thrasta, Tempest's Roar";
        const string liliana = "Liliana of the Veil";
        var table = LiveTable.Create(new Seat(Battlefield: [thrasta]), new Seat(Battlefield: [liliana]));
        var trampler = table.In(table.Alice, ZoneType.Battlefield, thrasta);
        var walker = (Planeswalker)table.In(table.Bob, ZoneType.Battlefield, liliana);
        walker.AddLoyalty(4);
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(trampler.InstanceId, walker.InstanceId),
        ]) : null;

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.CombatDivisions.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(20);
        walker.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, false, 4)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 0)]
    public async Task TrampleOverPlaneswalkers_DividesDamageAcrossTheStep(bool blocked, bool removed, int toWalker)
    {
        const string thrasta = "Thrasta, Tempest's Roar";
        const string liliana = "Liliana of the Veil";
        var table = LiveTable.Create(new Seat(Battlefield: ["Hill Giant", thrasta]), new Seat(),
            new Seat(Battlefield: blocked ? [liliana, "Darksteel Sentinel"] : [liliana]));
        var giant = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        EffectDef.GrantKeywords.GrantTo(giant, "Trample");
        var trampler = (Permanent)table.In(table.Alice, ZoneType.Battlefield, thrasta);
        var walker = (Permanent)table.In(table.Carol, ZoneType.Battlefield, liliana);
        var blocker = blocked ? (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Darksteel Sentinel") : null;
        EffectDef.GrantKeywords.GrantTo(trampler, "Deathtouch");
        if (blocker is not null)
        {
            if (!removed) blocker.MarkDamage(3);
            table.Blocks.Add((blocker.InstanceId, trampler.InstanceId));
        }
        table.AttackAnswer = p => p.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(trampler.InstanceId, walker.InstanceId), new(giant.InstanceId, walker.InstanceId),
        ]) : null;
        if (removed)
            table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(e => e.Combat.RemoveFromCombat(walker));

        var toBlocker = removed ? 1 : 0;
        var toPlayer = 7 - toWalker - toBlocker;
        var walkerDamage = 0;
        table.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
        {
            if (ReferenceEquals(e.TargetCard, walker)) walkerDamage += e.Amount;
        });
        var prompts = new List<PromptDto>();
        table.DivisionAnswer = p =>
        {
            if (p.DamageDivisionView is not { Combat: true } view) return null;
            prompts.Add(p);
            return new ChooseDamageDivisionCommand(view.Targets.Select(t => new DamageDivisionAllocationDto(t.TargetId,
                t.TargetId == walker.InstanceId ? toWalker : t.TargetId == blocker?.InstanceId ? toBlocker : toPlayer)).ToArray());
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        var prompt = prompts.Should().ContainSingle().Which;
        prompt.PlayerId.Should().Be(table.Alice.Id);
        var targets = prompt.DamageDivisionView!.Targets;
        targets.Should().Contain(t => t.TargetId == table.Carol.Id && t.SuggestedAmount == 7 - toBlocker);
        targets.Any(t => t.TargetId == walker.InstanceId).Should().Be(!removed);
        if (blocker is not null)
            targets.Single(t => t.TargetId == blocker.InstanceId).MinimumAmount.Should().Be(toBlocker);
        walkerDamage.Should().Be(removed ? 0 : 3 + toWalker);
        table.Carol.LifeTotal.Should().Be(20 - toPlayer);
        table.Bob.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FlankingTrample_OffersZeroMinimumForBothLegalDivisions(int toBlocker)
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Memnite"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var attacker = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Memnite");
        var blocker = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        EffectDef.GrantKeywords.GrantTo(attacker, "Flanking");
        EffectDef.GrantKeywords.GrantTo(attacker, "Trample");
        EffectDef.GrantKeywords.GrantTo(blocker, "Indestructible");
        blocker.MarkDamage(1);
        table.Attack.Add(attacker.InstanceId);
        table.Blocks.Add((blocker.InstanceId, attacker.InstanceId));
        var prompts = new List<PromptDto>();
        table.DivisionAnswer = p =>
        {
            if (p.DamageDivisionView is not { Combat: true } view) return null;
            prompts.Add(p);
            return new ChooseDamageDivisionCommand(view.Targets.Select(t => new DamageDivisionAllocationDto(t.TargetId,
                t.TargetId == blocker.InstanceId ? toBlocker : 1 - toBlocker)).ToArray());
        };

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(19 + toBlocker);
        var targets = prompts.Should().ContainSingle().Which.DamageDivisionView!.Targets;
        targets.Should().OnlyContain(t => t.MinimumAmount == 0);
        targets.Select(t => t.SuggestedAmount).Should().Equal(0, 1);
    }
}
