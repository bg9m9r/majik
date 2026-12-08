using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4710 — a choice made as a permanent enters (CR 614.1c, 614.12) or the
/// order of two replacements (CR 616.1) is asked on the awaited move, through
/// the player's normal prompt, in a real game. The move that cannot ask (the
/// synchronous one) takes the "if you don't" branch and reports the skip.
/// </summary>
public class AwaitedEntryChoicesInAGameTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;

    private async Task<Permanent> PlayLandAsync(string name)
    {
        var land = _game.Place(Alice, name, ZoneType.Hand);
        (await _game.ActAsync(Alice, new PriorityAction.PlayLand(land))).Should().BeTrue("the land play is legal");
        land.Zone.Should().Be(ZoneType.Battlefield);
        return (Permanent)land;
    }

    // CR 614.1c — "As this land enters, you may pay 2 life. If you don't, it
    // enters tapped."
    [Theory]
    [InlineData(true, false, 18)]
    [InlineData(false, true, 20)]
    public async Task ShockLand_PayTwoLife_IsAskedWhenPlayed(bool pay, bool tapped, int life)
    {
        _game.Script(Alice).QueueYesNo(pay);

        var foundry = await PlayLandAsync("Sacred Foundry");

        foundry.IsTapped.Should().Be(tapped);
        Alice.LifeTotal.Should().Be(life);
    }

    // The reveal lands (CR 614.1c, 701.20): an awaited yes/no, nothing blocks.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Snarl_RevealIsAskedWhenPlayed(bool reveal, bool tapped)
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        _game.Script(Alice).QueueYesNo(reveal);

        var snarl = await PlayLandAsync("Frostboil Snarl");

        snarl.IsTapped.Should().Be(tapped);
        Alice.Zones.Hand.GetCards().Should().ContainSingle(c => c.Name == "Island", "revealing leaves the card in hand");
    }

    // An MDFC's land face (CR 712.3): "As this land enters, you may pay 3
    // life. If you don't, it enters tapped." (CR 614.1c), asked when played.
    [Theory]
    [InlineData(true, false, 17)]
    [InlineData(false, true, 20)]
    public async Task MdfcLandFace_PayThreeLife_IsAskedWhenPlayed(bool pay, bool tapped, int life)
    {
        var mdfc = _game.Place(Alice, "Shatterskull Smashing", ZoneType.Hand);
        _game.Script(Alice).QueueYesNo(pay);

        (await _game.ActAsync(Alice, new PriorityAction.CastSpell(mdfc, Array.Empty<object>(), MdfcBackFace: true)))
            .Should().BeTrue("the land face is played");

        var land = Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == "Shatterskull, the Hammer Pass");
        land.IsTapped.Should().Be(tapped);
        Alice.LifeTotal.Should().Be(life);
    }

    // The synchronous move cannot ask: the land takes "if you don't, it enters
    // tapped", nothing is revealed or paid, and the skipped choice is reported
    // (#4142). Nothing was queued, so an ask would have failed the test.
    [Fact]
    public void Snarl_OnTheSynchronousMove_EntersTapped_AndTheSkipIsReported()
    {
        _game.Place(Alice, "Island", ZoneType.Hand);
        var skipped = new List<string>();
        _game.Services.Zones.ChoiceReplacementSkipped += (card, _) => skipped.Add(card.Name);

        var snarl = (Permanent)_game.Enter(Alice, "Frostboil Snarl");

        snarl.IsTapped.Should().BeTrue();
        skipped.Should().Equal("Frostboil Snarl");
    }

    // A check land asks nothing (CR 614.1c, no choice): it reads the board.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CheckLand_EntersTappedUnlessItsConditionHolds(bool mountain, bool tapped)
    {
        if (mountain) _game.Place(Alice, "Mountain");

        var summit = await PlayLandAsync("Dragonskull Summit");

        summit.IsTapped.Should().Be(tapped);
    }

    // CR 614.12, 201.3 — "As this artifact enters, choose a card name": asked
    // as the cast Needle resolves, through the normal prompt.
    [Fact]
    public async Task PithingNeedle_CardNameIsAskedAsItResolves()
    {
        var needle = _game.Place(Alice, "Pithing Needle", ZoneType.Hand);
        _game.AddMana(Alice, "1");
        _game.Script(Alice).QueueCardName("Walking Ballista");

        (await _game.CastAsync(Alice, needle)).Should().BeTrue();
        await _game.ResolveAsync();

        needle.Zone.Should().Be(ZoneType.Battlefield);
        ActivatedAbilityRestrictions.IsNameRestricted("Walking Ballista").Should().BeTrue();
    }

    // CR 616.1 — Grumgully gives the entering Bears a +1/+1 counter; Hardened
    // Scales adds one and Branching Evolution doubles. Alice, who controls the
    // Bears, chooses the order: (1 + 1) * 2 = 4, or 1 * 2 + 1 = 3.
    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 3)]
    public async Task EntryCounters_TheControllerOrdersTwoReplacements(int answer, int counters)
    {
        _game.Place(Alice, "Grumgully, the Generous");
        _game.Place(Alice, "Hardened Scales");
        _game.Place(Alice, "Branching Evolution");
        var agent = new OrderAgent(answer);
        _game.SetAgent(Alice, agent);

        var bears = (Permanent)await _game.EnterAsync(Alice, "Grizzly Bears");

        agent.Asked.Should().ContainSingle().Which.Should().HaveCount(2);
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(counters);
    }

    /// <summary>Answers the replacement order with a fixed index and records
    /// what it was shown; every other question takes the default.</summary>
    private sealed class OrderAgent(int answer) : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        public List<IReadOnlyList<string>> Asked { get; } = new();

        public Task<int> ChooseReplacementOrderAsync(GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default)
        {
            Asked.Add(orders);
            return Task.FromResult(answer);
        }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => Task.FromResult<PriorityAction>(PriorityAction.Pass);
        public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
            => Task.FromResult(MulliganDecision.Keep);
        public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ICard>>(Array.Empty<ICard>());
        public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ITriggeredAbility>>(mine.ToList());
        public Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
            => Task.FromResult(PaymentAnswer.Proposed);
        public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
            => Task.FromResult(CombatPlan.None);
        public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
            => Task.FromResult(BlockPlan.None);
        public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.ScryAction.ScryDecision(ToBottom: peeked.ToList(), TopOrder: Array.Empty<ICard>()));
        public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
            => Task.FromResult(new Majik.Core.Keywords.SurveilAction.SurveilDecision(ToGraveyard: peeked.ToList(), TopOrder: Array.Empty<ICard>()));
    }
}
