using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using ManaColorEnum = Majik.Core.ValueObjects.ManaColor;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 712.3 / 712.4 — real "cast either face" for Modal Double-Faced Cards
/// (deferral #3). Sink into Stupor // Soporific Springs is the canonical
/// spell-front + land-back MDFC. The controller CHOOSES which face to play
/// at cast time; the chosen face's cost / type / effect applies; the
/// permanent enters as the chosen face; NO transform happens (CR 712.4).
/// </summary>
public class MdfcCastEitherFaceTests
{
    // #4710 — the back face is played on the awaited move, which asks.
    private static ResolutionContext Resolution(Player p) =>
        new(p, null, null, Array.Empty<IReadOnlyList<object>>());

    private readonly TestGame _game = new();

    private GameContext Ctx(Player self, params Player[] all) =>
        new(self, all.Length > 0 ? all : new[] { self }, self, 1,
            StepStateType.PreCombatMain, _game.Services.Stack);

    // =====================================================================
    // Card model — the front face carries a castable back-face descriptor
    // =====================================================================

    [Fact]
    public void SinkIntoStupor_FrontCard_OffersCastableBackFace()
    {
        var alice = _game.Alice;
        var sink = SinkIntoStuporFactory.Create(alice);

        sink.MdfcState.Should().NotBeNull();
        sink.MdfcState!.CanCastEitherFace.Should().BeTrue(
            "the front face must expose a castable back-face descriptor (CR 712.3)");
        sink.MdfcState!.CastableBackFace.Should().NotBeNull();
        sink.MdfcState!.CastableBackFace!.IsLand.Should().BeTrue(
            "Soporific Springs is a land back face");
        sink.MdfcState!.CastableBackFace!.Name.Should().Be("Soporific Springs");
    }

    [Fact]
    public void BackLandFaceCard_DoesNotOfferAnotherFace()
    {
        // The materialized back-face land is already the chosen face — it must
        // not itself offer a further cast-either-face choice.
        var alice = _game.Alice;
        var land = SoporificSpringsFactory.Create(alice);

        land.MdfcState.Should().NotBeNull();
        land.MdfcState!.IsBackFace.Should().BeTrue();
        land.MdfcState!.CanCastEitherFace.Should().BeFalse();
    }

    // =====================================================================
    // ResolveFaceAsync — the face prompt (CR 712.3)
    // =====================================================================

