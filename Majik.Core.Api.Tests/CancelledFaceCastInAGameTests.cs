using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Definitions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Issue 4416 — CR 601.2 / 732.1: a cast that is cancelled or found illegal is
/// reversed. The same card is back where it was, at the same position, front
/// face up. CR 712.8a — a modal double-faced card played or cast as its back
/// face is the double-faced card again in any zone but the stack and the
/// battlefield.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private const string Birgi = "Birgi, God of Storytelling";
    private const string Harnfel = "Harnfel, Horn of Bounty";

    /// <summary>The caster's hand at the priority prompt the cast was made from
    /// and at the next one.</summary>
    private sealed class HandAroundCast
    {
        public List<ICard> Before { get; private set; } = [];
        public List<ICard>? After { get; private set; }

        public void Watch(Table t, Func<bool> castBegan) => t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || !p.ExpectedKinds.Contains(nameof(Majik.Core.Api.Commands.PassPriorityCommand))) return;
            if (!castBegan()) Before = t.Alice.Zones.Hand.GetCards().ToList();
            else After ??= t.Alice.Zones.Hand.GetCards().ToList();
        };

        public void ShouldBeRestored(ICard card, string name)
        {
            After.Should().NotBeNull("the caster got priority again");
            Before.Should().Contain(card);
            After.Should().Equal(Before, "CR 732.1 — the same cards, in the same order");
            card.Zone.Should().Be(ZoneType.Hand);
            card.Name.Should().Be(name);
            ((Card)card).CastFace.Should().BeNull();
        }
    }

    private static bool Asked(Table t, string kind)
    {
        lock (t.Kinds) return t.Kinds.Contains($"A:{kind}");
    }

    private static HandAroundCast WatchHand(Table t, string castPromptKind)
    {
        var hand = new HandAroundCast();
        hand.Watch(t, () => Asked(t, castPromptKind));
        return hand;
    }

    private static void NothingWasPaid(Table t) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was paid");

    private static IEnumerable<ICard> EverywhereOf(Player p) =>
        new[] { ZoneType.Hand, ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Stack }
            .SelectMany(z => p.Zones.GetZone(z).GetCards());

    [Fact]
    public async Task ACancelledBackFaceCast_AtTheManaPrompt_LeavesTheSameFrontCardInHand()
    {
        var alice = new Seat { Hand = ["Mind Stone", Birgi, "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 5), CancelFirstMana = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var birgi = t.Find(t.Alice, Birgi, ZoneType.Hand)!;
        var hand = WatchHand(t, nameof(Majik.Core.Api.Commands.ChooseManaCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, Birgi, () => true) { OptionKind = "BackFace", Expected = false });

        hand.ShouldBeRestored(birgi, Birgi);
        EverywhereOf(t.Alice).Should().NotContain(c => c.Name == Harnfel);
        NothingWasPaid(t);
        t.Cast.Should().BeEmpty();
    }

    /// <summary>A modal double-faced card whose back face is a targeted
    /// instant: no shipped back face has targets, so the test builds one on the
    /// real face machinery.</summary>
    private static ICard WithATargetedBackFace(Table t, string front)
    {
        var card = (Card)t.Find(t.Alice, front, ZoneType.Hand)!;
        card.MdfcState = new MdfcState(front, "Test Zap", MdfcFace.Spell("Test Zap", "{R}",
            _ => new Instant("Test Zap", "{R}"),
            (_, _, _, _) => new SpellDefinition(
                Array.Empty<string>(), false,
                new[] { new TargetRequest("target player", 1, 1, new object[] { t.Alice, t.Bob }) },
                _ => Array.Empty<Majik.Core.Abilities.IEffect>())));
        return card;
    }

    [Fact]
    public async Task ACancelledBackFaceCast_AtTargets_LeavesTheSameFrontCardInHand()
    {
        var alice = new Seat { Hand = ["Mind Stone", "Grizzly Bears", "Ornithopter"], Lands = Lands(CardSubtype.Mountain, 1), CancelFirstTargets = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bears = WithATargetedBackFace(t, "Grizzly Bears");
        var hand = WatchHand(t, nameof(Majik.Core.Api.Commands.ChooseTargetsCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, "Grizzly Bears", () => true) { OptionKind = "BackFace", Expected = false });

        hand.ShouldBeRestored(bears, "Grizzly Bears");
        EverywhereOf(t.Alice).Should().NotContain(c => c.Name == "Test Zap");
        NothingWasPaid(t);
        t.Cast.Should().BeEmpty();
    }

    // CR 601.2h / 732.1 — Birgi's back face costs {4}{R}: with three Mountains
    // the payment fails and the cast is reversed. The cast names no option, so
    // the face is chosen at the face prompt (CR 712.3).
    [Fact]
    public async Task ABackFaceCast_WhosePaymentFails_LeavesTheSameFrontCardInHand()
    {
        var alice = new Seat { Hand = ["Mind Stone", Birgi, "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 3), AutoPayNothing = true, Picks = [Harnfel + " {4}{R}"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var birgi = t.Find(t.Alice, Birgi, ZoneType.Hand)!;
        var hand = WatchHand(t, nameof(Majik.Core.Api.Commands.ChooseManaCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, Birgi, () => true) { Expected = false });

        Asked(t, nameof(Majik.Core.Api.Commands.ChooseManaCommand)).Should().BeTrue();
        hand.ShouldBeRestored(birgi, Birgi);
        EverywhereOf(t.Alice).Should().NotContain(c => c.Name == Harnfel);
        NothingWasPaid(t);
    }

    // CR 715.3 — an adventure is the same card read as the other face.
    [Fact]
    public async Task ACancelledAdventureCast_LeavesTheSameCardInItsPlaceInHand()
    {
        var alice = new Seat { Hand = ["Mind Stone", "Bonecrusher Giant", "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 2), CancelFirstTargets = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var giant = t.Find(t.Alice, "Bonecrusher Giant", ZoneType.Hand)!;
        var hand = WatchHand(t, nameof(Majik.Core.Api.Commands.ChooseTargetsCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, "Bonecrusher Giant", () => true) { OptionKind = "Adventure", Expected = false });

        hand.ShouldBeRestored(giant, "Bonecrusher Giant");
        NothingWasPaid(t);
        t.Bob.LifeTotal.Should().Be(20);
    }

    // CR 709.3 — a split card's half.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledSplitHalfCast_LeavesTheSameCardInItsPlaceInHand(bool atTargets)
    {
        var alice = new Seat
        {
            Hand = ["Mind Stone", "Fire // Ice", "Grizzly Bears"], Lands = Lands(CardSubtype.Island, 2).Concat(Lands(CardSubtype.Mountain, 1)).ToArray(),
            CancelFirstTargets = atTargets, CancelFirstMana = !atTargets,
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var split = t.Find(t.Alice, "Fire // Ice", ZoneType.Hand)!;
        var hand = WatchHand(t, atTargets ? nameof(Majik.Core.Api.Commands.ChooseTargetsCommand) : nameof(Majik.Core.Api.Commands.ChooseManaCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, "Fire // Ice", () => true) { OptionKind = "SplitHalf", OptionId = "split-right", Targets = ["Grizzly Bears"], Expected = false });

        hand.ShouldBeRestored(split, "Fire // Ice");
        NothingWasPaid(t);
    }

    // ── CR 712.8a: the back face leaving the stack or the battlefield ──

    [Fact]
    public async Task ACounteredBackFaceSpell_IsTheFrontCardInTheGraveyard()
    {
        var alice = new Seat { Hand = [Birgi], Lands = Lands(CardSubtype.Mountain, 5) };
        var bob = new Seat { Hand = ["Counterspell"], Lands = Lands(CardSubtype.Island, 2) };
        var t = Build(alice, bob);
        var birgi = t.Find(t.Alice, Birgi, ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, Birgi, () => true) { OptionKind = "BackFace", CastName = Harnfel },
            new Step(false, "Counterspell", () => t.Alice.Zones.Stack.GetCards().Any()) { Targets = [Harnfel] });

        t.Alice.Zones.Graveyard.GetCards().Should().Contain(birgi);
        EverywhereOf(t.Alice).Should().NotContain(c => c.Name == Harnfel);
        birgi.Zone.Should().Be(ZoneType.Graveyard);
        birgi.Name.Should().Be(Birgi);
    }

    [Theory]
    [InlineData("Disenchant", ZoneType.Graveyard)]
    [InlineData("Boomerang", ZoneType.Hand)]
    public async Task ABackFacePermanent_ThatLeavesTheBattlefield_IsTheFrontCardAgain(string removal, ZoneType to)
    {
        var alice = new Seat { Hand = [Birgi], Lands = Lands(CardSubtype.Mountain, 5) };
        var bob = new Seat
        {
            Hand = [removal],
            Lands = Lands(CardSubtype.Island, 2).Concat(Lands(CardSubtype.Plains, 2)).ToArray(),
        };
        var t = Build(alice, bob);
        var birgi = t.Find(t.Alice, Birgi, ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, Birgi, () => true) { OptionKind = "BackFace", CastName = Harnfel },
            new Step(false, removal, () => t.Find(t.Alice, Harnfel, ZoneType.Battlefield) is not null) { Targets = [Harnfel] });

        t.Alice.Zones.GetZone(to).GetCards().Should().Contain(birgi);
        birgi.Zone.Should().Be(to);
        birgi.Name.Should().Be(Birgi);
        EverywhereOf(t.Alice).Should().NotContain(c => c.Name == Harnfel);
    }

    [Fact]
    public async Task ABackFaceLand_ReturnedToHand_IsTheFrontCard_AndCanBeCastAsEitherFaceAgain()
    {
        var alice = new Seat { Hand = ["Sink into Stupor"], No = ["life"] };
        var bob = new Seat { Hand = ["Boomerang"], Lands = Lands(CardSubtype.Island, 2) };
        var t = Build(alice, bob);
        var sink = t.Find(t.Alice, "Sink into Stupor", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sink into Stupor", () => true) { OptionKind = "BackFace", Expected = false },
            new Step(false, "Boomerang", () => t.Find(t.Alice, "Soporific Springs", ZoneType.Battlefield) is not null)
                { Targets = ["Soporific Springs"] });

        t.Alice.Zones.Hand.GetCards().Should().Contain(sink);
        ((Card)sink).MdfcState!.CanCastEitherFace.Should().BeTrue();
        EverywhereOf(t.Alice).Should().NotContain(c => c.Name == "Soporific Springs");
    }

    [Fact]
    public async Task CancellingAConvertedCastRestoresTheFrontFaceAndHandPosition()
    {
        const string frontName = "Fixture Robot";
        var alice = new Seat { Hand = ["Mind Stone", "Grizzly Bears"], Lands = Lands(CardSubtype.Island, 2), CancelFirstMana = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var front = CardDefinition.Creature(frontName, "{8}", 2, 2).Build().Faces[0].Printed
            with { OracleText = "More Than Meets the Eye {2}" };
        var back = CardDefinition.Artifact("Fixture Vehicle", "").Build().Faces[0];
        var print = new CardDefinition($"{frontName} // Fixture Vehicle", Layout.Transform,
            Seq.Of(new FaceDef(front, Seq<Majik.Core.Layers.AbilityDef>.Empty), back));
        var card = (Permanent)DefinitionBuild.Build(print, t.Alice);
        t.Facade.Game.Place(t.Alice, card, ZoneType.Hand);
        var hand = WatchHand(t, nameof(Majik.Core.Api.Commands.ChooseManaCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, frontName, () => true)
            { OptionKind = "Alternative", OptionId = "cast-converted", Expected = false });

        Asked(t, nameof(Majik.Core.Api.Commands.ChooseManaCommand)).Should().BeTrue();
        hand.ShouldBeRestored(card, frontName);
        card.MdfcState!.IsBackFace.Should().BeFalse();
        NothingWasPaid(t);
        t.Cast.Should().BeEmpty();
    }

    // CR 732.1, 310.11b: backing out while a tax on the free cast is paid leaves the card in
    // exile as its front face, with nothing spent and no later chance to cast it.
    [Fact]
    public async Task CancellingADefeatedSiegesCastLeavesTheCardInExile()
    {
        using var game = new Majik.TestSupport.TestGame();
        var siege = (Battle)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
        game.Place(game.Bob, "Thalia, Guardian of Thraben");
        var petal = game.Place(game.Alice, "Lotus Petal");
        var asked = 0;
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueMana(_ =>
        {
            asked++;
            return Majik.Core.Payments.PaymentAnswer.Cancelled;
        });
        var casts = game.Record<Majik.Core.Domain.DomainEvents.SpellCastEvent>();

        using (game.Game.EnterScope())
            Majik.Core.Services.CountersService.RemoveAll(siege, Majik.Core.Counters.CounterType.Defense);
        await game.ResolveAsync();

        asked.Should().Be(1);
        casts.Should().BeEmpty();
        siege.Zone.Should().Be(ZoneType.Exile);
        siege.Name.Should().Be("Invasion of Gobakhan");
        siege.CastFace.Should().BeNull();
        petal.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Stack.Count.Should().Be(0);
    }

    // ── Guard over every face-choosing cast path ──

    /// <summary>Every way the engine casts a card as something other than its
    /// printed self, and the test that cancels it. A new <see cref="IFaceCastCost"/>
    /// or <see cref="MdfcFace"/> kind needs a cancel test and a row here.</summary>
    [Fact]
    public void EveryFaceCastCost_HasACancelledCastTest()
    {
        var covered = new Dictionary<Type, string>
        {
            [typeof(AdventureAlternativeCost)] = nameof(ACancelledAdventureCast_LeavesTheSameCardInItsPlaceInHand),
            [typeof(SplitCardCastCost)] = nameof(ACancelledSplitHalfCast_LeavesTheSameCardInItsPlaceInHand),
            [typeof(RoomDoorCastCost)] = nameof(FaceActionGameTests.CancellingARoomCastRestoresItsTwoDoorOffer),
            [typeof(CastConvertedCost)] = nameof(CancellingAConvertedCastRestoresTheFrontFaceAndHandPosition),
            // Internal: a defeated Siege's back (CR 310.11b).
            [typeof(AdventureAlternativeCost).Assembly.GetType("Majik.Core.Costs.CastTransformedCost", throwOnError: true)!]
                = nameof(CancellingADefeatedSiegesCastLeavesTheCardInExile),
        };
        typeof(IFaceCastCost).Assembly.GetTypes()
            .Where(type => typeof(IFaceCastCost).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false })
            .Should().BeEquivalentTo(covered.Keys);
        typeof(MdfcFace).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(MdfcFace)).Select(m => m.Name)
            .Should().BeEquivalentTo(new[] { nameof(MdfcFace.Land), nameof(MdfcFace.Permanent), nameof(MdfcFace.Spell) });
    }

    /// <summary>Every implemented card with a castable back face, built as a
    /// deck builds it.</summary>
    public static TheoryData<string> CardsWithACastableBackFace()
    {
        var facade = GameFacade.Create("Alice", "Bob", [], [], cardRepo: Repo);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in Majik.Core.CardData.ImplementedCardNames.All)
        {
            if (Repo.GetByName(name) is not { TypeLine: { } typeLine } entity || !typeLine.Contains("//")) continue;
            if (BuiltAsInADeck(facade, entity) is Card { MdfcState.CanCastEitherFace: true } card) names.Add(card.Name);
        }
        var data = new TheoryData<string>();
        foreach (var name in names) data.Add(name);
        return data;
    }

    private static ICard BuiltAsInADeck(GameFacade facade, Majik.Core.CardData.CardEntity entity) =>
        DeckCardBuilder.BuildFromShell(DeckCardShellBuilder.Build(entity), facade.Alice, Repo,
            facade.Replacements, facade.ContinuousEffects, routeThroughNamedFactories: true);

    // The back face stands in for the card only on the stack and the
    // battlefield (CR 712.8a), and a reversed attempt gives the card back.
    [Theory]
    [MemberData(nameof(CardsWithACastableBackFace))]
    public async Task EveryBackFace_CancelledOrRemoved_IsTheSameFrontCard(string front)
    {
        var built = BuiltAsInADeck(GameFacade.Create("Alice", "Bob", [], [], cardRepo: Repo), Repo.GetByName(front)!);
        var land = ((Card)built).MdfcState!.CastableBackFace!.IsLand;
        var alice = new Seat
        {
            Hand = ["Mind Stone", front, "Ornithopter"], No = ["life"], CancelFirstMana = !land,
            Lands = land ? [] : Lands(CardSubtype.Mountain, 8),
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var card = (Card)t.Find(t.Alice, front, ZoneType.Hand)!;
        var hand = WatchHand(t, nameof(Majik.Core.Api.Commands.ChooseManaCommand));

        await Play(t, alice, bob, 1, 0, new Step(true, front, () => true) { OptionKind = "BackFace", Expected = false });

        if (!land)
        {
            hand.ShouldBeRestored(card, card.PrintedName);
            return;
        }
        var face = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Single();
        t.Facade.Zones.MoveCard(face, ZoneType.Battlefield, ZoneType.Graveyard);
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(card).And.NotContain(face);
        card.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
    }
}
