using FluentAssertions;
using Majik.Bot.Evaluation;
using Majik.Bot.Heuristic;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;
using Majik.Core.Zones;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #4041 review — the one policy for giving up a permanent
/// (<see cref="SacrificeTradePolicy"/>), used by both bot agents for what to
/// sacrifice and whether a sacrifice is worth what it buys (CR 701.21a):
/// <list type="bullet">
///   <item>a land or a permanent with a mana ability (CR 605.1a), and a Saga,
///   is given up only after a token or a cheap nonland card;</item>
///   <item>an activation whose only effect is a trivial gain is not paid for
///   with a permanent: Claws of Gix ("{1}, Sacrifice a permanent: You gain 1
///   life") is not activated (the gate's Affinity regression: it paid with
///   Islands and Urza's Saga every turn).</item>
/// </list>
/// </summary>
public class SacrificeGiveUpPolicyTests
{
    public static TheoryData<string> Agents => new() { "client bot", "engine bot" };

    private static IPlayerAgent AgentFor(string which, Player self) => which == "client bot"
        ? new BotPlayerAgent(self, new BotConfig(ArchetypeName: "Midrange", Strategy: "heuristic"))
        : new HeuristicBotAgent();

    private static T Put<T>(Player p, T card) where T : Permanent
    {
        card.ChangeOwner(p);
        card.ChangeController(p);
        p.Game!.Place(p, card, ZoneType.Battlefield);
        return card;
    }

    [Fact]
    public void ManaSources_AndSagas_AreGivenUpAfterCheapNonlandCards()
    {
        var s = new BotTestScenario();
        var island = s.AddLandToBattlefield(s.Self, "Island");
        var saga = Put(s.Self, new Land("Urza's Saga", subtypes: new[] { Majik.Core.Cards.Types.CardSubtype.Saga }));
        var bauble = Put(s.Self, new Artifact("Mishra's Bauble", "{0}"));
        var memnite = Put(s.Self, new Creature("Memnite", "{0}", 1, 1));
        var skateboard = Put(s.Self, new Artifact("Skateboard", "{1}"));

        var order = SacrificeTradePolicy.LeastValuableFirst(new Permanent[] { island, saga, memnite, skateboard, bauble });

        order.Take(3).Should().BeEquivalentTo(new Permanent[] { bauble, memnite, skateboard },
            "the cheap nonland cards go first");
        order.IndexOf(island).Should().BeGreaterThan(order.IndexOf(skateboard), "a land is a mana source");
        order.Last().Should().BeSameAs(saga, "Urza's Saga is a land and an engine");
        SacrificeTradePolicy.GiveUpValue(island).Should().BeGreaterThan(SacrificeTradePolicy.GiveUpValue(skateboard));
    }

    [Fact]
    public void ClawsOfGix_IsNotWorthActivating_ForOneLife_ButAGainThatIsNotTrivial_IsLeftToTheBotsScoring()
    {
        var s = new BotTestScenario();
        var claws = Put(s.Self, ClawsOfGixFactory.Create(s.Self));
        s.AddLandToBattlefield(s.Self, "Island");
        Put(s.Self, new Artifact("Mishra's Bauble", "{0}"));
        var ability = claws.Abilities.OfType<IActivatedAbility>().Single();

        SacrificeTradePolicy.TrivialGain(ability).Should().Be(1);
        SacrificeTradePolicy.WorthActivating(ability, s.Self).Should().BeFalse(
            "1 life is worth less than the cheapest permanent it would give up (Mishra's Bauble, Claws itself, an Island)");
        ActivatedAbilityPolicy.ProjectActivateDelta(ability, s.Context, s.Self, ArchetypeWeights.Default)
            .Should().BeNegative("so passing beats activating");
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public async Task NeitherBot_ActivatesClawsOfGix_ForOneLife(string which)
    {
        var s = new BotTestScenario();
        var claws = Put(s.Self, ClawsOfGixFactory.Create(s.Self));
        s.AddLandToBattlefield(s.Self, "Island");
        s.AddLandToBattlefield(s.Self, "Island2");
        Put(s.Self, new Artifact("Mishra's Bauble", "{0}"));
        Put(s.Self, new Creature("Memnite", "{0}", 1, 1));

        var action = await AgentFor(which, s.Self).ChoosePriorityActionAsync(s.Context);

        action.Should().NotBeOfType<PriorityAction.ActivateAbility>(
            "Claws of Gix trades a permanent for 1 life: the bot keeps its permanents");
        s.Self.Zones.Battlefield.GetCards().Should().Contain(claws);
    }
}
