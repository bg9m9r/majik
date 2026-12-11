using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>CR 310.11a. Every way a Siege gets onto the battlefield (#4801's producers
/// that can move a Battle card or permanent) asks its entering controller for a protector.</summary>
public sealed class SiegeEntryProducersTests
{
    private const string Gobakhan = "Invasion of Gobakhan // Lightshield Array";

    // Each row ends with Alice's new Siege on the battlefield. Alice's answer is Carol:
    // neither the first opponent offered nor the protector the Siege had before.
    private static readonly Dictionary<string, Func<TestGame, Task>> Producers = new()
    {
        ["cast"] = async game =>
        {
            var siege = game.Place(game.Alice, Gobakhan, ZoneType.Hand);
            game.AddMana(game.Alice, "1W");
            ChooseCarol(game);
            (await game.CastAsync(game.Alice, siege)).Should().BeTrue();
            await game.ResolveAsync();
        },
        ["Banishing Light"] = async game =>
        {
            var siege = await OnBattlefield(game);
            game.Script(game.Bob).QueueTargets([siege]);
            var light = await game.EnterAsync(game.Bob, "Banishing Light");
            await game.ResolveAsync();
            siege.Zone.Should().Be(ZoneType.Exile);
            var disenchant = game.Place(game.Alice, "Disenchant", ZoneType.Hand);
            game.AddMana(game.Alice, "1W");
            (await game.CastAsync(game.Alice, disenchant, light)).Should().BeTrue();
            ChooseCarol(game);
            await game.ResolveAsync();
        },
        ["Felidar Guardian"] = async game =>
        {
            var siege = await OnBattlefield(game);
            game.Script(game.Alice).QueueTargets([siege]);
            game.Script(game.Alice).QueueYesNo(true);
            ChooseCarol(game);
            await game.EnterAsync(game.Alice, "Felidar Guardian");
            await game.ResolveAsync();
        },
        ["Flickerwisp"] = async game =>
        {
            var siege = await OnBattlefield(game);
            game.Script(game.Alice).QueueTargets([siege]);
            await game.EnterAsync(game.Alice, "Flickerwisp");
            await game.ResolveAsync();
            siege.Zone.Should().Be(ZoneType.Exile);
            ChooseCarol(game);
            await game.BeginStepAsync(StepStateType.End);
            await game.ResolveAsync();
        },
        ["Yorion, Sky Nomad"] = async game =>
        {
            var siege = await OnBattlefield(game);
            await game.EnterAsync(game.Alice, "Yorion, Sky Nomad");
            await game.ResolveAsync();
            siege.Zone.Should().Be(ZoneType.Exile);
            ChooseCarol(game);
            await game.BeginStepAsync(StepStateType.End);
            await game.ResolveAsync();
        },
        ["Brago, King Eternal"] = async game =>
        {
            var siege = await OnBattlefield(game);
            var brago = (Creature)game.Place(game.Alice, "Brago, King Eternal");
            game.Script(game.Alice).QueueAttackers(new CombatPlan([new(brago, game.Bob)]));
            game.Script(game.Alice).QueueTargets([siege]);
            ChooseCarol(game);
            await game.RunTurnAsync(game.Alice);
        },
        ["Phelia, Exuberant Shepherd"] = async game =>
        {
            var siege = await OnBattlefield(game);
            var phelia = (Creature)game.Place(game.Alice, "Phelia, Exuberant Shepherd");
            game.Script(game.Alice).QueueAttackers(new CombatPlan([new(phelia, game.Bob)]));
            game.Script(game.Alice).QueueTargets([siege]);
            ChooseCarol(game);
            await game.RunTurnAsync(game.Alice);
        },
        ["Sun Titan"] = async game =>
        {
            game.Place(game.Alice, Gobakhan, ZoneType.Graveyard);
            game.Script(game.Alice).QueueYesNo(true);
            ChooseCarol(game);
            await game.EnterAsync(game.Alice, "Sun Titan");
            await game.ResolveAsync();
        },
        ["Zoraline, Cosmos Caller"] = async game =>
        {
            var siege = game.Place(game.Alice, Gobakhan, ZoneType.Graveyard);
            game.AddMana(game.Alice, "WB");
            game.Script(game.Alice).QueueYesNo(true);
            game.Script(game.Alice).QueueTargets([siege]);
            ChooseCarol(game);
            await game.EnterAsync(game.Alice, "Zoraline, Cosmos Caller");
            await game.ResolveAsync();
        },
        ["Faith's Reward"] = async game =>
        {
            var siege = await OnBattlefield(game);
            game.Leave(siege, ZoneType.Graveyard);
            var reward = game.Place(game.Alice, "Faith's Reward", ZoneType.Hand);
            game.AddMana(game.Alice, "3W");
            (await game.CastAsync(game.Alice, reward)).Should().BeTrue();
            ChooseCarol(game);
            await game.ResolveAsync();
        },
        // Control change on entry: Bob's Siege returns under Alice's control, and Alice chooses.
        ["It That Betrays"] = async game =>
        {
            game.Place(game.Alice, "It That Betrays");
            game.Script(game.Bob).QueueChoice(_ => [game.Alice]);
            var siege = await game.EnterAsync(game.Bob, Gobakhan);
            ChooseCarol(game);
            await Fx.SacrificeAsync(siege, new ResolutionContext(game.Bob, null, game.Context(), []));
            await game.ResolveAsync();
        },
        ["Glimpse of Tomorrow"] = async game =>
        {
            // One land is shuffled away: one nonland permanent card comes back, the Siege.
            game.Place(game.Alice, "Plains");
            game.Alice.Zones.Library.GetCards().ToList().ForEach(c => game.Alice.Zones.Library.RemoveCard(c));
            game.Place(game.Alice, Gobakhan, ZoneType.Library);
            var glimpse = new Sorcery("Glimpse of Tomorrow", "");
            glimpse.SetOwner(game.Alice);
            game.Place(game.Alice, glimpse, ZoneType.Hand);
            game.PushSpell(game.Alice, glimpse, Effect.WithContext("glimpse", async rc =>
                await GlimpseOfTomorrowFactory.ResolveAsync(game.Alice, rc)));
            ChooseCarol(game);
            await game.ResolveAsync();
        },
        ["Genesis Wave"] = async game =>
        {
            game.Alice.Zones.Library.GetCards().ToList().ForEach(c => game.Alice.Zones.Library.RemoveCard(c));
            game.Place(game.Alice, Gobakhan, ZoneType.Library);
            var wave = game.Place(game.Alice, "Genesis Wave", ZoneType.Hand);
            game.AddMana(game.Alice, "GGGGG");
            game.Script(game.Alice).QueueX(2);
            game.Script(game.Alice).QueueFromRevealed((_, eligible) => eligible.FirstOrDefault());
            (await game.CastAsync(game.Alice, wave)).Should().BeTrue();
            ChooseCarol(game);
            await game.ResolveAsync();
        },
        ["Matter Reshaper"] = async game =>
        {
            game.Alice.Zones.Library.GetCards().ToList().ForEach(c => game.Alice.Zones.Library.RemoveCard(c));
            game.Place(game.Alice, Gobakhan, ZoneType.Library);
            var reshaper = game.Place(game.Alice, "Matter Reshaper");
            game.Script(game.Alice).QueueYesNo(true);
            ChooseCarol(game);
            game.Leave(reshaper, ZoneType.Graveyard);
            await game.ResolveAsync();
        },
    };

    public static TheoryData<string> Names => new(Producers.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public async Task InFourSeats_EveryEntryAsksForAFreshProtector(string producer)
    {
        using var game = new TestGame(alice: new(Deck: ["Plains", "Plains"]), carol: new(), dave: new());

        await Producers[producer](game);

        var siege = game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Battle>()
            .Should().ContainSingle().Subject;
        siege.Controller.Should().BeSameAs(game.Alice);
        siege.BattleProtectorId.Should().Be(game.Carol.Id);
        siege.Counters.Count(CounterType.Defense).Should().Be(3);
    }

    // CR 800.4a, 614.12. The question is asked again of the players still in the game.
    [Fact]
    public async Task TheChosenProtectorConcedesDuringTheQuestion_TheControllerChoosesAgain()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var dave = game.Players[3];
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Carol);
            return [game.Carol];
        });
        var offered = new List<object>();
        game.Script(game.Alice).QueueChoice(candidates =>
        {
            offered.AddRange(candidates);
            return [dave];
        });

        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);

        game.Carol.HasLost.Should().BeTrue();
        offered.Should().BeEquivalentTo(new object[] { game.Bob, dave });
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.BattleProtectorId.Should().Be(dave.Id);
        siege.Counters.Count(CounterType.Defense).Should().Be(3);
    }

    // Two Sieges return as one event. Carol was the answer for the first and leaves while
    // the second is asked: that answer is no longer legal, and the second one's is kept.
    [Fact]
    public async Task AKeptAnswerNamingAPlayerWhoLeftIsAskedAgain()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var dave = game.Players[3];
        var first = game.Place(game.Alice, Gobakhan, ZoneType.Graveyard);
        var second = game.Place(game.Alice, Gobakhan, ZoneType.Graveyard);
        game.Script(game.Alice).QueueChoice(_ => [game.Carol]);
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Carol);
            return [game.Bob];
        });
        // Asked again: the first Siege (Carol is gone), then the second, whose answer was never given.
        game.Script(game.Alice).QueueChoice(_ => [dave]);
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);

        await ZoneService.PutOntoBattlefieldAsync(
            [new ZoneMove(first, ZoneType.Battlefield, game.Alice), new ZoneMove(second, ZoneType.Battlefield, game.Alice)],
            new ResolutionContext(game.Alice, null, game.Context(), []));

        ((Battle)first).BattleProtectorId.Should().Be(dave.Id);
        ((Battle)second).BattleProtectorId.Should().Be(game.Bob.Id);
    }

    [Fact]
    public async Task TheEnteringControllerConcedesDuringTheQuestion_NothingEnters()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(offer =>
        {
            _ = game.Game.ConcedeWhenNextChecked(game.Alice);
            return [game.Carol];
        });
        var card = game.Place(game.Alice, Gobakhan, ZoneType.Hand);

        await ZoneService.PutOntoBattlefieldAsync(card, game.Alice, new ResolutionContext(game.Alice, null, game.Context(), []));

        game.Alice.HasLost.Should().BeTrue();
        card.Zone.Should().NotBe(ZoneType.Battlefield);
        game.CheckStateBasedActions();
        game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).Should().NotContain(card);
    }

    // CR 704.5w, 704.3: the replacement is chosen by the state-based action, once the
    // Siege that came back during the same departure has its defense.
    [Fact]
    public async Task AProtectorWhoConcedesAfterEntryIsReplaced_AndTheSiegeKeepsItsDefense()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var dave = game.Players[3];
        ChooseCarol(game);
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);

        _ = game.Game.ConcedeWhenNextChecked(game.Carol);
        game.Script(game.Alice).QueueChoice(_ => [dave]);
        game.CheckStateBasedActions();

        game.Carol.HasLost.Should().BeTrue();
        siege.Zone.Should().Be(ZoneType.Battlefield);
        siege.BattleProtectorId.Should().Be(dave.Id);
        siege.Counters.Count(CounterType.Defense).Should().Be(3);
    }

    // CR 704.5f, 610.3. A state-based action takes the permanent holding the Siege, so the
    // Siege returns in the middle of the check. The next pass reads the battlefield again:
    // it has its defense and its new protector and stays.
    [Fact]
    public async Task ReturnedByAStateBasedAction_TheSiegeEntersBeforeTheNextPassReadsIt()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var siege = await OnBattlefield(game);
        game.Script(game.Bob).QueueTargets([siege]);
        var light = (Permanent)await game.EnterAsync(game.Bob, "Banishing Light");
        await game.ResolveAsync();
        siege.Zone.Should().Be(ZoneType.Exile);
        game.Services.Effects.Register(TypeEffects.AddType(light, CardType.Creature));
        game.Services.Effects.Register(PtEffects.AnimatedBasePt(light, 0, 0, untilEndOfTurn: false));
        ChooseCarol(game);

        await game.ResolveAsync();

        light.Zone.Should().Be(ZoneType.Graveyard);
        siege.Zone.Should().Be(ZoneType.Battlefield);
        ((Battle)siege).BattleProtectorId.Should().Be(game.Carol.Id);
        ((Battle)siege).Counters.Count(CounterType.Defense).Should().Be(3);
    }

    // "Until an artifact or creature card is revealed": a Siege is neither.
    [Fact]
    public void IndomitableCreativityPassesOverASiege()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var siege = game.Place(game.Alice, Gobakhan, ZoneType.Library);
        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Library);

        var reveal = IndomitableCreativityFactory.RevealUntilPermanent(game.Alice);

        reveal.Hit.Should().BeSameAs(bears);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        siege.Zone.Should().Be(ZoneType.Library);
    }

    private static void ChooseCarol(TestGame game) => game.Script(game.Alice).QueueChoice(_ => [game.Carol]);

    private static async Task<Card> OnBattlefield(TestGame game)
    {
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        return await game.EnterAsync(game.Alice, Gobakhan);
    }
}
