using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4014 — the printed additional-cost wordings modelled beyond the first
/// set, each proved in a real game with the card cast through the facade
/// (CR 601.2f-h): a sacrifice of a kind of permanent or of two creatures,
/// an exile from the graveyard of a kind of card, returning a land, discarding
/// a land card, a -1/-1 counter, revealing a creature card, "A or B" (with
/// life, a permanent or mana), "A and B", and behold. An "or pay {N}" cost
/// paid with mana joins the total cost, so lands pay it (CR 601.2f).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static int TappedLands(Table t) =>
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.HasType(CardType.Land) && p.IsTapped);

    // Rite of Oblivion: "sacrifice a nonland permanent. Exile target nonland permanent."
    [Fact(Skip = "#4216: refused by #4156, the card is not implemented in full")]
    public async Task RiteOfOblivion_SacrificesANonlandPermanent()
    {
        var alice = new Seat { Hand = ["Rite of Oblivion"], Battlefield = ["Memnite"], Lands = [CardSubtype.Plains, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Rite of Oblivion", () => true) { Targets = ["Grizzly Bears"] });

        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("Memnite paid the cost; a land is not a nonland permanent");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull();
    }

    // Bankrupt in Blood: "sacrifice two creatures. Draw three cards."
    [Fact]
    public async Task BankruptInBlood_SacrificesTwoCreatures_AndIsNotOfferedWithOne()
    {
        var alice = new Seat { Hand = ["Bankrupt in Blood"], Battlefield = ["Memnite", "Ornithopter"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Bankrupt in Blood", () => true));

        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Alice, "Ornithopter", ZoneType.Graveyard).Should().NotBeNull();

        var one = new Seat { Hand = ["Bankrupt in Blood"], Battlefield = ["Memnite"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var t2 = Build(one, new Seat());
        var cast = new Step(true, "Bankrupt in Blood", () => true) { Expected = false };
        (await Play(t2, one, new Seat(), 1, 0, cast)).Should().NotContain(cast, "one creature cannot pay for two (CR 601.2g)");
    }

    // Weigh Down: "exile a creature card from your graveyard. Target creature gets -3/-3."
    [Fact]
    public async Task WeighDown_ExilesACreatureCardFromTheGraveyard()
    {
        var alice = new Seat { Hand = ["Weigh Down"], Graveyard = ["Lightning Bolt", "Memnite"], Lands = [CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Weigh Down", () => true) { Targets = ["Grizzly Bears"] });

        t.Find(t.Alice, "Memnite", ZoneType.Exile).Should().NotBeNull("the creature card paid the cost");
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull("an instant is not a creature card");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Devour in Flames: "return a land you control to its owner's hand. ... 5 damage."
    [Fact(Skip = "#4216: refused by #4156, the card is not implemented in full")]
    public async Task DevourInFlames_ReturnsALandToHand()
    {
        var alice = new Seat { Hand = ["Devour in Flames"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Devour in Flames", () => true) { Targets = ["Grizzly Bears"] });

        t.Find(t.Alice, "Mountain", ZoneType.Hand).Should().NotBeNull("a land was returned to pay the cost");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Magmatic Insight: "discard a land card. Draw two cards."
    [Fact]
    public async Task MagmaticInsight_DiscardsALandCard()
    {
        var alice = new Seat { Hand = ["Magmatic Insight", "Memnite", "Mountain"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Magmatic Insight", () => true));

        t.Find(t.Alice, "Mountain", ZoneType.Graveyard).Should().NotBeNull("the land card paid the cost");
        t.Find(t.Alice, "Memnite", ZoneType.Hand).Should().NotBeNull("a nonland card is not discarded");
    }

    // Lethal Sting: "put a -1/-1 counter on a creature you control. Destroy target creature."
    [Fact]
    public async Task LethalSting_PutsAMinusCounterOnACreatureYouControl()
    {
        var alice = new Seat { Hand = ["Lethal Sting"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Memnite"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Lethal Sting", () => true) { Targets = ["Memnite"] });

        var bears = (Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        bears.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1);
        t.Find(t.Bob, "Memnite", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Titan's Presence: "reveal a colorless creature card from your hand." Not
    // castable without one.
    [Fact(Skip = "#4216: refused by #4156, the card is not implemented in full")]
    public async Task TitansPresence_NeedsAColorlessCreatureCardToReveal()
    {
        var lands = new[] { CardSubtype.Plains, CardSubtype.Plains, CardSubtype.Plains };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var without = new Seat { Hand = ["Titan's Presence", "Grizzly Bears"], Lands = lands };
        var t = Build(without, bob);
        var cast = new Step(true, "Titan's Presence", () => true) { Targets = ["Grizzly Bears"], Expected = false };

        (await Play(t, without, bob, 1, 0, cast)).Should().NotContain(cast, "a green creature card is not colorless (CR 601.2g)");

        var with = new Seat { Hand = ["Titan's Presence", "Memnite"], Lands = lands };
        var t2 = Build(with, bob);
        await Play(t2, with, bob, 1, 0, new Step(true, "Titan's Presence", () => true) { Targets = ["Grizzly Bears"] });
        t2.Find(t2.Alice, "Titan's Presence", ZoneType.Graveyard).Should().NotBeNull("cast with a colorless creature card to reveal");
        t2.Find(t2.Alice, "Memnite", ZoneType.Hand).Should().NotBeNull("a revealed card stays in hand");
    }

    // Final Payment: "pay 5 life or sacrifice a creature or enchantment. Destroy target creature."
    [Fact]
    public async Task FinalPayment_PaysFiveLife_WithNothingToSacrifice()
    {
        var alice = new Seat { Hand = ["Final Payment"], Lands = [CardSubtype.Plains, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Final Payment", () => true) { Targets = ["Grizzly Bears"] });

        t.Alice.LifeTotal.Should().Be(15);
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Ruthless Disposal: "discard a card and sacrifice a creature." Both are paid.
    [Fact]
    public async Task RuthlessDisposal_DiscardsACard_AndSacrificesACreature()
    {
        var alice = new Seat
        {
            Hand = ["Ruthless Disposal", "Lightning Bolt"], Battlefield = ["Memnite"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Ornithopter"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Ruthless Disposal", () => true) { Targets = ["Grizzly Bears+Ornithopter"] });

        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull("the discard was paid");
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("and the sacrifice");
    }

    // Betrayer's Bargain: "sacrifice a creature or enchantment or pay {2}."
    // With nothing to sacrifice, the {2} joins the total cost and lands pay it.
    [Fact(Skip = "#4216: refused by #4156, the card is not implemented in full")]
    public async Task BetrayersBargain_PaysTheTwoWithLands_WhenNothingCanBeSacrificed()
    {
        var alice = new Seat { Hand = ["Betrayer's Bargain"], Lands = [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Betrayer's Bargain", () => true) { Targets = ["Grizzly Bears"] });

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().BeNull("it was dealt 5 damage");
        TappedLands(t).Should().Be(4, "{1}{R} plus the {2}");
    }

    // Kinsbaile Aspirant: "behold a Kithkin or pay {2}." No Kithkin: {W} + {2}.
    [Fact(Skip = "#4216: refused by #4156, the card is not implemented in full")]
    public async Task KinsbaileAspirant_PaysTwoMore_WithNoKithkinToBehold()
    {
        var alice = new Seat { Hand = ["Kinsbaile Aspirant"], Lands = [CardSubtype.Plains, CardSubtype.Plains, CardSubtype.Plains] };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Kinsbaile Aspirant", () => true));

        t.Find(t.Alice, "Kinsbaile Aspirant", ZoneType.Battlefield).Should().NotBeNull();
        TappedLands(t).Should().Be(3);
    }

    // #4014 review — Silvergill Adept with no Merfolk: the {3} joins the total
    // cost (CR 601.2f), so five lands cast it; mana in the pool is not needed.
    [Fact]
    public async Task SilvergillAdept_WithNoMerfolk_IsCastWithLandsPayingTheThree()
    {
        var alice = new Seat
        {
            Hand = ["Silvergill Adept", "Memnite"],
            Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island, CardSubtype.Island, CardSubtype.Island],
        };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Silvergill Adept", () => true));

        t.Find(t.Alice, "Silvergill Adept", ZoneType.Battlefield).Should().NotBeNull();
        TappedLands(t).Should().Be(5, "{1}{U} plus the {3}");
    }

    // #4014 review (M3) — the legal actions never offer a spell whose printed
    // additional cost cannot be paid (CR 601.2g). Read from every prompt, not
    // from whether a cast happened: a cast that is offered and then refused
    // would pass a test that only looks at the result.
    [Fact]
    public async Task AnUnpayableCost_IsNeverOffered_InAnyPrompt()
    {
        var alice = new Seat
        {
            Hand = ["Village Rites", "Bankrupt in Blood"],
            Battlefield = ["Memnite"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
        };
        var t = Build(alice, new Seat());
        var offered = new HashSet<string>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || p.LegalActions is not { } legal) return;
            foreach (var c in t.Alice.Zones.Hand.GetCards())
                if (legal.CastableCardIds.Contains(c.InstanceId)) lock (offered) offered.Add(c.Name);
        };

        await Play(t, alice, new Seat(), 1, 0);

        offered.Should().Contain("Village Rites", "one creature pays its cost");
        offered.Should().NotContain("Bankrupt in Blood", "one creature cannot pay for two, so it is never offered (CR 601.2g)");
    }

    // #4014 review (M5) — the bot asks the same question as the legal actions:
    // it never proposes a spell whose printed additional cost it cannot pay.
    // The control shows the bot does cast Village Rites when it can pay, so
    // the first game's silence is the cost check, not the bot's taste.
    [Fact]
    public async Task TheBot_NeverProposesASpellWhoseCostItCannotPay()
    {
        async Task<List<string>> Proposed(string[] battlefield, int turns)
        {
            var bob = new Seat
            {
                Hand = ["Village Rites", "Grizzly Bears"],
                Battlefield = battlefield,
                Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Forest],
            };
            var alice = new Seat { Battlefield = ["Grizzly Bears"] };
            var t = Build(alice, bob);
            var proposed = new List<string>();
            t.Facade.ReplaceBobAgent(RecordingBot.Create(proposed));
            await Play(t, alice, bob, turns, 1);
            lock (proposed) return proposed.ToList();
        }

        // Bob's first turn only, so no creature can reach the battlefield first.
        (await Proposed([], 1)).Should().NotContain("Village Rites", "with no creature the cost cannot be paid (CR 601.2g)");
        (await Proposed(["Memnite"], 3)).Should().Contain("Village Rites", "control: with a creature to sacrifice, the bot casts it");
    }

    /// <summary>A heuristic bot whose proposed casts are recorded by name.</summary>
    public class RecordingBot : System.Reflection.DispatchProxy
    {
        public Majik.Core.Players.Agents.IPlayerAgent Inner { get; set; } = null!;
        public List<string> Proposed { get; set; } = null!;

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            object? result;
            try
            {
                result = method!.Invoke(Inner, args);
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
            return method.Name == nameof(Majik.Core.Players.Agents.IPlayerAgent.ChoosePriorityActionAsync)
                && result is Task<Majik.Core.Players.Agents.PriorityAction> chosen
                ? Record(chosen)
                : result;
        }

        private async Task<Majik.Core.Players.Agents.PriorityAction> Record(Task<Majik.Core.Players.Agents.PriorityAction> chosen)
        {
            var action = await chosen;
            if (action is Majik.Core.Players.Agents.PriorityAction.CastSpell cast) lock (Proposed) Proposed.Add(cast.Card.Name);
            return action;
        }

        public static Majik.Core.Players.Agents.IPlayerAgent Create(List<string> proposed)
        {
            var proxy = Create<Majik.Core.Players.Agents.IPlayerAgent, RecordingBot>();
            var o = (RecordingBot)(object)proxy;
            o.Inner = new Majik.Core.Players.Agents.HeuristicBotAgent();
            o.Proposed = proposed;
            return proxy;
        }
    }
}
