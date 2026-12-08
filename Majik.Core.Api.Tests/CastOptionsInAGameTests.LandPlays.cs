using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4867 — CR 116.2a / 305: an illegal land play is refused and changes
/// nothing, both for a remote seat's command and for a seat that proposes the
/// action to the engine without going through the offer (a bot, a replay, a
/// scripted agent).
/// </summary>
public partial class CastOptionsInAGameTests
{
    private const string MdfcSpellFront = "Sink into Stupor";

    /// <summary>A seat that proposes what the case says, whatever the engine
    /// offers: each proposal at the first window that satisfies its condition.</summary>
    private sealed class Proposes(params (Func<GameContext, bool> When, Func<PriorityAction> Action)[] steps)
        : StubAgent, IPlayerAgent
    {
        public int Made { get; private set; }
        /// <summary>Run as the last proposal is made.</summary>
        public Action? OnLast { get; init; }

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        {
            if (Made >= steps.Length || !steps[Made].When(ctx)) return Task.FromResult(PriorityAction.Pass);
            var action = steps[Made++].Action();
            if (Made == steps.Length) OnLast?.Invoke();
            return Task.FromResult(action);
        }

        public Task<MulliganDecision> ChooseMulliganAsync(
            GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default) =>
            Task.FromResult(MulliganDecision.Keep);
    }

    private static bool OwnMain(GameContext ctx) =>
        ReferenceEquals(ctx.ActivePlayer, ctx.Self) && ctx.CurrentPhase == StepStateType.PreCombatMain
        && ctx.Stack.Count == 0;

    private sealed record LandCase(Table Table, ICard Named);

    /// <summary>Alice holds a Forest and a Shock and controls Crucible of
    /// Worlds, so that a permission exists that covers none of the cases; the
    /// named card is where the case says.</summary>
    private static LandCase LandTable(string name, bool bobs, ZoneType zone)
    {
        var mine = new List<(string, ZoneType)>
        {
            ("Forest", ZoneType.Hand), ("Shock", ZoneType.Hand), ("Crucible of Worlds", ZoneType.Battlefield),
        };
        var theirs = new List<(string, ZoneType)> { ("Shock", ZoneType.Hand) };
        (bobs ? theirs : mine).Add((name, zone));
        var t = Build(mine.ToArray(), [CardSubtype.Mountain], theirs.ToArray(), [CardSubtype.Mountain]);
        var named = (bobs ? t.Bob : t.Alice).Zones.GetZone(zone).GetCards().Last(c => c.Name == name);
        return new LandCase(t, named);
    }

    /// <summary>Plays one turn with Alice as <paramref name="seat"/> and checks
    /// that her last proposal, about <paramref name="card"/>, changed nothing.
    /// Returns where the card was when she made it. Zones are read then: the
    /// turn's cleanup discards afterwards.</summary>
    private static async Task<ZoneType> AssertRefused(
        Table t, ICard card, Func<Action, Proposes> seat, int firstSlot = 0,
        Func<PromptDto, Player, GameCommand?>? bob = null, Func<string>? state = null)
    {
        state ??= () => Snapshot(t);
        (string State, ZoneType Zone, int Used)? before = null, after = null;
        (string, ZoneType, int) Now() => (state(), card.Zone, t.Facade.LandDrops.DropsUsedThisTurn(t.Alice));
        t.Facade.ReplaceAgent(t.Alice.Id, seat(() => before = Now()));

        // A refused action is a pass (CR 117.4): Bob is asked next.
        await Play(t, firstSlot, maxTurns: 1, (p, me) =>
        {
            if (before != null) after ??= Now();
            return bob?.Invoke(p, me);
        });

        before.Should().NotBeNull("the proposal was made");
        after.Should().Be(before);
        return before!.Value.Zone;
    }

