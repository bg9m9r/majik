using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3952 — a cost asked while a spell or ability resolves, in real games with
/// deck-built cards that are cast: the payer may pay by tapping their lands
/// then (CR 605.3a), is asked only when they can pay (CR 118.3), sees what
/// happens otherwise, and then gets the usual mana prompt. Before the fix such
/// a cost could only be paid from mana already floating, so a player with
/// untapped lands was never asked: Mana Leak always countered.
/// </summary>
public sealed class ResolutionPaymentInAGameTests
{
    private sealed record Outcome(LiveTable T, List<PromptDto> YesNo, List<PromptDto> ManaAfterYesNo);

    /// <summary>
    /// Alice casts <paramref name="spell"/> on her turn 1; Bob answers with
    /// <paramref name="counter"/> targeting it.
    /// </summary>
    private static async Task<Outcome> Countered(
        string spell, string[] aliceLands, string counter, string[] bobLands, bool pay,
        Func<LiveTable, Guid?>? spellTarget = null, Func<LiveTable, PromptDto, GameCommand?>? mana = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [spell], Battlefield: aliceLands),
            new Seat(Hand: [counter], Battlefield: bobLands));
        t.YesNoAnswer = pay;
        if (mana is not null) t.ManaAnswer = p => mana(t, p);
        var cast = false;
        var countered = false;
        await t.RunAsync(
            alice: _ =>
            {
                if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                if (spellTarget?.Invoke(t) is { } target) t.PreferTargets.Add(target);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, spell));
            },
            bob: _ =>
            {
                if (countered || !t.AliceTurn || t.StackCount != 1) return null;
                countered = true;
                t.PreferTargets.Clear();
                if (t.Facade.LiveStack.TopEntryId is { } top) t.PreferTargets.Add(top);
                return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, counter));
            });
        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        countered.Should().BeTrue($"Bob cast {counter}");
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == counter, $"{counter} resolved");
        return Read(t);
    }

    private static Outcome Read(LiveTable t)
    {
        var prompts = t.Prompts.ToList();
        var yesNo = prompts.Where(p => p.YesNoView is not null).ToList();
        var manaAfter = new List<PromptDto>();
        foreach (var q in yesNo)
        {
            var next = prompts.Skip(prompts.IndexOf(q) + 1).FirstOrDefault(p => p.PlayerId == q.PlayerId);
            if (next?.ManaPayment is not null) manaAfter.Add(next);
        }
        return new Outcome(t, yesNo, manaAfter);
    }

    private static int Tapped(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);

    [Fact]
    public async Task ManaLeak_TargetsControllerWithThreeUntappedLands_IsAsked_Pays_AndTheSpellResolves()
    {
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes", "Wastes", "Wastes"],
            "Mana Leak", ["Island", "Island"], pay: true);

        var q = o.YesNo.Should().ContainSingle("Alice, the target's controller, is asked once (CR 118.3)").Subject;
        q.PlayerId.Should().Be(o.T.Alice.Id, "the spell's controller decides, not Mana Leak's");
        q.YesNoView!.Question.Should().Contain("Mana Leak").And.Contain("{3}").And.Contain("Grizzly Bears is countered",
            "the question says what happens otherwise (#3948)");
        o.ManaAfterYesNo.Should().ContainSingle("a yes is followed by the mana prompt")
            .Which.ManaPayment!.SourceName.Should().Be("Mana Leak");
        o.T.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "she paid, so it resolved");
        Tapped(o.T.Alice).Should().Be(5, "two lands for Grizzly Bears and three for Mana Leak's {3} (CR 605.3a)");
    }

    [Fact]
    public async Task ManaLeak_WithOnlyTwoUntappedLands_IsNotAsked_AndCounters()
    {
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes", "Wastes"],
            "Mana Leak", ["Island", "Island"], pay: true);

        o.YesNo.Should().BeEmpty("two lands cannot pay {3}: there is nothing to ask (CR 118.3)");
        o.T.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "it was countered");
        Tapped(o.T.Alice).Should().Be(2, "nothing was tapped for a payment that was not made");
    }

    [Fact]
    public async Task ManaLeak_Declined_Counters_AndTapsNothing()
    {
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes", "Wastes", "Wastes"],
            "Mana Leak", ["Island", "Island"], pay: false);

        o.YesNo.Should().ContainSingle();
        o.ManaAfterYesNo.Should().BeEmpty("no mana prompt follows a no");
        o.T.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        Tapped(o.T.Alice).Should().Be(2);
    }

    [Fact]
    public async Task ManaLeak_CancelOnTheManaPrompt_MeansNotPaid()
    {
        var aliceManaPrompts = 0;
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes", "Wastes", "Wastes"],
            "Mana Leak", ["Island", "Island"], pay: true,
            mana: (t, p) =>
            {
                // Alice's first mana prompt pays Grizzly Bears; Mana Leak's is cancelled.
                if (p.PlayerId != t.Alice.Id || p.ManaPayment?.SourceName != "Mana Leak") return null;
                aliceManaPrompts++;
                return new CancelCastCommand();
            });
        var table = o.T;

        aliceManaPrompts.Should().Be(1);
        table.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "Cancel means not paid");
        Tapped(table.Alice).Should().Be(2);
    }

    [Fact]
    public async Task Censor_IsPaidFromALand()
    {
        // Daze is not in the card pool (not Modern-legal); Censor is the same {1} tax.
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes"],
            "Censor", ["Island", "Wastes"], pay: true);

        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("Censor").And.Contain("{1}");
        o.T.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        Tapped(o.T.Alice).Should().Be(3);
    }

    [Fact]
    public async Task SpellPierce_OnANoncreatureSpell_IsPaidFromLands()
    {
        var o = await Countered("Shock", ["Mountain", "Wastes", "Wastes"],
            "Spell Pierce", ["Island"], pay: true, spellTarget: t => t.Bob.Id);

        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("Spell Pierce").And.Contain("{2}")
            .And.Contain("Shock is countered");
        o.T.Bob.LifeTotal.Should().Be(18, "Shock resolved");
        Tapped(o.T.Alice).Should().Be(3);
    }

    [Fact]
    public async Task ManaWithASpendRestriction_DoesNotCount_SoTheCostIsNotOffered()
    {
        // Ancient Ziggurat's mana may be spent only on creature spells (CR 106.4):
        // Grizzly Bears is paid with the two Forests, leaving Ziggurat and two
        // Wastes untapped, which cannot pay Mana Leak's {3}.
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Ancient Ziggurat", "Wastes", "Wastes"],
            "Mana Leak", ["Island", "Island"], pay: true,
            mana: (t, p) => p.ManaPayment?.SourceName == "Grizzly Bears"
                ? new ChooseManaCommand(t.Alice.Zones.Battlefield.GetCards()
                    .Where(c => c.Name == "Forest").Select(c => c.InstanceId).ToList())
                : null);

        o.YesNo.Should().BeEmpty("the restricted mana cannot pay this cost, so it is not offered (CR 106.4, 118.3)");
        o.T.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
    }

    /// <summary>Alice casts Shock at Bob's warded creature (placed, so its ward
    /// trigger is bound) on her turn 1.</summary>
    private static async Task<Outcome> ShockAWardedCreature(string warded, string[] aliceLands, bool pay)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Shock"], Battlefield: aliceLands), new Seat(Battlefield: [warded]));
        t.YesNoAnswer = pay;
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, warded).InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"))));
        t.Problems.Should().BeEmpty();
        return Read(t);
    }

    [Fact]
    public async Task Ward_IsPaidFromLands_AndTheSpellResolves()
    {
        var o = await ShockAWardedCreature("Patchwork Automaton", ["Mountain", "Wastes", "Wastes"], pay: true);

        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("{2}").And.Contain("Shock is countered");
        o.T.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Patchwork Automaton",
            "ward {2} was paid from her lands, so Shock resolved (CR 702.21a, 605.3a)");
        Tapped(o.T.Alice).Should().Be(3);
    }

    [Fact]
    public async Task Ward_Unpaid_CountersTheSpell()
    {
        var o = await ShockAWardedCreature("Patchwork Automaton", ["Mountain", "Wastes", "Wastes"], pay: false);

        o.YesNo.Should().ContainSingle();
        o.T.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Patchwork Automaton", "Shock was countered");
    }

    [Fact]
    public async Task AWardThatCostsLife_IsAskedAndPaidThroughTheSamePayment()
    {
        var o = await ShockAWardedCreature("Sedgemoor Witch", ["Mountain"], pay: true);

        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("3 life");
        o.ManaAfterYesNo.Should().BeEmpty("there is no mana to pay");
        o.T.Alice.LifeTotal.Should().Be(17, "she paid 3 life for ward");
        o.T.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Sedgemoor Witch", "Shock resolved");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Echo_IsPaidFromLandsAtTheNextUpkeep_OrThePermanentIsSacrificed(bool pay)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Mogg War Marshal"], Battlefield: ["Mountain", "Mountain"], Library: ["Wastes", "Wastes"]),
            new Seat());
        t.YesNoAnswer = pay;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Mogg War Marshal"))), maxTurns: 3);
        t.Problems.Should().BeEmpty();
        var o = Read(t);

        o.YesNo.Should().ContainSingle(q => q.YesNoView!.Question.Contains("{1}{R}"), "echo asks at her next upkeep (CR 702.30a)")
            .Which.YesNoView!.Question.Should().Contain("sacrifice Mogg War Marshal");
        if (pay)
        {
            t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Mogg War Marshal", "echo was paid from her Mountains");
        }
        else
        {
            t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Mogg War Marshal");
            t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Mogg War Marshal");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SacrificeUnlessYouPay_IsPaidFromAnotherLand(bool pay)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Rupture Spire"], Battlefield: ["Wastes"]), new Seat());
        t.YesNoAnswer = pay;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(t.In(t.Alice, ZoneType.Hand, "Rupture Spire").InstanceId)));
        t.Problems.Should().BeEmpty();
        var o = Read(t);

        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("{1}").And.Contain("sacrifice Rupture Spire");
        if (pay) t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Rupture Spire");
        else t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Rupture Spire");
    }

    /// <summary>The client's bot (<see cref="Majik.Bot.BotSeat"/>) plays Alice:
    /// when Bob's Mana Leak targets her creature spell and she has the lands,
    /// she pays on its merits and the creature resolves.</summary>
    [Fact]
    public async Task TheClientsBot_PaysForManaLeak_WhenItCan()
    {
        // The bot draws its opening seven from this library and keeps it (two
        // lands, five creatures); a filler of Wastes would make it mulligan.
        var t = LiveTable.Create(
            new Seat(Library: ["Grizzly Bears", "Grizzly Bears", "Grizzly Bears", "Grizzly Bears", "Grizzly Bears", "Forest", "Forest"],
                Battlefield: ["Forest", "Forest", "Wastes", "Wastes", "Wastes"], Wastes: 0),
            new Seat(Hand: ["Mana Leak"], Battlefield: ["Island", "Island"]));
        t.Facade.ReplaceAliceAgent(Majik.Bot.BotSeat.Create(t.Alice, "Burn", seed: 1));
        var leaked = false;
        await t.RunAsync(
            alice: _ => null,
            bob: _ =>
            {
                if (leaked || !t.AliceTurn || t.StackCount != 1) return null;
                leaked = true;
                if (t.Facade.LiveStack.TopEntryId is { } top) t.PreferTargets.Add(top);
                return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Mana Leak"));
            });

        t.Problems.Should().BeEmpty();
        leaked.Should().BeTrue("the bot cast Grizzly Bears and Bob answered with Mana Leak");
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Mana Leak");
        t.Alice.Zones.Graveyard.GetCards().Should().NotContain(c => c.Name == "Grizzly Bears",
            "the bot paid {3} from its lands (a creature card is worth the mana), so Mana Leak countered nothing");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
    }

    /// <summary>Only a Treasure can complete Mana Leak's {3}: the cost is
    /// offered, an empty ("auto-pay") answer is refused with the reason
    /// instead of silently meaning "not paid", and naming the Treasure pays.</summary>
    [Fact]
    public async Task APaymentOnlyATreasureCanComplete_RefusesAutoPayWithTheReason_AndIsPaidWhenNamed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Forest", "Wastes", "Wastes"]),
            new Seat(Hand: ["Mana Leak"], Battlefield: ["Island", "Island"]));
        var treasure = Majik.Core.Tokens.TokenFactory.CreateTreasure(t.Alice);
        var wastes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToList();
        t.YesNoAnswer = true;
        t.ManaAnswer = p => p.PlayerId == t.Alice.Id && p.ManaPayment?.SourceName == "Mana Leak"
            ? new ChooseManaCommand(Array.Empty<Guid>())
            : null;
        t.ManaAnswerAfterRefusal = p => new ChooseManaCommand(wastes.Append(treasure.InstanceId).ToList());
        var cast = false;
        var leaked = false;
        await t.RunAsync(
            alice: _ =>
            {
                if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Grizzly Bears"));
            },
            bob: _ =>
            {
                if (leaked || !t.AliceTurn || t.StackCount != 1) return null;
                leaked = true;
                if (t.Facade.LiveStack.TopEntryId is { } top) t.PreferTargets.Add(top);
                return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Mana Leak"));
            });

        t.Problems.Should().ContainSingle("the empty answer is refused, once")
            .Which.Should().Contain("Auto-pay will not sacrifice Treasure");
        // #3916 — the resolution's mana prompt says what can pay and why auto-pay cannot.
        PromptDto prompt;
        lock (t.Prompts) prompt = t.Prompts.First(p => p.PlayerId == t.Alice.Id && p.ManaPayment?.SourceName == "Mana Leak");
        prompt.ManaPayment!.AutoPayAvailable.Should().BeFalse();
        prompt.ManaPayment.AutoPayUnavailableReason.Should().NotBeNull();
        prompt.ManaPayment.PayableSources.Should().NotBeNull()
            .And.Contain(src => src.PermanentId == treasure.InstanceId, "the Treasure can pay and is listed");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "she paid with the Treasure");
        treasure.Zone.Should().NotBe(ZoneType.Battlefield);
    }

    /// <summary>Logic Knot binds to its own definition (not the plain counter
    /// template): Bob is asked for X, and Alice is asked to pay {X}.</summary>
    [Fact]
    public async Task LogicKnot_AsksForX_AndTheTargetsControllerPaysX()
    {
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes", "Wastes"],
            "Logic Knot", ["Island", "Island", "Island"], pay: true);

        lock (o.T.Prompts)
            o.T.Prompts.Should().Contain(p => p.PlayerId == o.T.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseXCommand)),
                "Logic Knot's {X} is chosen as it is cast (CR 107.3, 601.2b)");
        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("Logic Knot: pay {1}");
        o.T.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears", "X = 1 was paid from a Wastes");
    }

    [Fact]
    public async Task Flusterstorm_AsksTheInstantsController_AndIsPaidFromALand()
    {
        var o = await Countered("Shock", ["Mountain", "Wastes"], "Flusterstorm", ["Island"], pay: true, spellTarget: t => t.Bob.Id);

        o.YesNo.Should().NotBeEmpty().And.OnlyContain(q => q.YesNoView!.Question.StartsWith("Flusterstorm: pay {1}"));
        o.T.Bob.LifeTotal.Should().Be(18, "Shock resolved");
    }

    /// <summary>Spell Stutter counts Bob's Faeries as it resolves: with
    /// Spellstutter Sprite on his side the tax is {3}.</summary>
    [Fact]
    public async Task SpellStutter_WithAFaerie_AsksForThree()
    {
        var o = await Countered("Grizzly Bears", ["Forest", "Forest", "Wastes", "Wastes", "Wastes"],
            "Spell Stutter", ["Island", "Island", "Spellstutter Sprite"], pay: true);

        o.YesNo.Should().ContainSingle().Which.YesNoView!.Question.Should().Contain("Spell Stutter: pay {3}");
        o.T.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        Tapped(o.T.Alice).Should().Be(5);
    }
}