    /// <summary>
    /// CR 608.2 / 712.3 — when the cast dispatcher has no definition for the
    /// front-face instant, casting it would do nothing: the face prompt is
    /// skipped and the back face is chosen (the scripted agent throws if it is
    /// asked to choose). With a definition the caster chooses as usual.
    /// </summary>
    [Fact]
    public async Task ResolveFace_FrontFaceWithNoDefinition_OnlyTheBackFaceCanBeChosen()
    {
        var alice = _game.Alice;
        var sink = SinkIntoStuporFactory.Create(alice);
        Majik.Core.Game.SpellDefinition? def = null;
        var ctx = new GameContext(alice, new[] { alice }, alice, 1,
            StepStateType.PreCombatMain, _game.Services.Stack)
        {
            SpellDefinitions = (_, _) => def,
        };

        var chosen = await MdfcCastFlow.ResolveFaceAsync(sink, alice, new ScriptedAgent(), ctx);
        chosen.Should().NotBeNull();
        chosen!.Name.Should().Be("Soporific Springs");

        def = Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>());
        var agent = new ScriptedAgent();
        agent.QueueChoiceIndex(0);
        (await MdfcCastFlow.ResolveFaceAsync(sink, alice, agent, ctx)).Should().BeNull("the caster chose the front face");
    }

    [Fact]
    public async Task ResolveFace_ChoosingFront_ReturnsNull_CastFrontNormally()
    {
        var alice = _game.Alice;
        var sink = SinkIntoStuporFactory.Create(alice);
        var agent = new ScriptedAgent();
        agent.QueueChoiceIndex(0); // front

        var chosen = await MdfcCastFlow.ResolveFaceAsync(sink, alice, agent, Ctx(alice));

        chosen.Should().BeNull("front face → cast the front card normally");
    }

    [Fact]
    public async Task ResolveFace_ChoosingBack_ReturnsBackLandFace()
    {
        var alice = _game.Alice;
        var sink = SinkIntoStuporFactory.Create(alice);
        var agent = new ScriptedAgent();
        agent.QueueChoiceIndex(1); // back

        var chosen = await MdfcCastFlow.ResolveFaceAsync(sink, alice, agent, Ctx(alice));

        chosen.Should().NotBeNull();
        chosen!.IsLand.Should().BeTrue();
        chosen.Name.Should().Be("Soporific Springs");
    }

    [Fact]
    public async Task ResolveFace_NonMdfc_ReturnsNull()
    {
        var alice = _game.Alice;
        var bolt = new Instant("Lightning Bolt", "{R}") { Owner = alice };
        var agent = new ScriptedAgent();

        var chosen = await MdfcCastFlow.ResolveFaceAsync(bolt, alice, agent, Ctx(alice));

        chosen.Should().BeNull("a single-faced card is never an MDFC face choice");
    }

    [Fact]
    public async Task ResolveFace_PromptOffersBothFaces()
    {
        var alice = _game.Alice;
        var sink = SinkIntoStuporFactory.Create(alice);
        var agent = new ScriptedAgent();
        IReadOnlyList<object>? seen = null;
        agent.QueueChoice(candidates => { seen = candidates; return new[] { candidates[0] }; });

        await MdfcCastFlow.ResolveFaceAsync(sink, alice, agent, Ctx(alice));

        seen.Should().NotBeNull();
        seen!.Should().HaveCount(2, "both faces are offered (CR 712.3)");
        seen!.OfType<MdfcFaceChoice>().Select(f => f.FaceName)
            .Should().BeEquivalentTo(new[] { "Sink into Stupor", "Soporific Springs" });
    }

    // =====================================================================
    // PlayBackLandFace — the land enters as the chosen face, no transform
    // =====================================================================

    [Fact]
    public async Task PlayBackLand_RemovesFrontFromHand_LandEntersBattlefield_NoTransform()
    {
        var replacements = _game.Services.Replacements;
        var zones = _game.Services.Zones;
        var tracker = _game.Services.LandDrops;
        var alice = _game.Alice;
        var agent = new ScriptedAgent();
        agent.QueueYesNo(true); // pay 3 life → enters untapped
        _game.SetAgent(alice, agent);

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);
        var backFace = sink.MdfcState!.CastableBackFace!;

        var played = await MdfcCastFlow.PlayBackLandFaceAsync(
            frontCard: sink, backFace: backFace, caster: alice,
            zones: zones, replacements: replacements, landDropTracker: tracker,
            activePlayer: alice, phase: StepStateType.PreCombatMain, stackEmpty: true, resolution: Resolution(alice));

        played.Should().BeTrue();

        // The front (Sink) card never enters — only the chosen back land does.
        alice.Zones.Hand.GetCards().Should().NotContain(sink);
        var landsOnField = alice.Zones.Battlefield.GetCards()
            .Where(c => c.HasType(CardType.Land)).ToList();
        landsOnField.Should().ContainSingle();
        landsOnField[0].Name.Should().Be("Soporific Springs");
        landsOnField[0].Should().BeOfType<Land>();
        landsOnField[0].HasType(CardType.Instant).Should().BeFalse(
            "the battlefield permanent is the LAND face, not the instant front");

        // CR 712.4 — no transform; the land is its own object, not a flipped
        // Sink. Its MdfcState reads as the back face (Soporific Springs).
        var land = (Card)landsOnField[0];
        land.MdfcState!.ActiveFaceName.Should().Be("Soporific Springs");

        // Land-for-turn consumed (CR 305.2).
        tracker.DropsUsedThisTurn(alice).Should().Be(1);
    }

    [Fact]
    public async Task PlayBackLand_EntersUntapped_WhenPayingThreeLife()
    {
        var replacements = _game.Services.Replacements;
        var zones = _game.Services.Zones;
        var alice = _game.Alice;
        var agent = new ScriptedAgent();
        agent.QueueYesNo(true);
        _game.SetAgent(alice, agent);

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);

        await MdfcCastFlow.PlayBackLandFaceAsync(
            sink, sink.MdfcState!.CastableBackFace!, alice, zones, replacements,
            landDropTracker: null, alice, StepStateType.PreCombatMain, true, Resolution(alice));

        var land = alice.Zones.Battlefield.GetCards().OfType<Land>().Single();
        land.IsTapped.Should().BeFalse("paid 3 life → enters untapped");
        alice.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task PlayBackLand_EntersTapped_WhenDecliningThreeLife()
    {
        var replacements = _game.Services.Replacements;
        var zones = _game.Services.Zones;
        var alice = _game.Alice;
        var agent = new ScriptedAgent();
        agent.QueueYesNo(false);
        _game.SetAgent(alice, agent);

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);

        await MdfcCastFlow.PlayBackLandFaceAsync(
            sink, sink.MdfcState!.CastableBackFace!, alice, zones, replacements,
            landDropTracker: null, alice, StepStateType.PreCombatMain, true, Resolution(alice));

        var land = alice.Zones.Battlefield.GetCards().OfType<Land>().Single();
        land.IsTapped.Should().BeTrue("declined → enters tapped");
        alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task PlayBackLand_TapsForBlue()
    {
        var zones = _game.Services.Zones;
        var alice = _game.Alice;

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);

        await MdfcCastFlow.PlayBackLandFaceAsync(
            sink, sink.MdfcState!.CastableBackFace!, alice, zones, replacements: null,
            landDropTracker: null, alice, StepStateType.PreCombatMain, true, Resolution(alice));

        var land = alice.Zones.Battlefield.GetCards().OfType<Land>().Single();
        var mana = land.Abilities.OfType<ManaAbility>().Single();
        mana.ManaGenerated.Blue.Should().BeGreaterThan(0, "Soporific Springs taps for {U}");
    }

    [Fact]
    public async Task PlayBackLand_RejectedWhenLandAlreadyPlayedThisTurn()
    {
        var zones = _game.Services.Zones;
        var tracker = _game.Services.LandDrops;
        var alice = _game.Alice;
        tracker.RecordLandPlayed(alice); // already used this turn's land drop

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);

        var played = await MdfcCastFlow.PlayBackLandFaceAsync(
            sink, sink.MdfcState!.CastableBackFace!, alice, zones, replacements: null,
            landDropTracker: tracker, alice, StepStateType.PreCombatMain, true, Resolution(alice));

        played.Should().BeFalse("CR 305.2 — second land drop is illegal");
        alice.Zones.Hand.GetCards().Should().Contain(sink, "front card stays in hand");
        alice.Zones.Battlefield.GetCards().OfType<Land>().Should().BeEmpty();
    }

    // =====================================================================
    // Integration — full cast through TurnDriver.DispatchCast
    // =====================================================================

    [Fact]
    public async Task TurnDriver_CastSink_ChoosingBack_PlaysSoporificSpringsAsLand()
    {
        var stack = _game.Services.Stack;
        var alice = _game.Alice;
        var bob = _game.Bob;
        var tracker = _game.Services.LandDrops;

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);

        foreach (var p in _game.Players)
            for (var i = 0; i < 5; i++)
            {
                _game.Place(p, "Island", ZoneType.Library);
            }

        // Cast Sink only at Alice's main phase (a land back face can only be
        // played there); choose the BACK face, pay 3 life so it enters
        // untapped. Pass on every other window.
        var inner = new ScriptedAgent();
        inner.QueueChoiceIndex(1);  // back face (Soporific Springs)
        inner.QueueYesNo(true);     // pay 3 life
        var aliceAgent = new MainPhaseCastAgent(inner, sink, alice);
        _game.SetAgent(alice, aliceAgent);

        var bobAgent = new ScriptedAgent();
        for (var i = 0; i < 20; i++) bobAgent.QueuePriority(PriorityAction.Pass);
        _game.SetAgent(bob, bobAgent);

        await _game.RunTurnAsync(alice, turn: 2);

        // The land entered; the Sink instant never hit the stack.
        var land = alice.Zones.Battlefield.GetCards().OfType<Land>()
            .SingleOrDefault(c => c.Name == "Soporific Springs");
        land.Should().NotBeNull("choosing the back face plays Soporific Springs as a land");
        land!.IsTapped.Should().BeFalse("paid 3 life → untapped");
        alice.LifeTotal.Should().Be(17);
        stack.Count.Should().Be(0, "a land play uses no stack (CR 305.1)");
        tracker.DropsUsedThisTurn(alice).Should().Be(1);
        alice.Zones.Hand.GetCards().Should().NotContain(sink,
            "the front Sink card was consumed when the back land was played");
    }

    [Fact]
    public async Task TurnDriver_CastSink_ChoosingFront_CastsBounceSpellOntoStack()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var tracker = _game.Services.LandDrops;

        var sink = _game.Place(alice, "Sink into Stupor", ZoneType.Hand);

        // Bob's nonland permanent — the front-face bounce target.
        var bobBear = _game.Place(bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        // Float {1}{U}{U} for Alice so the front cost is payable.
        alice.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("{C}{U}{U}"),
            lasts: Majik.Core.Mana.ManaDuration.Turn); // survives the step ends before it is spent (CR 500.4)

        foreach (var p in _game.Players)
            for (var i = 0; i < 5; i++)
            {
                _game.Place(p, "Island", ZoneType.Library);
            }

        // The front face's SpellDefinition is the game's own.
        var inner = new ScriptedAgent();
        inner.QueueChoiceIndex(0);                 // FRONT face
        inner.QueueTargets(new object[] { bobBear }); // bounce target
        var aliceAgent = new MainPhaseCastAgent(inner, sink, alice);
        _game.SetAgent(alice, aliceAgent);

        var bobAgent = new ScriptedAgent();
        for (var i = 0; i < 20; i++) bobAgent.QueuePriority(PriorityAction.Pass);
        _game.SetAgent(bob, bobAgent);

        await _game.RunTurnAsync(alice, turn: 2);

        // Front face cast + resolved: Bob's bear was bounced to his hand.
        bob.Zones.Hand.GetCards().Should().Contain(bobBear,
            "choosing the front face casts the bounce spell (CR 712.3)");
        bob.Zones.Battlefield.GetCards().Should().NotContain(bobBear);
        // No land was played (the front face is a spell, not a land).
        alice.Zones.Battlefield.GetCards().OfType<Land>()
            .Should().NotContain(c => c.Name == "Soporific Springs");
        tracker.DropsUsedThisTurn(alice).Should().Be(0);
    }
}