    [Theory]
    [InlineData("Swamp", false, ZoneType.Library)]
    [InlineData("Swamp", false, ZoneType.Exile)]
    [InlineData("Swamp", true, ZoneType.Hand)]
    [InlineData("Swamp", true, ZoneType.Graveyard)]  // Crucible says "your graveyard"
    [InlineData("Swamp", true, ZoneType.Exile)]
    [InlineData("Swamp", true, ZoneType.Library)]
    [InlineData("Grizzly Bears", false, ZoneType.Hand)]  // not a land (CR 305.1)
    [InlineData(MdfcSpellFront, false, ZoneType.Hand)]   // its front is no land
    public async Task ASeatProposingALandPlayNoRuleAllows_IsRefusedByTheEngine(string name, bool bobs, ZoneType zone)
    {
        var (t, card) = LandTable(name, bobs, zone);

        var at = await AssertRefused(t, card,
            onLast => new Proposes((OwnMain, () => new PriorityAction.PlayLand(card))) { OnLast = onLast });

        // Bob's opening hand may take the card of his library: not Alice's either way.
        if (!(bobs && zone == ZoneType.Library)) at.Should().Be(zone);
    }

    [Fact]
    public async Task ASeatProposingALandFromItsGraveyard_WithNoPermission_IsRefusedByTheEngine()
    {
        var t = Build([("Swamp", ZoneType.Graveyard)], [], [], []);
        var swamp = t.Find(t.Alice, "Swamp");

        var at = await AssertRefused(t, swamp,
            onLast => new Proposes((OwnMain, () => new PriorityAction.PlayLand(swamp))) { OnLast = onLast });

        at.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ASeatProposingASecondLandPlay_IsRefusedByTheEngine()
    {
        var (t, swamp) = LandTable("Swamp", bobs: false, ZoneType.Hand);
        var forest = t.Find(t.Alice, "Forest");

        var at = await AssertRefused(t, swamp, onLast => new Proposes(
            (OwnMain, () => new PriorityAction.PlayLand(forest)),
            (OwnMain, () => new PriorityAction.PlayLand(swamp))) { OnLast = onLast });

        forest.Zone.Should().Be(ZoneType.Battlefield, "the first one is legal");
        at.Should().Be(ZoneType.Hand, "one land a turn (CR 305.2)");
    }

    [Fact]
    public async Task ASeatProposingALandPlayOnTheOpponentsTurn_IsRefusedByTheEngine()
    {
        var (t, swamp) = LandTable("Swamp", bobs: false, ZoneType.Hand);

        var at = await AssertRefused(t, swamp, onLast => new Proposes((
            ctx => !ReferenceEquals(ctx.ActivePlayer, ctx.Self) && ctx.CurrentPhase == StepStateType.PreCombatMain,
            () => new PriorityAction.PlayLand(swamp))) { OnLast = onLast }, firstSlot: 1);

        at.Should().Be(ZoneType.Hand, "CR 305.3");
    }

    [Fact]
    public async Task ASeatProposingALandPlayWithASpellOnTheStack_IsRefusedByTheEngine()
    {
        var (t, swamp) = LandTable("Swamp", bobs: false, ZoneType.Hand);
        var bobsShock = t.Find(t.Bob, "Shock");
        var cast = CastOnceBy(t.Bob, bobsShock, () => t.Facade.CurrentPhase == StepStateType.PreCombatMain);

        // Bob's Shock resolves before the next prompt, so only what the land
        // play would change is compared.
        var at = await AssertRefused(t, swamp, onLast => new Proposes((
            ctx => ReferenceEquals(ctx.ActivePlayer, ctx.Self) && ctx.Stack.Count > 0,
            () => new PriorityAction.PlayLand(swamp))) { OnLast = onLast }, bob: cast,
            state: () => string.Join(",", t.Alice.Zones.Battlefield.GetCards().Select(c => c.InstanceId)));

        at.Should().Be(ZoneType.Hand, "CR 305.1: only with an empty stack");
    }

    /// <summary>CR 712.3 — the back land face is a land play, so it is judged
    /// as one though it arrives as a face of a cast.</summary>
    [Theory]
    [InlineData(false, ZoneType.Graveyard)]
    [InlineData(false, ZoneType.Exile)]
    [InlineData(true, ZoneType.Hand)]
    public async Task ASeatPlayingABackLandFaceFromElsewhere_IsRefusedByTheEngine(bool bobs, ZoneType zone)
    {
        var (t, card) = LandTable(MdfcSpellFront, bobs, zone);

        var at = await AssertRefused(t, card, onLast => new Proposes((OwnMain,
            () => new PriorityAction.CastSpell(card, [], MdfcBackFace: true))) { OnLast = onLast });

        at.Should().Be(zone);
    }

    private static Func<PromptDto, Player, GameCommand?> CastOnceBy(Player caster, ICard card, Func<bool> when)
    {
        var done = false;
        return (p, me) =>
        {
            if (done || !ReferenceEquals(me, caster) || !when()
                || p.LegalActions?.CastableCardIds.Contains(card.InstanceId) != true) return null;
            done = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
        };
    }

    /// <summary>A remote seat's command, at a time or for a card the rules do
    /// not allow, is refused and changes nothing.</summary>
    [Theory]
    [InlineData("opponents-turn")]
    [InlineData("stack-not-empty")]
    [InlineData("no-land-play-left")]
    [InlineData("not-a-land")]
    [InlineData("opponents-graveyard")]
    public async Task APlayLandCommand_NoRuleAllows_IsRefused_AndNothingChanges(string why)
    {
        var (t, swamp) = why == "opponents-graveyard"
            ? LandTable("Swamp", bobs: true, ZoneType.Graveyard)
            : LandTable("Swamp", bobs: false, ZoneType.Hand);
        var named = why == "not-a-land" ? t.Find(t.Alice, "Shock") : swamp;
        var forest = t.Find(t.Alice, "Forest");
        var shock = t.Find(t.Alice, "Shock");
        var firstDone = false;
        string? before = null, after = null;
        Exception? refusal = null;

        await Play(t, firstSlot: why == "opponents-turn" ? 1 : 0, maxTurns: 1, (p, me) =>
        {
            if (before != null || !ReferenceEquals(me, t.Alice)) return null;
            var main = t.Facade.CurrentPhase == StepStateType.PreCombatMain;
            if (!main) return null;
            if (why == "no-land-play-left" && !firstDone)
            {
                firstDone = true;
                return new PlayLandCommand(forest.InstanceId);
            }
            if (why == "stack-not-empty")
            {
                if (!firstDone)
                {
                    firstDone = true;
                    return new CastSpellCommand(shock.InstanceId, Array.Empty<Guid>(), null, null);
                }
                if (t.Facade.GetStateFor(t.Alice.Id)!.Stack.Count == 0) return null;
            }
            before = Snapshot(t);
            // A refusal faults the task at once and leaves the prompt open.
            var sent = t.Facade.SubmitAsync(new PlayLandCommand(named.InstanceId) { PlayerId = t.Alice.Id });
            if (sent.IsFaulted) refusal = sent.Exception!.InnerException;
            after = Snapshot(t);
            return null;
        });

        before.Should().NotBeNull("the command was sent");
        refusal.Should().NotBeNull();
        after.Should().Be(before);
        named.Zone.Should().NotBe(ZoneType.Battlefield);
    }

    /// <summary>CR 305.1 — the legal plays still work: from the hand, and from
    /// where a permission gives it.</summary>
    [Theory]
    [InlineData(null, ZoneType.Hand)]
    [InlineData("Crucible of Worlds", ZoneType.Graveyard)]
    [InlineData("Courser of Kruphix", ZoneType.Library)]
    public async Task APlayLandCommand_ForALandThePlayerMayPlay_PlaysIt(string? permission, ZoneType zone)
    {
        var cards = new List<(string, ZoneType)>();
        if (permission != null) cards.Add((permission, ZoneType.Battlefield));
        if (zone != ZoneType.Library) cards.Add(("Swamp", zone));
        var t = Build(cards.ToArray(), [], [], []);
        ICard? land = null;

        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (land != null || !ReferenceEquals(me, t.Alice) || p.LegalActions?.PlayableLandIds.Count is not > 0) return null;
            // The library case plays whatever land is on top of it.
            land = zone == ZoneType.Library
                ? t.Alice.Zones.Library.GetCards().First()
                : t.Alice.Zones.GetZone(zone).GetCards().Single(c => c.Name == "Swamp");
            return new PlayLandCommand(land.InstanceId);
        });

        land.Should().NotBeNull("the land is offered");
        land!.Zone.Should().Be(ZoneType.Battlefield);
        t.Facade.LandDrops.DropsUsedThisTurn(t.Alice).Should().Be(1);
    }
}
