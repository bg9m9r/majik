using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4015 — "or" costs and multi-permanent sacrifice costs, played through
/// <see cref="GameFacade"/>. An "or" cost asks which option first (CR 601.2b),
/// then which permanent or card that option uses (CR 601.2h); a cost that
/// sacrifices two permanents asks which two (CR 602.2b, 118.3). Cancel pays
/// nothing (CR 732.1).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Each option prompt (a choice over non-card options) Alice is
    /// shown, as "label: option | option", alongside the card prompts.</summary>
    private static (List<string> Options, List<string> Cards, List<string> ManaTotals) CostPrompts(Table t)
    {
        var options = new List<string>();
        var cards = new List<string>();
        var mana = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ManaPayment is { } pay) lock (mana) mana.Add(pay.TotalCost);
            if (p.ChoiceView is null || p.PlayerId != t.Alice.Id) return;
            if (p.Candidates is { Count: > 0 } shown)
            {
                lock (cards) cards.Add($"{string.Join(",", shown.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal))} ({p.Label})");
            }
            else if (p.ChoiceOptions is { Count: > 0 } o)
            {
                lock (options) options.Add($"{p.Label}: {string.Join(" | ", o.Select(x => x.Label))}");
            }
        };
        return (options, cards, mana);
    }

    // Bone Shards: "As an additional cost to cast this spell, sacrifice a
    // creature or discard a card. Destroy target creature or planeswalker."
    [Fact]
    public async Task BoneShards_AsksWhichOptionFirst_ThenWhichCard_AndDiscardsTheChosenOne()
    {
        var alice = new Seat
        {
            Hand = ["Bone Shards", "Duress", "Memnite"], Battlefield = ["Grizzly Bears"],
            Lands = [CardSubtype.Swamp], Picks = ["discard a card", "Memnite"],
        };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var (options, cards, _) = CostPrompts(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Bone Shards", () => true) { Targets = ["Craw Wurm"] });

        options.Should().ContainSingle(o => o.EndsWith(": sacrifice a creature | discard a card"),
            "the option is asked first: " + string.Join(" | ", options));
        cards.Should().Contain(c => c.StartsWith("Duress,Memnite,") && c.Contains("(Choose a card to discard"), "then which card: " + string.Join(" | ", cards));
        cards.Should().NotContain(c => c.StartsWith("Grizzly Bears ("), "the sacrifice was not chosen, so no creature is asked for");
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("the chosen card was discarded");
        t.Find(t.Alice, "Duress", ZoneType.Hand).Should().NotBeNull("the other card stays");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("no creature was sacrificed");
        t.Find(t.Bob, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull("Bone Shards resolved");
    }

    [Fact]
    public async Task BoneShards_SacrificeChosen_CancelAtTheCreaturePrompt_PaysNothing()
    {
        var alice = new Seat
        {
            Hand = ["Bone Shards", "Duress"], Battlefield = ["Grizzly Bears", "Memnite"],
            Lands = [CardSubtype.Swamp], Picks = ["sacrifice a creature"], DeclineChoices = true,
        };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var (options, cards, _) = CostPrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Bone Shards", () => true) { Targets = ["Craw Wurm"], Expected = false });

        options.Should().Contain(o => o.EndsWith(": sacrifice a creature | discard a card"), string.Join(" | ", options));
        cards.Should().Contain(c => c.StartsWith("Grizzly Bears,Memnite ("), "the creature is asked after the option: " + string.Join(" | ", cards));
        t.Find(t.Alice, "Bone Shards", ZoneType.Hand).Should().NotBeNull("the cast was cancelled (CR 732.1)");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Duress", ZoneType.Hand).Should().NotBeNull("nothing was discarded");
        t.Find(t.Bob, "Craw Wurm", ZoneType.Battlefield).Should().NotBeNull();
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was spent");
    }

    // Spark Harvest: "As an additional cost to cast this spell, sacrifice a
    // creature or pay {3}{B}. Destroy target creature or planeswalker."
    [Fact]
    public async Task SparkHarvest_PayTheManaChosen_KeepsTheCreature_AndTheManaIsPaid()
    {
        const string payMana = "pay {3}{B}";
        var alice = new Seat
        {
            Hand = ["Spark Harvest"], Battlefield = ["Grizzly Bears"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
            Picks = [payMana],
        };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var (options, cards, manaTotals) = CostPrompts(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Spark Harvest", () => true) { Targets = ["Craw Wurm"] });

        options.Should().Contain(o => o.EndsWith($": sacrifice a creature | {payMana}"), string.Join(" | ", options));
        cards.Should().NotContain(c => c.StartsWith("Grizzly Bears ("), "the mana was chosen: no creature is asked for");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("the creature was not sacrificed");
        t.Find(t.Bob, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull("Spark Harvest resolved");
        manaTotals.Should().Contain("{3}{B}{B}",
            "the chosen {3}{B} joined the total cost the mana prompt pays (CR 601.2f): " + string.Join(" | ", manaTotals));
    }

    // Only one option can be paid: Spark Harvest with a creature but a single
    // Swamp can't pay {3}{B} on top of {B}, so the option is not asked and the
    // sacrifice is paid.
    [Fact]
    public async Task SparkHarvest_ManaOptionUnaffordable_IsNotOffered_TheSacrificeIsAsked()
    {
        var alice = new Seat
        {
            Hand = ["Spark Harvest"], Battlefield = ["Grizzly Bears", "Memnite"],
            Lands = [CardSubtype.Swamp], Picks = ["Memnite"],
        };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var (options, cards, _) = CostPrompts(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Spark Harvest", () => true) { Targets = ["Craw Wurm"] });

        options.Should().BeEmpty("only the sacrifice can be paid, so no option is asked (CR 601.2b): " + string.Join(" | ", options));
        cards.Should().Contain(c => c.StartsWith("Grizzly Bears,Memnite ("), string.Join(" | ", cards));
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("the chosen creature paid the cost");
        t.Find(t.Bob, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull("Spark Harvest resolved");
    }

    [Fact]
    public async Task SparkHarvest_SacrificeChosen_AsksWhichCreature_AndSacrificesTheChosenOne()
    {
        var alice = new Seat
        {
            Hand = ["Spark Harvest"], Battlefield = ["Grizzly Bears", "Memnite"],
            Lands = [CardSubtype.Swamp], Picks = ["sacrifice a creature", "Memnite"],
        };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var (_, cards, _) = CostPrompts(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Spark Harvest", () => true) { Targets = ["Craw Wurm"] });

        cards.Should().Contain(c => c.StartsWith("Grizzly Bears,Memnite ("), string.Join(" | ", cards));
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("the chosen creature paid the cost");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("the other stays");
        t.Find(t.Bob, "Craw Wurm", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Sai, Master Thopterist: "{1}{U}, Sacrifice two artifacts: Draw a card."
    [Fact]
    public async Task Sai_SacrificeTwoArtifacts_AsksWhichTwo_AndSacrificesExactlyThose()
    {
        var alice = new Seat
        {
            Battlefield = ["Sai, Master Thopterist", "Memnite", "Ornithopter", "Welding Jar"],
            Lands = [CardSubtype.Island, CardSubtype.Island], Picks = ["Memnite", "Welding Jar"],
        };
        var t = Build(alice, new Seat());
        var (_, cards, _) = CostPrompts(t);
        var libraryBefore = -1;

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Sai, Master Thopterist", () => { libraryBefore = t.Alice.Zones.Library.GetCards().Count(); return true; })
            {
                Activate = true, From = ZoneType.Battlefield,
            });

        cards.Should().Contain(c => c.StartsWith("Memnite,Ornithopter,Welding Jar ("),
            "every artifact is offered, never Sai (a creature): " + string.Join(" | ", cards));
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("chosen");
        t.Find(t.Alice, "Welding Jar", ZoneType.Graveyard).Should().NotBeNull("chosen");
        t.Find(t.Alice, "Ornithopter", ZoneType.Battlefield).Should().NotBeNull("not chosen: it stays");
        t.Alice.Zones.Library.GetCards().Count().Should().Be(libraryBefore - 1, "the ability resolved: Alice drew a card");
    }

    [Fact]
    public async Task Sai_CancelAtTheSacrificePrompt_PaysNothing()
    {
        var alice = new Seat
        {
            Battlefield = ["Sai, Master Thopterist", "Memnite", "Ornithopter", "Welding Jar"],
            Lands = [CardSubtype.Island, CardSubtype.Island], DeclineChoices = true,
        };
        var t = Build(alice, new Seat());
        var (_, cards, _) = CostPrompts(t);

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Sai, Master Thopterist", () => true) { Activate = true, From = ZoneType.Battlefield, Expected = false });

        cards.Should().Contain(c => c.StartsWith("Memnite,Ornithopter,Welding Jar ("), string.Join(" | ", cards));
        foreach (var name in new[] { "Memnite", "Ornithopter", "Welding Jar" })
            t.Find(t.Alice, name, ZoneType.Battlefield).Should().NotBeNull($"{name} was not sacrificed (CR 732.1)");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was spent");
    }

    [Fact]
    public async Task Sai_WithOneArtifact_CannotActivate()
    {
        var alice = new Seat
        {
            Battlefield = ["Sai, Master Thopterist", "Memnite"], Lands = [CardSubtype.Island, CardSubtype.Island],
        };
        var t = Build(alice, new Seat());
        var step = new Step(true, "Sai, Master Thopterist", () => true) { Activate = true, From = ZoneType.Battlefield, Expected = false };

        var done = await Play(t, alice, new Seat(), 1, 0, step);

        done.Should().NotContain(step, "two artifacts are needed (CR 602.2b)");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
    }
}
