using FluentAssertions;
using Majik.Bot.Search;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #3849 — the full-game gate plays the bot a player meets in the desktop
/// client: both are built by <see cref="BotSeat"/>, so a cost or cast-option
/// change the client's bot can use moves gate games.
/// </summary>
public sealed class GateBotIsTheClientBotTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Theory]
    [InlineData("Burn", 7)]
    [InlineData("EldraziRamp", 1234)]
    public void TheGatesSeat_IsBuiltLikeTheClientsSeat(string deck, int seed)
    {
        var player = new Player("Bot", 20);

        var gate = FullGameGateRunner.CreateAgent(player, deck, seed);
        // The client's GameHost builds its bot seat with BotSeat.Create and the
        // default (heuristic) policy.
        var client = BotSeat.Create(player, deck, seed);

        gate.Should().BeOfType<BotPlayerAgent>();
        gate.InstalledStrategy.GetType().Should().Be(client.InstalledStrategy.GetType());
        gate.InstalledStrategy.Should().BeOfType<Majik.Bot.Heuristic.HeuristicStrategy>();
        BotSeat.ConfigFor(deck, seed).Should().Be(new BotConfig(deck, RandomSeed: seed, Strategy: "heuristic"));
    }

    /// <summary>
    /// Every way to cast that the engine offers a player
    /// (<c>CastOptions.*Kind</c>) is either enumerated by the bot, shown here
    /// on deck-built cards, or listed in <see cref="NotCastByTheBot"/>
    /// (shrink-only): a kind the bot never casts is a path the gate cannot
    /// exercise.
    /// </summary>
    [Fact]
    public void EveryCastOptionKind_IsEnumeratedByTheBot_OrListed()
    {
        var engineKinds = typeof(GameFacade).Assembly.GetType("Majik.Core.Api.CastOptions", throwOnError: true)!
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name.EndsWith("Kind", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet();

        var botKinds = KindsTheBotEnumerates();

        engineKinds.Except(botKinds).Should().BeEquivalentTo(NotCastByTheBot,
            "a cast-option kind the bot learns to cast leaves the list, and a new kind is cast by the bot or listed");
        botKinds.Should().BeSubsetOf(engineKinds);
    }

    /// <summary>Kinds the engine offers that the bot's action enumeration
    /// (<see cref="LegalActionEnumerator.ForPriority"/>) does not produce, so
    /// no gate game casts them. Filed as bg9m9r/majik#3854.</summary>
    private static readonly string[] NotCastByTheBot =
    {
        "Flashback", "Pitch", "SplitHalf", "Fuse", "Adventure",
    };

    private static HashSet<string> KindsTheBotEnumerates()
    {
        var names = new[]
        {
            "Lightning Bolt", "Burst Lightning", "Mulldrifter",
            "Emeria's Call // Emeria, Shattered Skyclave", "Fire // Ice", "Wear // Tear",
            "Force of Negation", "Faithless Looting", "Opt",
        };
        var lands = new[] { "Mountain", "Mountain", "Mountain", "Island", "Island", "Plains" };
        var deck = names.Concat(lands)
            .Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n) ?? throw new InvalidOperationException(n)))
            .Concat(Enumerable.Range(0, 40).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!)))
            .ToList();
        var other = Enumerable.Range(0, 60).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!)).ToList();
        var facade = GameFacade.Create("Bot", "Other", deck, other, cardRepo: Repo);
        var self = facade.Alice;
        var zones = new ZoneService();
        ICard Take(string name) => self.Zones.Library.GetCards().First(c => c.Name == name || name.StartsWith(c.Name + " // ", StringComparison.Ordinal));
        foreach (var n in lands) zones.MoveCardTo(Take(n), ZoneType.Battlefield, self);
        foreach (var n in names.Where(n => n is not ("Faithless Looting" or "Opt"))) zones.MoveCardTo(Take(n), ZoneType.Hand, self);
        zones.MoveCardTo(Take("Faithless Looting"), ZoneType.Graveyard, self);
        var opt = (Card)Take("Opt");
        zones.MoveCardTo(opt, ZoneType.Exile, self);
        opt.GrantRuntimeExileCast(self, ManaCost.Parse("U"));

        var ctx = new GameContext(self, new[] { self, facade.Bob }, self, turnNumber: 3,
            currentPhase: Majik.Core.StateMachine.StepStateType.PreCombatMain, stack: new Majik.Core.Stack.Stack(new Majik.Core.Events.EventBus()));
        var kinds = new HashSet<string>();
        foreach (var action in LegalActionEnumerator.ForPriority(ctx, self).OfType<PriorityAction.CastSpell>())
        {
            kinds.Add(action switch
            {
                { AlternativeCost: EvokeAlternativeCost } => "Evoke",
                { AlternativeCost: ExileCastAlternativeCost } => "FromExile",
                { AlternativeCost: not null } => "Other:" + action.AlternativeCost.GetType().Name,
                { AdditionalCosts: { } extra } when extra.OfType<KickerAdditionalCost>().Any() => "Kicked",
                // A modal double-faced card whose front face is not affordable
                // (Emeria's Call, {4}{W}{W}{W}) is listed for its land face.
                { Card: Card { MdfcState.CastableBackFace.IsLand: true, ManaCostValue.TotalValue: > 6 } } => "BackFace",
                _ => "Normal",
            });
        }
        return kinds;
    }
}
