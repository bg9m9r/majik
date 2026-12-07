using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4141 — CR 603.5: a "you may" trigger, built as a game builds it, asks its
/// controller as it resolves; on a no, nothing happens. These resolve the
/// card's own triggered ability with an agent that answers.
/// </summary>
public sealed class OptionalTriggerBinderTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static (ICard Card, Player Owner) Build(string name)
    {
        var owner = new Player("Alice");
        var services = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
        var card = DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
            services.Triggers, services.Zones, services.EventBus,
            routeThroughNamedFactories: true, services: services);
        return (card, owner);
    }

    private static TriggeredAbility OnlyTrigger(ICard card) =>
        card.Abilities.OfType<TriggeredAbility>().Should().ContainSingle().Subject;

    // Kor Firewalker (Burn sideboard): "Whenever a player casts a red spell,
    // you may gain 1 life." Bound by the binder from its Oracle line.
    [Theory]
    [InlineData(true, 21)]
    [InlineData(false, 20)]
    public async Task KorFirewalker_AsksItsController_AndGainsOnlyOnYes(bool yes, int life)
    {
        var (card, owner) = Build("Kor Firewalker");
        var trigger = OnlyTrigger(card);
        trigger.OptionalPrompt.Should().NotBeNull();
        trigger.OptionalPrompt!.Value.Question.Should().Be("Kor Firewalker: gain 1 life?");
        var agent = new ScriptedAgent();
        agent.QueueYesNo(yes);

        await trigger.ResolveAsync(agent, game: null);

        owner.LifeTotal.Should().Be(life);
    }

    // These asked through an agent captured when the card was built (null in
    // a game, so they never asked). Now the trigger asks; a no leaves the card
    // in the graveyard.
    [Theory]
    [InlineData("Squee, Goblin Nabob", true, ZoneType.Hand)]
    [InlineData("Squee, Goblin Nabob", false, ZoneType.Graveyard)]
    [InlineData("Ovalchase Daredevil", true, ZoneType.Hand)]
    [InlineData("Ovalchase Daredevil", false, ZoneType.Graveyard)]
    [InlineData("Bloodghast", true, ZoneType.Battlefield)]
    [InlineData("Bloodghast", false, ZoneType.Graveyard)]
    public async Task AGraveyardReturn_AsksItsController_AndReturnsOnlyOnYes(string name, bool yes, ZoneType expected)
    {
        var (card, owner) = Build(name);
        owner.Zones.Graveyard.AddCard(card);
        card.SetZone(ZoneType.Graveyard);
        var trigger = OnlyTrigger(card);
        var agent = new ScriptedAgent();
        agent.QueueYesNo(yes);

        await trigger.ResolveAsync(agent, game: null);

        card.Zone.Should().Be(expected);
    }

    // Mortician Beetle is built from its definition ("optional": true); its
    // trigger carries the prompt (one asking site, no rider in the body).
    [Fact]
    public void MorticianBeetle_DefinitionOptional_IsTheTriggersPrompt()
    {
        var (card, _) = Build("Mortician Beetle");
        OnlyTrigger(card).OptionalPrompt.Should().NotBeNull();
    }

    // #4222 review — Foundation Breaker: its printed "you may destroy" asks;
    // evoke's sacrifice is a keyword trigger and stays mandatory (CR 702.74a).
    [Fact]
    public void FoundationBreaker_OnlyThePrintedLineAsks_NotEvokesSacrifice()
    {
        var (card, _) = Build("Foundation Breaker");
        var triggers = card.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Single(t => t.KeywordName == "Evoke").OptionalPrompt.Should().BeNull();
        triggers.Single(t => t.KeywordName is null).OptionalPrompt!.Value.Question
            .Should().Be("Foundation Breaker: destroy target artifact or enchantment?");
    }

    // A definition's "optional": true asks the printed line's question.
    [Fact]
    public void MorticianBeetle_AsksItsOracleLine()
    {
        var (card, _) = Build("Mortician Beetle");
        OnlyTrigger(card).OptionalPrompt!.Value.Question
            .Should().Be("Mortician Beetle: put a +1/+1 counter on this creature?");
    }

    // A prompt the factory declared is kept (Sun Titan asks its own question).
    [Fact]
    public void AFactorysOwnPrompt_IsKept()
    {
        var (card, _) = Build("Sun Titan");
        card.Abilities.OfType<TriggeredAbility>()
            .Select(t => t.OptionalPrompt?.Question)
            .Should().OnlyContain(q => q != null && !q.StartsWith("Sun Titan: "));
    }

    // A card with two trigger lines is wired by hand: Solemn Simulacrum asks
    // on both, each with its own question.
    [Fact]
    public void SolemnSimulacrum_BothTriggers_Ask()
    {
        var (card, _) = Build("Solemn Simulacrum");
        card.Abilities.OfType<TriggeredAbility>()
            .Select(t => t.OptionalPrompt?.Question)
            .Should().BeEquivalentTo(
                "Solemn Simulacrum: search your library for a basic land card?",
                "Solemn Simulacrum: draw a card?");
    }
}
