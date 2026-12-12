using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class StaticCantConcessionMainReproduction
{
    [Fact(Skip = "Blocked by Majik-Gaming/majik#5009 (concession refreshes pending declarations)")]
    public async Task ConcedingAuraOwnerRefreshesSurvivingDefendersBlockPrompt()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Merfolk Looter", "Hill Giant"]),
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Battlefield: ["Steel of the Godhead"]));
        var aura = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Steel of the Godhead");
        var looter = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Merfolk Looter");
        var giant = table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        var bear = table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        aura.AttachTo(looter);
        table.Attack.Add(looter.InstanceId);
        table.Attack.Add(giant.InstanceId);
        var order = new List<string>();
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(_ => order.Add("blocks"));
        table.Facade.EventBus.Subscribe<PlayerLostEvent>(_ => order.Add("loss"));
        Task? concession = null;
        table.Observe = prompt =>
        {
            if (prompt.PlayerId == table.Bob.Id && prompt.BlockOptions is not null && concession is null)
                concession = table.Facade.ConcedeAsync(table.Carol.Id);
        };

        await table.RunAsync(_ => null);

        table.Problems.Should().BeEmpty();
        concession.Should().NotBeNull();
        await concession!.WaitAsync(HangGuard.Bound);
        var options = table.Prompts.Where(p => p.PlayerId == table.Bob.Id && p.BlockOptions is not null).ToArray();
        options.First().BlockOptions!.Single(o => o.BlockerId == bear.InstanceId).AttackerIds.Should().Equal(giant.InstanceId);
        options.Last().BlockOptions!.Single(o => o.BlockerId == bear.InstanceId).AttackerIds.Should()
            .Contain(looter.InstanceId, $"Carol's loss must free the Looter before blocks commit; observed {string.Join(", ", order)}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AScopedAuraDoesNotReassignWhenASeatLeaves(bool bearerLeaves)
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Hill Giant"]),
            new Seat(Battlefield: ["Grizzly Bears", "Runeclaw Bear"]),
            new Seat(), new Seat());
        using var facade = table.Facade;
        var aura = PacifismFactory.Create(table.Carol);
        var effects = facade.Game.Services.Effects;
        var context = new CardBuildContext(table.Carol, null, facade.Game.Services);
        context.ContinuousEffectWhileOnBattlefield(aura, CombatRestriction.CannotAttack, Selector.AttachedTo);
        context.ContinuousEffectWhileOnBattlefield(aura, CombatRestriction.CannotBlock, Selector.AttachedTo);
        table.PlaceBuilt(table.Carol, aura);
        var bearer = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var free = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Runeclaw Bear");
        var attacker = table.In(table.Alice, ZoneType.Battlefield, "Hill Giant");
        aura.AttachTo(bearer);
        table.Attack.Add(attacker.InstanceId);
        var leaver = bearerLeaves ? table.Bob : facade.Seats[3];
        Task? concession = null;
        table.Observe = prompt =>
        {
            if (prompt.PlayerId != table.Bob.Id || prompt.BlockOptions is null || concession is not null) return;
            prompt.EligibleBlockerIds.Should().Contain(free.InstanceId).And.NotContain(bearer.InstanceId);
            prompt.BlockOptions.Single(o => o.BlockerId == free.InstanceId).AttackerIds.Should().Contain(attacker.InstanceId);
            concession = facade.ConcedeAsync(leaver.Id);
        };
        table.CancelPrompt = p => bearerLeaves && p.PlayerId == leaver.Id && p.BlockOptions is not null;

        await table.RunAsync(_ => null, maxTurns: 2);

        table.Problems.Should().BeEmpty();
        concession.Should().NotBeNull();
        await concession!.WaitAsync(HangGuard.Bound);
        leaver.HasLost.Should().BeTrue();
        if (bearerLeaves)
        {
            aura.Zone.Should().Be(ZoneType.Graveyard, "CR 704.5m applies once the bearer leaves (CR 800.4a)");
            aura.ActiveBattlefieldRegistrations.Should().Be(0);
        }
        else
        {
            aura.AttachedTo.Should().BeSameAs(bearer);
            effects.HasRestriction(bearer, CombatRestriction.CannotAttack).Should().BeTrue();
            var attacks = table.Prompts.Single(p => p.PlayerId == table.Bob.Id && p.AttackOptions is not null);
            attacks.AttackOptions!.Select(o => o.AttackerId).Should().Contain(free.InstanceId).And.NotContain(bearer.InstanceId);
        }
    }
}
