using FluentAssertions;
using Majik.Bot.Evaluation;
using Majik.Bot.Heuristic;
using Majik.Bot.Search;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #4219 — graveyard hate is held until there is a graveyard threat. With
/// AzoriusControl weights the bot spent Relic of Progenitus in the opponent's
/// main phase, both graveyards empty and nothing on the stack, for the draw.
/// The rule is the bots' offer (<see cref="GraveyardHateActivationPolicy"/> in
/// <see cref="LegalActionEnumerator.ForPriority"/>), so it holds under every
/// archetype's weights and for the search bot.
/// </summary>
public sealed class GraveyardHateIsHeldTests
{
    public static TheoryData<string> Archetypes => new() { "AzoriusControl", "Burn", "Prowess", "BorosEnergy", "Default" };

    public static TheoryData<string> HateCards => new() { "Relic of Progenitus", "Tormod's Crypt", "Nihil Spellbomb", "Soul-Guide Lantern", "Sentinel Totem" };

    [Theory]
    [MemberData(nameof(Archetypes))]
    public void Relic_IsHeld_WithNoGraveyardThreat_InTheOpponentsMainPhase(string archetype)
    {
        var (s, ctx) = OpponentsMainPhase();
        s.Game.Place(s.Self, "Relic of Progenitus");

        var pick = new PriorityPolicy(ArchetypeWeights.ForArchetype(archetype)).Pick(ctx, s.Self);

        IsHate(pick).Should().BeFalse($"with {archetype} weights, nothing in a graveyard and nothing on the stack, Relic is kept");
    }

    [Theory]
    [MemberData(nameof(HateCards))]
    public void EveryHateAbility_IsHeld_WithNoThreat_AndOffered_WithOne(string name)
    {
        var (s, ctx) = OpponentsMainPhase();
        var card = s.Game.Place(s.Self, name);
        var hate = card.Abilities.OfType<ActivatedAbility>().Where(GraveyardHateActivationPolicy.IsGraveyardHate).ToList();
        hate.Should().NotBeEmpty($"{name}'s graveyard exile is recognised as graveyard hate");

        LegalActionEnumerator.ForPriority(ctx, s.Self).Should().NotContain(a => IsHate(a), "no graveyard threat yet");

        s.Game.Place(s.Opponent, "Griselbrand", ZoneType.Graveyard);
        LegalActionEnumerator.ForPriority(ctx, s.Self).Should().Contain(a => IsHate(a), "a reanimation target is in the opponent's graveyard");
    }

    /// <summary>A graveyard card with an ability that works there is a threat:
    /// unearth (activated from the graveyard, CR 702.84a), Squee's cast from
    /// the graveyard, and the triggers that work from the graveyard. Spells and
    /// abilities on the stack are judged in real games
    /// (<c>GraveyardThreatsInAGameTests</c>).</summary>
    [Theory]
    [InlineData("Hellspark Elemental")]
    [InlineData("Scrapwork Mutt")]
    [InlineData("Priest of Fell Rites")]
    [InlineData("Mishra's Research Desk")]
    [InlineData("Squee, Dubious Monarch")]
    [InlineData("Scrapheap Scrounger")]
    [InlineData("Bloodghast")]
    [InlineData("Arclight Phoenix")]
    [InlineData("Vengevine")]
    [InlineData("Narcomoeba")]
    [InlineData("Sword of the Meek")]
    public void ACardThatWorksFromTheGraveyard_IsAThreat_InTheOpponentsGraveyard(string name)
    {
        var (s, ctx) = OpponentsMainPhase();
        s.Game.Place(s.Opponent, name, ZoneType.Graveyard);
        GraveyardHateActivationPolicy.ThreatExists(s.Self, ctx.AllPlayers, ctx.Stack).Should().BeTrue($"{name} works from the graveyard");
    }

    [Theory]
    [InlineData("Grizzly Bears")]
    [InlineData("Goblin Engineer")]
    [InlineData("Lightning Bolt")]
    public void ACardThatDoesNothingFromTheGraveyard_IsNotAThreat(string name)
    {
        var (s, ctx) = OpponentsMainPhase();
        s.Game.Place(s.Opponent, name, ZoneType.Graveyard);
        GraveyardHateActivationPolicy.ThreatExists(s.Self, ctx.AllPlayers, ctx.Stack).Should().BeFalse();
    }

    [Fact]
    public void AFlashbackCard_InTheOpponentsGraveyard_IsAThreat_ButNotInTheBotsOwn()
    {
        var (s, ctx) = OpponentsMainPhase();
        s.Game.Place(s.Self, "Faithless Looting", ZoneType.Graveyard);
        GraveyardHateActivationPolicy.ThreatExists(s.Self, ctx.AllPlayers, ctx.Stack).Should().BeFalse("the bot's own flashback card is not a threat to it");

        s.Game.Place(s.Opponent, "Faithless Looting", ZoneType.Graveyard);
        GraveyardHateActivationPolicy.ThreatExists(s.Self, ctx.AllPlayers, ctx.Stack).Should().BeTrue("flashback is cast from the graveyard (CR 702.34)");
    }

    /// <summary>A graveyard exile that does more is judged on that, not held:
    /// Scavenging Ooze grows; Agatha's Soul Cauldron puts counters and grants
    /// the exiled creature's abilities (the Yawgmoth deck exiles its own).</summary>
    [Theory]
    [InlineData("Scavenging Ooze")]
    [InlineData("Agatha's Soul Cauldron")]
    public void AGraveyardExileWithOtherValue_IsNotGraveyardHate(string name)
    {
        var s = new BotTestScenario();
        var card = s.Game.Place(s.Self, name);
        card.Abilities.OfType<ActivatedAbility>().Any(GraveyardHateActivationPolicy.IsGraveyardHate).Should().BeFalse();
    }

    private static (BotTestScenario S, GameContext Ctx) OpponentsMainPhase()
    {
        var s = new BotTestScenario();
        s.AddLandToBattlefield(s.Self, "Island1");
        s.AddLandToBattlefield(s.Self, "Island2");
        var ctx = new GameContext(
            self: s.Self,
            allPlayers: new[] { s.Self, s.Opponent },
            activePlayer: s.Opponent,
            turnNumber: 4,
            currentPhase: StepStateType.PreCombatMain,
            stack: s.Stack);
        return (s, ctx);
    }

    private static bool IsHate(PriorityAction a) =>
        a is PriorityAction.ActivateAbility { Ability: var ability } && GraveyardHateActivationPolicy.IsGraveyardHate(ability);
}
