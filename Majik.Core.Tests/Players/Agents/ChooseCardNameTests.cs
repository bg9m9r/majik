using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// Coverage for the first-class "choose a card name" agent surface —
/// <see cref="IPlayerAgent.ChooseCardNameAsync"/> — plus the shared
/// <see cref="CardNameChoice"/> resolver and its production wiring into the
/// name-choosing hate pieces (pays down the
/// <c>choose-card-name-agent-surface</c> v1 deferral).
///
/// CR 614.12 / CR 201.4 — "as this enters, choose a card name." Before this
/// surface, the name-choosing cards relied on a test-only multi-arg factory
/// overload that handed in the chosen name directly; the production single-arg
/// build attached the static structurally with no live name (the restriction
/// was inert). Now the single-arg build prompts the controller's agent at
/// resolution via <see cref="CardNameChoice"/>.
///
/// Verifies:
///   1. The default interface implementation routes through the declarative
///      <see cref="IPlayerAgent.ChooseAsync"/> sink and respects the agent's
///      pick / suggestion fallback / no-pool fallback.
///   2. <see cref="CardNameChoice.SuggestNames"/> ranks the opponents' visible
///      cards most-threatening-first and honours the nonland filter.
///   3. A name-supplying agent registered for the controller drives the
///      Pithing Needle / Meddling Mage single-arg production build (the
///      restriction now activates with no test-only name parameter).
/// </summary>
[Collection(nameof(ActivatedAbilityRestrictionsCollection))]
public class ChooseCardNameTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public void Dispose()
    {
        ActivatedAbilityRestrictions.Clear();
        CastingRestrictions.Clear();
    }

    private GameContext MakeGame() => new GameContext(
        self: _alice,
        allPlayers: new[] { _alice, _bob },
        activePlayer: _alice,
        turnNumber: 1,
        currentPhase: null,
        stack: _game.Services.Stack);

    // ── Bare agent: only the mandatory abstract members; everything else
    //    falls through to the default interface implementations. ──────────
    private class BareAgent : Majik.TestSupport.StubAgent, IPlayerAgent
    {
        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
            => Task.FromResult(PriorityAction.Pass);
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

    // Agent whose ChooseAsync over a string-candidate PickOne returns a
    // chosen name (re-implements IPlayerAgent so its ChooseAsync replaces the
    // default interface method in dispatch).
    private sealed class NamePickingAgent : BareAgent, IPlayerAgent
    {
        private readonly Func<IReadOnlyList<object>, IReadOnlyList<object>> _pick;
        public NamePickingAgent(Func<IReadOnlyList<object>, IReadOnlyList<object>> pick) => _pick = pick;

        public Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
            => Task.FromResult(_pick(req.Candidates ?? Array.Empty<object>()));
    }

    // ────────────────────────────────────────────────────────────────────
    // 1. Default-implementation posture.
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Default_WithSuggestions_RoutesAgentPickThroughChooseAsync()
    {
        // Agent picks the SECOND suggested name.
        IPlayerAgent agent = new NamePickingAgent(c => new[] { c[1] });

        var chosen = await agent.ChooseCardNameAsync(
            ctx: null,
            suggested: new[] { "Lightning Bolt", "Tarmogoyf" },
            constraintLabel: "a card name");

        chosen.Should().Be("Tarmogoyf");
    }

    [Fact]
    public async Task Default_WithSuggestions_AgentDeclines_FallsBackToTopSuggestion()
    {
        // Bare agent's default ChooseAsync over a non-optional string PickOne
        // returns the first candidate, so the top suggestion is named.
        IPlayerAgent agent = new BareAgent();

        var chosen = await agent.ChooseCardNameAsync(
            ctx: null,
            suggested: new[] { "Griselbrand", "Emrakul" },
            constraintLabel: "a card name");

        chosen.Should().Be("Griselbrand");
    }

    [Fact]
    public async Task Default_NoSuggestions_ReturnsFallback()
    {
        IPlayerAgent agent = new BareAgent();

        var chosen = await agent.ChooseCardNameAsync(
            ctx: null,
            suggested: Array.Empty<string>(),
            constraintLabel: "a card name",
            fallback: "");

        chosen.Should().BeEmpty();
    }

    // ────────────────────────────────────────────────────────────────────
    // 2. CardNameChoice.SuggestNames — ranked known-threat survey.
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public void SuggestNames_RanksOpponentsBattlefield_MostThreateningFirst()
    {
        var goyf = new Creature("Tarmogoyf", "{1}{G}", 0, 1);
        goyf.SetOwner(_bob); goyf.SetController(_bob);
        _game.Place(_bob, goyf);

        var grim = new Creature("Griselbrand", "{4}{B}{B}{B}{B}", 7, 7);
        grim.SetOwner(_bob); grim.SetController(_bob);
        _game.Place(_bob, grim);

        var game = MakeGame();

        var names = CardNameChoice.SuggestNames(game, _alice);

        // Griselbrand (MV 8) ranks above Tarmogoyf (MV 2).
        names.Should().ContainInOrder("Griselbrand", "Tarmogoyf");
    }

    [Fact]
    public void SuggestNames_NonlandFilter_DropsLands()
    {
        var goyf = new Creature("Tarmogoyf", "{1}{G}", 0, 1);
        goyf.SetOwner(_bob); goyf.SetController(_bob);
        _game.Place(_bob, goyf);

        var land = new Land("Ghost Quarter", null, null);
        land.SetOwner(_bob); land.SetController(_bob);
        _game.Place(_bob, land);

        var game = MakeGame();

        var nonland = CardNameChoice.SuggestNames(game, _alice, nonlandOnly: true);
        nonland.Should().Contain("Tarmogoyf").And.NotContain("Ghost Quarter");

        var all = CardNameChoice.SuggestNames(game, _alice, nonlandOnly: false);
        all.Should().Contain("Ghost Quarter", "#3983: a suggestion is a name in the card pool (CR 201.3)");
    }

    [Fact]
    public void AVisibleCreatureThatHasBecomeALandSuppliesANonlandCardName()
    {
        var creature = _game.Place(_bob, new Creature("Tarmogoyf", "{1}{G}", 0, 1));
        creature.AddCardType(CardType.Land);
        CardNameChoice.SuggestNames(MakeGame(), _alice, nonlandOnly: true).Should().Contain("Tarmogoyf");
    }

    [Fact]
    public void SuggestNames_NullGame_ReturnsEmpty()
    {
        CardNameChoice.SuggestNames(null, _alice).Should().BeEmpty();
    }

    // ────────────────────────────────────────────────────────────────────
    // 3. Production wiring — single-arg builds prompt the registered agent.
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PithingNeedle_ProductionBuild_PromptsAgent_AndRegistersChosenName()
    {
        var bus = _game.Services.EventBus;

        // Bob has Walking Ballista on the battlefield — the known threat the
        // Needle should name. Alice's agent picks the top suggestion.
        var ballista = NamedCardFactory.Create("Walking Ballista", _bob);
        ballista.SetController(_bob);
        _game.Place(_bob, ballista);

        _game.SetAgent(_alice, new BareAgent()); // default ChooseAsync → top suggestion

        try
        {
            // #4710 — the live build, asked on the awaited entering move.
            await _game.EnterAsync(_alice, "Pithing Needle");

            ActivatedAbilityRestrictions.IsNameRestricted("Walking Ballista")
                .Should().BeTrue("the agent named the most-threatening known card via the new surface");
        }
        finally
        {
            AgentRegistry.Clear();
        }
    }

    [Fact]
    public void PithingNeedle_ProductionBuild_NoAgent_StaysInert()
    {
        var bus = _game.Services.EventBus;
        // A TestGame registers a script for each seat; this test has none.
        AgentRegistry.Remove(_alice);
        // No agent registered, no game → empty suggestion pool, empty name.
        var needle = PithingNeedleFactory.Create(_alice);
        _game.Enter(_alice, needle);

        ActivatedAbilityRestrictions.IsNameRestricted("Walking Ballista").Should().BeFalse();
    }

    [Fact]
    public async Task SorcerousSpyglass_ProductionBuild_PromptsAgent_AndRegistersChosenName()
    {
        var bus = _game.Services.EventBus;

        var ballista = NamedCardFactory.Create("Walking Ballista", _bob);
        ballista.SetController(_bob);
        _game.Place(_bob, ballista);

        _game.SetAgent(_alice, new BareAgent());

        try
        {
            // #4710 — the live build, asked on the awaited entering move.
            await _game.EnterAsync(_alice, "Sorcerous Spyglass");

            ActivatedAbilityRestrictions.IsNameRestricted("Walking Ballista")
                .Should().BeTrue("the agent named the most-threatening known card via the new surface");
        }
        finally
        {
            AgentRegistry.Clear();
        }
    }

    [Fact]
    public async Task MeddlingMage_ProductionBuild_PromptsAgent_AndBlocksNamedSpell()
    {
        var bus = _game.Services.EventBus;

        var goyf = new Creature("Tarmogoyf", "{1}{G}", 0, 1);
        goyf.SetOwner(_bob); goyf.SetController(_bob);
        _game.Place(_bob, goyf);

        _game.SetAgent(_alice, new BareAgent());

        try
        {
            // #4710 — the live build, asked on the awaited entering move, so
            // the lifecycle registers the block.
            await _game.EnterAsync(_alice, "Meddling Mage");

            CastingRestrictions.IsCardNameBlocked("Tarmogoyf")
                .Should().BeTrue("the agent named the most-threatening visible nonland card");
        }
        finally
        {
            AgentRegistry.Clear();
        }
    }
}
