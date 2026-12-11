using System.Reflection;
using FluentAssertions;
using Majik.Bot;
using Majik.Core.Players.Agents;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4115 / #4075 — the built-in bot plays Alice's seat in a real game. It
/// prefers free mana sources (the auto-pay ordering), and it never pays its
/// last life, or takes lethal damage, from a mana source to cast a spell. In a
/// gate audit, Prowess paid its last life to Fiery Islet for a spell and lost.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BotNeverPaysItsLastLifeForManaInAGameTests
{
    private static Task<(LiveTable T, ICard Bolt)> BotTurn(int life, params string[] lands) => BotTurn(life, "Lightning Bolt", lands);

    private static async Task<(LiveTable T, ICard Bolt)> BotTurn(int life, string spell, string[] lands,
        Action<Majik.Core.Game.GameContext>? atPriority = null)
    {
        var t = LiveTable.Create(new Seat(Hand: [spell], Battlefield: lands), new Seat());
        if (life < t.Alice.LifeTotal) t.Alice.LoseLife(t.Alice.LifeTotal - life);
        var keeper = DispatchProxy.Create<IPlayerAgent, KeepsItsHand>();
        ((KeepsItsHand)(object)keeper).AtPriority = atPriority;
        ((KeepsItsHand)(object)keeper).Inner = new BotPlayerAgent(t.Alice, new BotConfig("Burn", Strategy: "heuristic", RandomSeed: 1));
        t.Facade.ReplaceAliceAgent(keeper);
        var bolt = t.In(t.Alice, ZoneType.Hand, spell);
        await t.RunAsync(_ => null);
        t.Problems.Should().BeEmpty();
        return (t, bolt);
    }

    /// <summary>The bot, keeping the position's one-card hand (it would
    /// mulligan it); every other decision is the bot's.</summary>
    public class KeepsItsHand : DispatchProxy
    {
        public IPlayerAgent Inner = null!;
        public Action<Majik.Core.Game.GameContext>? AtPriority;
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(IPlayerAgent.ChoosePriorityActionAsync) && args?.FirstOrDefault(a => a is Majik.Core.Game.GameContext) is Majik.Core.Game.GameContext ctx)
                AtPriority?.Invoke(ctx);
            if (m!.Name == nameof(IPlayerAgent.ChooseMulliganAsync)) return Task.FromResult(MulliganDecision.Keep);
            try { return m.Invoke(Inner, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    private static Permanent On(LiveTable t, string name) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().First(p => p.Name == name);

    [Theory]
    [InlineData("Sunbaked Canyon", "Plains")] // Burn's land: {T}, pay 1 life: add {R} or {W}
    [InlineData("Fiery Islet", "Island")]     // Prowess's land (the audit's games)
    public async Task AtOneLife_TheBotDoesNotPayItsLastLife_ToCastBolt(string costly, string other)
    {
        var (t, bolt) = await BotTurn(1, costly, other);

        t.Alice.LifeTotal.Should().Be(1, $"paying 1 life for {costly} at 1 life loses the game");
        t.Alice.HasLost.Should().BeFalse();
        bolt.Zone.Should().Be(ZoneType.Hand, $"only {costly} makes {{R}}");
        On(t, costly).IsTapped.Should().BeFalse();
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task TwoIsletsCountTheirCombinedLifeCost(int life, bool casts)
    {
        var (t, zealot) = await BotTurn(life, "Ash Zealot", ["Fiery Islet", "Fiery Islet"]);

        zealot.Zone.Should().Be(casts ? ZoneType.Battlefield : ZoneType.Hand);
        t.Alice.LifeTotal.Should().Be(casts ? life - 2 : life);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.Name == "Fiery Islet")
            .Should().HaveCount(2).And.OnlyContain(p => p.IsTapped == casts);
    }

    /// <summary>#4075 review D1, the bot path: the bot's auto-pay uses the
    /// fewest, cheapest sources with a cost.</summary>
    [Fact]
    public async Task TheBotCastsAshZealot_WithTheMountainAndOneCostlySource_PayingOneLife()
    {
        var (t, zealot) = await BotTurn(20, "Ash Zealot", ["Sunbaked Canyon", "Mana Confluence", "Mountain"]);

        zealot.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(19);
        On(t, "Mountain").IsTapped.Should().BeTrue();
    }

    [Theory]
    [InlineData("Sunbaked Canyon")]
    [InlineData("Fiery Islet")]
    public async Task AtOneLife_WithOnlyTheSourceThatCostsLife_TheBotDoesNotCast(string costly)
    {
        var (t, bolt) = await BotTurn(1, costly);

        bolt.Zone.Should().Be(ZoneType.Hand);
        t.Alice.LifeTotal.Should().Be(1);
        On(t, costly).IsTapped.Should().BeFalse();
    }

    /// <summary>#4105 review (mutations M5–M7: the bot's two flags covered for
    /// each other) — the castable list itself: at 1 life with only Sunbaked
    /// Canyon, Bolt is not castable for the bot, and it is for a person, who
    /// may choose to pay their last life.</summary>
    [Fact]
    public async Task AtOneLife_OnlyCanyon_BoltIsNotCastableForTheBot_ButIsForAPerson()
    {
        var botOffers = new List<bool>();
        var (_, bolt) = await BotTurn(1, "Lightning Bolt", ["Sunbaked Canyon"], ctx =>
        {
            var hand = ctx.Self.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == "Lightning Bolt");
            if (hand != null && ctx.Self.Zones.Battlefield.GetCards().Any())
                botOffers.Add(Majik.Core.Api.PriorityLegalActions.Build(ctx).CastableCardIds.Contains(hand.InstanceId));
        });
        botOffers.Should().NotBeEmpty().And.OnlyContain(offered => !offered, "the bot never pays its last life for mana");
        bolt.Zone.Should().Be(ZoneType.Hand);

        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Sunbaked Canyon"]), new Seat());
        t.Alice.LoseLife(19);
        var personBolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var personOffers = new List<bool>();
        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain && p.LegalActions is { } legal) personOffers.Add(legal.CastableCardIds.Contains(personBolt.InstanceId));
            return null;
        });
        personOffers.Should().Contain(true, "a person may pay their last life; only the bot refuses");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task Burn_TheBotCastsBolt_WithTheMountain_NotSunbakedCanyon(int life)
    {
        var (t, bolt) = await BotTurn(life, "Sunbaked Canyon", "Mountain");

        bolt.Zone.Should().Be(ZoneType.Graveyard, "the Mountain pays {R}");
        t.Bob.LifeTotal.Should().Be(17);
        t.Alice.LifeTotal.Should().Be(life, "Sunbaked Canyon is not used when the Mountain pays");
        On(t, "Sunbaked Canyon").IsTapped.Should().BeFalse();
        On(t, "Mountain").IsTapped.Should().BeTrue();
    }
}