/// <summary>
/// Test agent that proposes a single <see cref="PriorityAction.CastSpell"/>
/// of the given card exactly once, only when its player has priority on its
/// own main phase with an empty stack (so an MDFC land back face is legal to
/// play), and passes on every other window. All other prompts delegate to an
/// inner <see cref="ScriptedAgent"/>.
/// </summary>
internal sealed class MainPhaseCastAgent : Majik.TestSupport.StubAgent, IPlayerAgent
{
    private readonly ScriptedAgent _inner;
    private readonly ICard _card;
    private readonly Player _self;
    private bool _cast;

    public MainPhaseCastAgent(ScriptedAgent inner, ICard card, Player self)
    {
        _inner = inner;
        _card = card;
        _self = self;
    }

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
    {
        if (!_cast
            && ReferenceEquals(ctx.ActivePlayer, _self)
            && ctx.CurrentPhase is { } phase && phase.IsMain())
        {
            _cast = true;
            return Task.FromResult<PriorityAction>(
                new PriorityAction.CastSpell(_card, Array.Empty<object>()));
        }
        return Task.FromResult(PriorityAction.Pass);
    }

    public Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        => _inner.ChooseAsync(ctx, req, ct);
    public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default)
        => _inner.ChooseYesNoAsync(question, intent, ct);
    public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
        => _inner.ChooseMulliganAsync(ctx, hand, mulligansTaken, ct);
    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
        => _inner.ChooseCardsToBottomAsync(ctx, hand, countToBottom, ct);
    public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
        => _inner.ChooseTargetsAsync(ctx, request, ct);
    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
        => _inner.ChooseXAsync(ctx, source, ct);
    public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
        => _inner.ChooseModeAsync(ctx, modes, modeIntents, ct);
    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
        => _inner.OrderTriggersAsync(ctx, mine, ct);
    public Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest cost, CancellationToken ct = default)
        => _inner.ChoosePaymentAsync(ctx, cost, ct);
    public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
        => _inner.DeclareAttackersAsync(ctx, eligibleAttackers, ct);
    public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
        => _inner.DeclareBlockersAsync(ctx, attackers, eligibleBlockers, ct);
    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => _inner.ChooseScryDecisionAsync(ctx, peeked, ct);
    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => _inner.ChooseSurveilDecisionAsync(ctx, peeked, ct);
}
