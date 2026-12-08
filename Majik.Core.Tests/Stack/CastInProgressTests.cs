using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Stack;

/// <summary>
/// CR 601.2a — a spell being cast is on the stack from the moment its card
/// leaves the hand. The stack exposes it (display only) until the Spell is
/// pushed under the same id, or the cast is rewound (CR 732.1) and it is gone.
/// </summary>
public class CastInProgressTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public CastInProgressTests()
    {
        _flow = new SpellCastFlow(_stack, _game.Services.Zones, _bus);
    }

    private GameContext Ctx => new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private (Instant card, SpellDefinition def) Bolt()
    {
        var card = new Instant("Lightning Bolt", "{R}");
        card.SetOwner(_alice); card.SetController(_alice);
        _game.Place(_alice, card, ZoneType.Hand); 
        var def = OracleSpellBinder.Bind(new EmbeddedCardRepository().GetByName("Lightning Bolt")!, _alice, raw => raw, _stack)!;
        return (card, def);
    }

    [Fact]
    public async Task WhileTargetsAreChosen_TheCastIsInProgress_AndThePushedSpellKeepsItsId()
    {
        var (card, def) = Bolt();
        Majik.Core.Stack.CastInProgress? seen = null;
        // Observe the in-progress entry from inside the cast, at the targets prompt.
        var probe = new ProbingAgent(_bob, () => seen = _stack.BeingCast.SingleOrDefault());

        var spell = await _flow.CastAsync(_alice, card, def, probe, Ctx);

        seen.Should().NotBeNull();
        seen!.Card.Should().BeSameAs(card);
        spell.Id.Should().Be(seen.Id, "the pushed spell keeps the in-progress id");
        _stack.BeingCast.Should().BeEmpty();
        _stack.GetAll().Should().ContainSingle().Which.Should().BeSameAs(spell);
    }

    [Fact]
    public async Task ARewoundCast_LeavesNoInProgressEntry_AndTheCardIsBackInHand()
    {
        var (card, def) = Bolt();
        var agent = new ScriptedAgent();
        agent.QueueTargets(Array.Empty<object>()); // CR 601.2c — no legal choice made: the cast is illegal

        var act = async () => await _flow.CastAsync(_alice, card, def, agent, Ctx);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _stack.BeingCast.Should().BeEmpty();
        _stack.IsEmpty.Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task PeekNextCastId_IsTheIdThePushedSpellGets_AndConsumesNothing()
    {
        // A dispatcher asks for mana before CastAsync (CR 601.2g-h display):
        // the id it names on the prompt must be the spell's stack id.
        var (card, def) = Bolt();
        var peeked = _flow.PeekNextCastId(card);
        _flow.PeekNextCastId(card).Should().Be(peeked);

        var spell = await _flow.CastAsync(_alice, card, def, new ProbingAgent(_bob, () => { }), Ctx);

        spell.Id.Should().Be(peeked);
    }

    /// <summary>Picks <paramref name="target"/>, running <paramref name="probe"/> when targets are requested.</summary>
    private sealed class ProbingAgent(object target, Action probe) : DelegatingAgent
    {
        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
        {
            probe();
            return Task.FromResult<IReadOnlyList<object>>(new[] { target });
        }

        public override Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
            => Task.FromResult(PaymentAnswer.Proposed);
    }
}