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
using Majik.TestSupport;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #3849 — the full-game gate plays the bot a player meets in the desktop
/// client: the gate builds its seats with <see cref="BotSeat"/>, the same
/// agent and config the client's GameHost builds (it calls BotSeat itself once
/// Majik-Gaming-LLC/majik.client#45 lands), so a cost or cast-option change the client's
/// bot can use moves gate games.
/// </summary>
[Trait("Category", "Guard")]
public sealed class GateBotIsTheClientBotTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Theory]
    [InlineData("Burn", 7)]
    [InlineData("EldraziRamp", 1234)]
    public void TheGatesSeat_IsBuiltLikeTheClientsSeat(string deck, int seed)
    {
        var game = new TestGame();
        var player = game.Alice;

        var gate = FullGameGateRunner.CreateAgent(player, deck, seed);
        // BotSeat.Create with the default (heuristic) policy is the client's
        // bot seat once Majik-Gaming-LLC/majik.client#45 switches GameHost to it; until
        // then GameHost builds the same BotPlayerAgent with the same config.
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
        var engineKinds = typeof(Majik.Core.Game.GameContext).Assembly.GetType("Majik.Core.Game.Offering.CastOptions", throwOnError: true)!
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name.EndsWith("Kind", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet();

        var botKinds = KindsTheBotEnumerates();

        engineKinds.Except(botKinds).Should().BeEquivalentTo(NotCastByTheBot,
            "a cast-option kind the bot learns to cast leaves the list, and a new kind is cast by the bot or listed (the bot cast: {0})", string.Join(", ", botKinds.Order()));
        botKinds.Should().BeSubsetOf(engineKinds);
    }

    /// <summary>Kinds the engine offers that the bot's action enumeration
    /// (<see cref="LegalActionEnumerator.ForPriority"/>) does not produce, so
    /// no gate game casts them. Empty since the bot reads the engine's offer
    /// (Majik-Gaming-LLC/majik#3673, which closes #3854); shrink-only.</summary>
    private static readonly string[] NotCastByTheBot = Array.Empty<string>();

    private static HashSet<string> KindsTheBotEnumerates()
    {
        var names = new[]
        {
            "Lightning Bolt", "Skizzik", "Mulldrifter",
            "Emeria's Call // Emeria, Shattered Skyclave", "Fire // Ice", "Wear // Tear",
            "Force of Negation", "Think Twice", "Opt",
            "Solitude", "Bonecrusher Giant", "Force of Vigor", "Llanowar Elves", "Skewer the Critics",
            "Rift Bolt", "Cling to Dust",
            // CR 118.9 — a printed alternative cost (sacrifice two of the three Mountains).
            "Fireblast",
        };
        var permissions = new[] { "Lurrus of the Dream-Den", "Bolas's Citadel", "Savannah Lions", "Elvish Mystic" };
        var lands = new[] { "Mountain", "Mountain", "Mountain", "Island", "Island", "Plains", "Swamp" };
        var deck = names.Concat(lands).Concat(permissions)
            .Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n) ?? throw new InvalidOperationException(n)))
            .Concat(Enumerable.Range(0, 40).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!)))
            .ToList();
        // Targets for the opponent's side: a creature (Solitude, Stomp), an
        // artifact and an enchantment (Wear // Tear fused).
        var theirs = new[] { "Grizzly Bears", "Ornithopter", "Propaganda" };
        var other = theirs.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n) ?? throw new InvalidOperationException(n)))
            .Concat(Enumerable.Range(0, 57).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!))).ToList();
        var facade = GameFacade.Create("Bot", "Other", deck, other, cardRepo: Repo);
        var self = facade.Alice;
        ICard Take(string name) => self.Zones.Library.GetCards().First(c => c.Name == name || name.StartsWith(c.Name + " // ", StringComparison.Ordinal));
        foreach (var n in lands) facade.Place(self, Take(n), ZoneType.Battlefield);
        foreach (var n in theirs)
            facade.Place(facade.Bob, facade.Bob.Zones.Library.GetCards().First(c => c.Name == n), ZoneType.Battlefield);
        foreach (var n in names.Where(n => n is not ("Think Twice" or "Opt" or "Cling to Dust"))) facade.Place(self, Take(n), ZoneType.Hand);
        facade.Place(self, Take("Think Twice"), ZoneType.Graveyard);
        // CR 702.138a — escape: Cling to Dust in the graveyard with five other
        // cards there to exile (Think Twice and four Wastes).
        facade.Place(self, Take("Cling to Dust"), ZoneType.Graveyard);
        for (var i = 0; i < 4; i++) facade.Place(self, Take("Wastes"), ZoneType.Graveyard);
        var opt = (Card)Take("Opt");
        facade.Place(self, opt, ZoneType.Exile);
        opt.GrantRuntimeExileCast(self, ManaCost.Parse("U"));
        // CR 601.3 — permissions from outside the hand: Lurrus for the
        // creature in the graveyard, Bolas's Citadel for the top card.
        foreach (var n in new[] { "Lurrus of the Dream-Den", "Bolas's Citadel" })
            facade.Place(self, Take(n), ZoneType.Battlefield);
        facade.Place(self, Take("Savannah Lions"), ZoneType.Graveyard);
        var top = Take("Elvish Mystic");
        self.Zones.Library.RemoveCard(top);
        self.Zones.Library.InsertCardAt(0, top);

        // The cast dispatcher's spell definitions, as in a game: the engine
        // offers a spell only when it has rules for it and its targets exist.
        var stack = self.Game!.Services.Stack;
        var definitions = SpellDefinitionResolverFactory.Create(Repo, self.Game.Services)!;
        GameContext Context(Majik.Core.Players.Player active) =>
            new(self, new[] { self, facade.Bob }, active, turnNumber: 3,
                currentPhase: Majik.Core.StateMachine.StepStateType.PreCombatMain, stack: stack)
            {
                SpellDefinitions = (card, caster) => definitions(card, caster, stack),
            };
        facade.Bob.LoseLife(1); // CR 702.137a — spectacle: an opponent lost life this turn.
        var kinds = new HashSet<string>();
        // The game's own registries hold the standing permissions.
        using var scope = self.Game.EnterScope();
        // Its own main phase, and the opponent's (a pitch cost like Force of
        // Vigor's is offered only when it is not the caster's turn).
        var actions = LegalActionEnumerator.ForPriority(Context(self), self)
            .Concat(LegalActionEnumerator.ForPriority(Context(facade.Bob), self));
        foreach (var action in actions.OfType<PriorityAction.CastSpell>())
        {
            kinds.Add(action switch
            {
                { MdfcBackFace: true } => "BackFace",
                { AlternativeCost: EvokeAlternativeCost } => "Evoke",
                { AlternativeCost: ExileCastAlternativeCost } => "FromExile",
                { AlternativeCost: GraveyardCastAlternativeCost } => "FromGraveyard",
                { AlternativeCost: PayLifeEqualToManaValueAlternativeCost } => "FromLibraryTop",
                { AlternativeCost: FlashbackAlternativeCost } => "Flashback",
                { AlternativeCost: EscapeAlternativeCost } => "Escape",
                { AlternativeCost: Majik.Core.Costs.PrintedAlternativeCost } => "Alternative",
                { AlternativeCost: PitchAlternativeCost } => "Pitch",
                { AlternativeCost: AdventureAlternativeCost } => "Adventure",
                { AlternativeCost: SpectacleAlternativeCost } => "Spectacle",
                { AlternativeCost: SuspendAlternativeCost } => "Suspend",
                { AlternativeCost: SplitCardCastCost { Fused: true } } => "Fuse",
                { AlternativeCost: SplitCardCastCost } => "SplitHalf",
                { AlternativeCost: not null } => "Other:" + action.AlternativeCost.GetType().Name,
                { AdditionalCosts: { } extra } when extra.OfType<KickerAdditionalCost>().Any() => "Kicked",
                _ => "Normal",
            });
        }
        return kinds;
    }
}
