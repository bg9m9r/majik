using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>
/// CR 120.2 — the source of a spell's damage is the spell, so the damage event
/// names the spell's card, not its controller (Lava Dart used to report the
/// caster's player id as the source).
/// </summary>
public class DamageSourceTests
{
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private ZoneService _zones => _game.Services.Zones;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private GameContext Ctx => _game.Context(_alice);

    [Theory]
    [InlineData("Lava Dart", "{R}")]
    [InlineData("Lightning Bolt", "{R}")]
    [InlineData("Shock", "{R}")]
    public async Task ASpellsDamage_HasTheSpellsCardAsItsSource(string name, string cost)
    {
        var card = new Instant(name, cost);
        _game.Place(_alice, card, ZoneType.Hand);
        card.SetController(_alice);
        var def = OracleSpellBinder.Bind(new EmbeddedCardRepository().GetByName(name)!, _alice, raw => raw,
            null, _stack, null, null, _bus, _zones)!;
        var dealt = new List<DamageDealtEvent>();
        _bus.Subscribe<DamageDealtEvent>(dealt.Add);

        await new SpellCastFlow(_stack, _zones, _bus).CastAsync(_alice, card, def, new TargetsBob(_bob), Ctx);
        _game.Services.Resolver.ResolveTop(_stack);

        var e = dealt.Should().ContainSingle().Subject;
        e.SourceCard.Should().BeSameAs(card);
        e.SourcePlayer.Should().BeNull();
        e.SourceInstanceId.Should().Be(card.InstanceId);
        e.TargetPlayer.Should().BeSameAs(_bob);
    }

    private sealed class TargetsBob(Player bob) : DelegatingAgent
    {
        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<object>>(new object[] { bob });

        public override Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
            => Task.FromResult(PaymentAnswer.Proposed);
    }
}