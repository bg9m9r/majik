using FluentAssertions;
using Majik.Bot;
using Majik.Bot.Heuristic;
using Majik.Bot.Search;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #3699 — targets are chosen before costs are paid (CR 602.2b, 601.2c,
/// 601.2h), so an ability may legally target the permanent its own cost
/// sacrifices, but then it does nothing (CR 608.2b). The bot neither
/// activates such an ability when that permanent is its only target, nor
/// picks it while another legal target exists.
/// </summary>
public class SelfSacrificeTargetTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static ICard Put(BotTestScenario s, Player p, string name)
    {
        // Built the way a real game builds a deck card.
        var zones = new Majik.Core.Services.ZoneService(s.Bus);
        var card = DeckCardBuilder.Build(name, p, Repo, new Majik.Core.Effects.ReplacementBus(),
            new Majik.Core.Effects.ContinuousEffectsService(), triggers: null, zones, s.Bus,
            routeThroughNamedFactories: true);
        p.Zones.Library.AddCard(card);
        zones.MoveCardTo(card, Majik.Core.Zones.ZoneType.Battlefield, p);
        return card;
    }

    private static IEnumerable<IActivatedAbility> Activations(BotTestScenario s, ICard source) =>
        LegalActionEnumerator.ForPriority(s.Context, s.Self)
            .OfType<PriorityAction.ActivateAbility>()
            .Where(a => ReferenceEquals(a.Ability.Source, source))
            .Select(a => a.Ability);

    [Fact]
    public void GhostQuarter_WithNoOtherLand_IsNotActivated()
    {
        var s = new BotTestScenario();
        var quarter = Put(s, s.Self, "Ghost Quarter");

        Activations(s, quarter).Should().BeEmpty(
            "its only target would be Ghost Quarter itself, which its cost sacrifices");
    }

    [Fact]
    public void GhostQuarter_WithOnlyItsControllersLands_IsNotChosen()
    {
        var s = new BotTestScenario();
        Put(s, s.Self, "Ghost Quarter");
        Put(s, s.Self, "Wastes");

        var action = new HeuristicStrategy(new BotConfig(ArchetypeName: "BorosLandDestruction")).PickPriorityAction(s.Context, s.Self);

        action.Should().NotBeOfType<PriorityAction.ActivateAbility>(
            "destroying its controller's own land gains the bot nothing");
    }

    [Fact]
    public async Task GhostQuarter_WithAnOpposingLand_IsActivated_AndAimedAtThatLand()
    {
        var s = new BotTestScenario();
        var quarter = Put(s, s.Self, "Ghost Quarter");
        var theirs = Put(s, s.Opponent, "Ghost Quarter");

        var ability = Activations(s, quarter).Should().ContainSingle().Subject;
        var agent = await Agent(s, ability);
        var request = ((ActivatedAbility)ability).TargetRequests[0];
        var pool = new object[] { quarter, theirs };

        var picked = await agent.ChooseTargetsAsync(s.Context, request.WithCandidates(pool));

        picked.Should().ContainSingle().Which.Should().BeSameAs(theirs);
    }

    [Fact]
    public async Task WeldingJar_TargetsAnotherArtifact_NotItself()
    {
        var s = new BotTestScenario();
        var jar = Put(s, s.Self, "Welding Jar");
        var other = Put(s, s.Self, "Welding Jar");

        var ability = Activations(s, jar).Should().ContainSingle().Subject;
        var agent = await Agent(s, ability);
        var request = ((ActivatedAbility)ability).TargetRequests[0];

        var picked = await agent.ChooseTargetsAsync(s.Context, request.WithCandidates(new object[] { jar, other }));

        picked.Should().ContainSingle().Which.Should().BeSameAs(other);
    }

    [Fact]
    public void WeldingJar_Alone_IsNotActivated()
    {
        var s = new BotTestScenario();
        var jar = Put(s, s.Self, "Welding Jar");

        Activations(s, jar).Should().BeEmpty("its only target would be the Jar itself, which its cost sacrifices");
    }

    // ── The full-game gate's seat: Majik.Core's HeuristicBotAgent ──────────

    [Fact]
    public async Task HeuristicBotAgent_GhostQuarterAlone_IsNotActivated()
    {
        var s = new BotTestScenario();
        Put(s, s.Self, "Ghost Quarter");

        var action = await new HeuristicBotAgent(cardRepository: Repo).ChoosePriorityActionAsync(s.Context);

        action.Should().NotBeOfType<PriorityAction.ActivateAbility>();
    }

    [Fact]
    public async Task HeuristicBotAgent_GhostQuarter_IsAimedAtTheOpposingLand_NotItself()
    {
        var s = new BotTestScenario();
        var quarter = Put(s, s.Self, "Ghost Quarter");
        var theirs = Put(s, s.Opponent, "Ghost Quarter");
        var agent = new HeuristicBotAgent(cardRepository: Repo);

        var action = await agent.ChoosePriorityActionAsync(s.Context);
        var activate = action.Should().BeOfType<PriorityAction.ActivateAbility>().Subject;
        activate.Ability.Source.Should().BeSameAs(quarter);
        var request = ((ActivatedAbility)activate.Ability).TargetRequests[0];
        var picked = await agent.ChooseTargetsAsync(s.Context,
            request.WithCandidates(new object[] { quarter, theirs }) with { CandidatesSynthesized = true });

        picked.Should().ContainSingle().Which.Should().BeSameAs(theirs);
    }

    [Fact]
    public async Task HeuristicBotAgent_WeldingJar_TargetsAnotherArtifact_NotItself()
    {
        var s = new BotTestScenario();
        var jar = Put(s, s.Self, "Welding Jar");
        var other = Put(s, s.Self, "Welding Jar");
        var agent = new HeuristicBotAgent(cardRepository: Repo);

        var action = await agent.ChoosePriorityActionAsync(s.Context);
        var activate = action.Should().BeOfType<PriorityAction.ActivateAbility>().Subject;
        var source = activate.Ability.Source;
        var request = ((ActivatedAbility)activate.Ability).TargetRequests[0];
        var picked = await agent.ChooseTargetsAsync(s.Context, request.WithCandidates(new object[] { jar, other }));

        picked.Should().ContainSingle().Which.Should().NotBeSameAs(source);
    }

    /// <summary>A bot whose strategy activates <paramref name="ability"/>,
    /// after that choice was made (so it knows the ability's costs).</summary>
    private static async Task<BotPlayerAgent> Agent(BotTestScenario s, IActivatedAbility ability)
    {
        var agent = new BotPlayerAgent(s.Self, new ActivateStrategy(ability));
        (await agent.ChoosePriorityActionAsync(s.Context))
            .Should().BeOfType<PriorityAction.ActivateAbility>();
        return agent;
    }

    /// <summary>The live heuristic, except that it activates
    /// <paramref name="ability"/> at priority.</summary>
    private sealed class ActivateStrategy(IActivatedAbility ability) : IBotStrategy
    {
        private readonly HeuristicStrategy _h = new(new BotConfig(ArchetypeName: "Burn"));

        public PriorityAction PickPriorityAction(Majik.Core.Game.GameContext ctx, Player self) =>
            new PriorityAction.ActivateAbility(ability, Array.Empty<object>());
        public MulliganDecision PickMulligan(IReadOnlyList<ICard> hand, int mulligansTaken) => _h.PickMulligan(hand, mulligansTaken);
        public IReadOnlyList<ICard> PickCardsToBottom(IReadOnlyList<ICard> hand, int countToBottom) => _h.PickCardsToBottom(hand, countToBottom);
        public IReadOnlyList<object> PickTargets(Majik.Core.Game.GameContext ctx, Player self, TargetRequest request) => _h.PickTargets(ctx, self, request);
        public int PickX(Majik.Core.Game.GameContext ctx, Player self) => _h.PickX(ctx, self);
        public int PickMode(Majik.Core.Game.GameContext ctx, Player self, IReadOnlyList<string> modes) => _h.PickMode(ctx, self, modes);
        public Majik.Core.Players.Agents.ManaPayment PickMana(Majik.Core.Game.GameContext ctx, Player self, Majik.Core.ValueObjects.ManaCost cost) => _h.PickMana(ctx, self, cost);
        public CombatPlan PickAttackers(Majik.Core.Game.GameContext ctx, Player self, IReadOnlyList<Permanent> eligible) => _h.PickAttackers(ctx, self, eligible);
        public BlockPlan PickBlockers(Majik.Core.Game.GameContext ctx, Player self, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligible) => _h.PickBlockers(ctx, self, attackers, eligible);
        public IReadOnlyList<ITriggeredAbility> OrderTriggers(Majik.Core.Game.GameContext ctx, IReadOnlyList<ITriggeredAbility> mine) => _h.OrderTriggers(ctx, mine);
        public Majik.Core.Keywords.ScryAction.ScryDecision PickScry(Majik.Core.Game.GameContext? ctx, Player self, IReadOnlyList<ICard> peeked) => _h.PickScry(ctx, self, peeked);
        public Majik.Core.Keywords.SurveilAction.SurveilDecision PickSurveil(Majik.Core.Game.GameContext? ctx, Player self, IReadOnlyList<ICard> peeked) => _h.PickSurveil(ctx, self, peeked);
        public ICard? PickLibraryCard(Majik.Core.Game.GameContext? ctx, Player self, IReadOnlyList<ICard> candidates, string kindLabel) => _h.PickLibraryCard(ctx, self, candidates, kindLabel);
    }
}
