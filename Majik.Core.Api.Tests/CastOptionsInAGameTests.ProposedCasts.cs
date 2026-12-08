using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5142 — CR 601.3: a seat that proposes a cast to the engine without going
/// through the offer (a bot, a replay, a scripted agent) is held to the same
/// zone, permission, owner and timing rules, and a refused cast changes
/// nothing. The spells here cost {0}, so only those rules can refuse them.
/// </summary>
public partial class CastOptionsInAGameTests
{
    /// <summary>A seat that proposes one action at the first window that
    /// satisfies <paramref name="when"/>, whatever the engine offers.</summary>
    private sealed class ProposesOnce(Func<GameContext, bool> when, Func<PriorityAction> action, Action made)
        : StubAgent, IPlayerAgent
    {
        private bool _done;

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        {
            if (_done || !when(ctx)) return Task.FromResult(PriorityAction.Pass);
            _done = true;
            made();
            return Task.FromResult(action());
        }

        public Task<MulliganDecision> ChooseMulliganAsync(
            GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default) =>
            Task.FromResult(MulliganDecision.Keep);

        public Task<Payments.PaymentAnswer> ChoosePaymentAsync(
            GameContext ctx, Payments.PaymentRequest request, CancellationToken ct = default) =>
            Task.FromResult(Payments.PaymentAnswer.Proposed);

        public Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<object>>(request.LegalCandidates.Take(request.MinTargets).ToList());

        public Task<CombatPlan> DeclareAttackersAsync(
            GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default) =>
            Task.FromResult(CombatPlan.None);
    }

    private static bool MainWithEmptyStack(GameContext ctx) =>
        ReferenceEquals(ctx.ActivePlayer, ctx.Self) && ctx.CurrentPhase == StepStateType.PreCombatMain
        && ctx.Stack.Count == 0;

    private static PriorityAction Cast(
        ICard card, IAlternativeCost? alternative = null, IReadOnlyList<IAdditionalCost>? additional = null) =>
        new PriorityAction.CastSpell(card, Array.Empty<object>(), AlternativeCost: alternative,
            AdditionalCosts: additional);

    private static ICard In(Player p, ZoneType zone, string name) =>
        p.Zones.GetZone(zone)!.GetCards().Last(c => c.Name == name);

    /// <summary>Plays one turn with Alice proposing a cast of
    /// <paramref name="card"/>. Returns where it was and what had changed by
    /// the next prompt: Bob is asked next either way.</summary>
    private static async Task<(ZoneType From, ZoneType Now, bool OnStack, int LifePaid)> Propose(
        Table t, ICard card, IAlternativeCost? alternative = null,
        Func<GameContext, bool>? when = null, int firstSlot = 0, IReadOnlyList<IAdditionalCost>? additional = null)
    {
        ZoneType? from = null;
        var life = 0;
        (ZoneType, ZoneType, bool, int)? after = null;
        t.Facade.ReplaceAgent(t.Alice.Id, new ProposesOnce(when ?? MainWithEmptyStack, () => Cast(card, alternative, additional),
            () => { from = card.Zone; life = t.Alice.LifeTotal; }));

        await Play(t, firstSlot, maxTurns: 1, (_, _) =>
        {
            if (from is { } was)
            {
                after ??= (was, card.Zone, t.Facade.GetStateFor(t.Bob.Id)!.Stack.Count > 0, life - t.Alice.LifeTotal);
            }
            return null;
        });

        after.Should().NotBeNull("the proposal was made");
        return after!.Value;
    }

    private static async Task AssertCastRefused(
        Table t, ICard card, ZoneType zone, IAlternativeCost? alternative = null,
        Func<GameContext, bool>? when = null, int firstSlot = 0, IReadOnlyList<IAdditionalCost>? additional = null)
    {
        var result = await Propose(t, card, alternative, when, firstSlot, additional);
        result.Should().Be((zone, zone, false, 0), "the cast is refused and changes nothing");
    }

    [Theory]
    [InlineData(false, ZoneType.Graveyard)]
    [InlineData(false, ZoneType.Exile)]
    [InlineData(false, ZoneType.Library)]
    [InlineData(false, ZoneType.Battlefield)]
    [InlineData(true, ZoneType.Hand)]
    [InlineData(true, ZoneType.Graveyard)]
    [InlineData(true, ZoneType.Exile)]
    public async Task AProposedCastFromWhereNothingLetsYouCast_IsRefused(bool bobs, ZoneType zone)
    {
        (string, ZoneType)[] memnite = [("Memnite", zone)];
        var t = Build(bobs ? [] : memnite, [], bobs ? memnite : [], []);
        var card = In(bobs ? t.Bob : t.Alice, zone, "Memnite");

        await AssertCastRefused(t, card, zone);
    }

    public static TheoryData<ZoneType, string> ForgedCosts => new()
    {
        { ZoneType.Graveyard, "flashback" },
        { ZoneType.Graveyard, "escape" },
        { ZoneType.Graveyard, "graveyard" },
        { ZoneType.Graveyard, "life" },
        { ZoneType.Exile, "free" },
        { ZoneType.Exile, "exile" },
        { ZoneType.Exile, "life" },
    };

    [Theory]
    [MemberData(nameof(ForgedCosts))]
    public async Task AnAlternativeCost_IsNoPermissionToCastFromAZone(ZoneType zone, string cost)
    {
        var t = Build([("Memnite", zone), ("Ornithopter", ZoneType.Graveyard)], [], [], []);
        var card = In(t.Alice, zone, "Memnite");
        IAlternativeCost alternative = cost switch
        {
            "flashback" => new FlashbackAlternativeCost(ManaCost.Zero),
            "escape" => new EscapeAlternativeCost(ManaCost.Zero, 1),
            "graveyard" => new GraveyardCastAlternativeCost("forged", ManaCost.Zero),
            "free" => new CastFromExileAlternativeCost("forged", ManaCost.Zero),
            "exile" => new ExileCastAlternativeCost("forged", ManaCost.Zero),
            _ => new PayLifeEqualToManaValueAlternativeCost(),
        };

        await AssertCastRefused(t, card, zone, alternative);
    }

    [Fact]
    public async Task AFlashbackAtAPriceTheCardDoesNotName_IsRefused()
    {
        var t = Build([("Think Twice", ZoneType.Graveyard)], [], [], []);
        var card = t.Find(t.Alice, "Think Twice");

        await AssertCastRefused(t, card, ZoneType.Graveyard, new FlashbackAlternativeCost(ManaCost.Zero));
    }

    [Fact]
    public async Task AFreeCardBelowTheTopOfTheLibrary_IsRefused_DespiteAPermissionForTheTop()
    {
        var t = Build([("Mystic Forge", ZoneType.Battlefield), ("Memnite", ZoneType.Library)], [], [], [], "Ornithopter");
        var card = In(t.Alice, ZoneType.Library, "Memnite");
        // The shuffle and the opening hand come first: keep it under the top.
        bool Below(GameContext ctx)
        {
            if (!MainWithEmptyStack(ctx)) return false;
            if (card.Zone != ZoneType.Library) return false;
            if (ReferenceEquals(ctx.Self.Zones.Library.GetCards().First(), card))
            {
                ctx.Self.Zones.Library.RemoveCard(card);
                ctx.Self.Zones.Library.AddCard(card);
            }
            return true;
        }

        await AssertCastRefused(t, card, ZoneType.Library, when: Below);
    }

    [Fact]
    public async Task AProposedCastOfACreature_OnTheOpponentsTurn_IsRefused()
    {
        var t = Build([("Memnite", ZoneType.Hand)], [], [], []);
        var card = t.Find(t.Alice, "Memnite");

        await AssertCastRefused(t, card, ZoneType.Hand, firstSlot: 1,
            when: ctx => ctx.CurrentPhase == StepStateType.PreCombatMain && !ReferenceEquals(ctx.ActivePlayer, ctx.Self));
    }

    [Fact]
    public async Task ASuspendTheCardDoesNotHave_IsRefused()
    {
        var t = Build([("Memnite", ZoneType.Hand)], [], [], []);
        var card = t.Find(t.Alice, "Memnite");

        await AssertCastRefused(t, card, ZoneType.Hand, new SuspendAlternativeCost(1, ManaCost.Zero));
    }

    [Fact]
    public async Task AProposedCastFromTheHand_IsStillAccepted()
    {
        var t = Build([("Memnite", ZoneType.Hand)], [], [], []);
        var card = t.Find(t.Alice, "Memnite");

        var result = await Propose(t, card);

        result.OnStack.Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task AProposedFlashbackTheCardHas_IsStillAccepted()
    {
        var t = Build([("Think Twice", ZoneType.Graveyard)],
            [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island], [], []);
        var card = t.Find(t.Alice, "Think Twice");

        var result = await Propose(t, card, new FlashbackAlternativeCost(ManaCost.Parse("{2}{U}")));

        result.OnStack.Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Exile, "CR 702.34a");
    }
}
