using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3885 — Phyrexian mana (CR 107.4f) in real games through
/// <see cref="GameFacade"/>. Each Phyrexian pip is paid with one mana of its
/// colour or 2 life (CR 601.2h, 119.4). The player chooses on the mana prompt
/// (<c>ChooseManaCommand.PhyrexianLifePips</c>, CR 601.2b). A pip the player
/// does not name is paid with mana: the engine never spends a person's life
/// unasked.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task APhyrexianActivation_AsksWithThePromptSpellsUse_AndLifeMayBeChosen()
    {
        var alice = new Seat { Battlefield = ["Immolating Souleater"], Lands = [CardSubtype.Mountain], PhyrexianLifePips = [0] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var mountain = (Permanent)t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Mountain");
        var views = new List<Majik.Core.Api.Dtos.ManaPaymentViewDto>();
        t.Observe = p => { if (p.ManaPayment is { } m && p.PlayerId == t.Alice.Id) lock (views) views.Add(m); };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Immolating Souleater", () => true) { From = ZoneType.Battlefield, Activate = true });

        views.Should().NotBeEmpty();
        views[0].PhyrexianPips.Should().Equal(["{R/P}"]);
        t.Alice.LifeTotal.Should().Be(18, "the player chose life over the Mountain (CR 107.4f, 602.2b)");
        mountain.IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task ASnowActivation_TellsTheClientWhichManaIsSnow()
    {
        var alice = new Seat { Battlefield = ["Chilling Shade", "Snow-Covered Swamp", "Swamp"], AutoPay = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var snow = (Permanent)t.Find(t.Alice, "Snow-Covered Swamp", ZoneType.Battlefield)!;
        var views = new List<Majik.Core.Api.Dtos.ManaPaymentViewDto>();
        t.Observe = p => { if (p.ManaPayment is { } m && p.PlayerId == t.Alice.Id) lock (views) views.Add(m); };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Chilling Shade", () => true) { From = ZoneType.Battlefield, Activate = true });

        snow.IsTapped.Should().BeTrue("only the snow Swamp pays {S}");
        ((Permanent)t.Find(t.Alice, "Swamp", ZoneType.Battlefield)!).IsTapped.Should().BeFalse();
        views.Should().NotBeEmpty();
        foreach (var view in views)
        {
            view.TotalCost.Should().Be("{S}");
            view.Units.Should().Contain(u => u.Snow);
        }
    }

    [Fact]
    public async Task Dismember_FromOneMountain_PaysBothPhyrexianPipsWithLife()
    {
        var alice = new Seat { Hand = ["Dismember"], Lands = [CardSubtype.Mountain], PhyrexianLifePips = [0, 1] };
        var bob = new Seat { Battlefield = ["Craw Wurm"] };
        var t = Build(alice, bob);
        var wurm = t.Find(t.Bob, "Craw Wurm", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Dismember", () => true) { Targets = ["Craw Wurm"] });

        t.Cast.Should().Contain("Dismember");
        t.Alice.LifeTotal.Should().Be(16, "{1}{B/P}{B/P}: the Mountain pays {1} and each {B/P} costs 2 life (CR 107.4f)");
        wurm.Zone.Should().Be(ZoneType.Graveyard, "the 6/4 gets -5/-5");
    }

    [Fact]
    public async Task GutShot_WithNoLand_PaysTwoLife()
    {
        var alice = new Seat { Hand = ["Gut Shot"], PhyrexianLifePips = [0] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Gut Shot", () => true) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Gut Shot");
        t.Alice.LifeTotal.Should().Be(18, "{R/P} is paid with 2 life when there is no red mana (CR 107.4f)");
        t.Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task MutagenicGrowth_WithAForest_PaysGreen_NotLife()
    {
        var alice = new Seat { Hand = ["Mutagenic Growth"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Forest], AutoPay = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var forest = (Permanent)t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Forest");

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Mutagenic Growth", () => true) { Targets = ["Grizzly Bears"] });

        t.Cast.Should().Contain("Mutagenic Growth");
        t.Alice.LifeTotal.Should().Be(20, "auto-pay pays {G/P} with the Forest's {G} when it can");
        forest.IsTapped.Should().BeTrue();
    }

    [Fact]
    public async Task MutagenicGrowth_ThePlayerChoosesLife_OverTheForest()
    {
        var alice = new Seat
        {
            Hand = ["Mutagenic Growth"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Forest], PhyrexianLifePips = [0],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var forest = (Permanent)t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Forest");
        var views = new List<Majik.Core.Api.Dtos.ManaPaymentViewDto>();
        t.Observe = p => { if (p.ManaPayment is { } m && p.PlayerId == t.Alice.Id) lock (views) views.Add(m); };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Mutagenic Growth", () => true) { Targets = ["Grizzly Bears"] });

        t.Cast.Should().Contain("Mutagenic Growth");
        views.Should().NotBeEmpty();
        views[0].PhyrexianPips.Should().Equal(["{G/P}"], "the prompt lists the pip a client may pay with life");
        views[0].LifeTotal.Should().Be(20);
        t.Alice.LifeTotal.Should().Be(18, "the player chose 2 life for {G/P} (CR 107.4f, 601.2h)");
        forest.IsTapped.Should().BeFalse("the pip was paid with life, so no mana was needed");
    }

    [Fact]
    public async Task GutShot_AtOneLife_CannotBePaidWithLife()
    {
        var alice = new Seat { Hand = ["Gut Shot"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        t.Alice.LoseLife(19);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Gut Shot", () => true) { Targets = ["Bob"], Expected = false });

        t.Cast.Should().NotContain("Gut Shot", "2 life cannot be paid with 1 life (CR 119.4), and there is no red mana");
        t.Alice.LifeTotal.Should().Be(1);
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task MutagenicGrowth_AtOneLife_ALifeChoiceIsRefused()
    {
        var alice = new Seat
        {
            Hand = ["Mutagenic Growth"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Forest], PhyrexianLifePips = [0],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        t.Alice.LoseLife(19);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Mutagenic Growth", () => true) { Targets = ["Grizzly Bears"], Expected = false });

        t.Prompts.Should().Contain(p => p.StartsWith("A:refused") && p.Contains("CR 119.4"),
            "a life choice the player cannot pay is refused and the prompt stays open");
        t.Cast.Should().NotContain("Mutagenic Growth");
        t.Alice.LifeTotal.Should().Be(1);
    }
}

/// <summary>
/// #3885 guard — every implemented card whose mana cost has a Phyrexian pip,
/// cast in a real game with lands for only the rest of its cost: the cast
/// pays 2 life per Phyrexian pip (CR 107.4f, 601.2h). A card the setup cannot
/// cast is listed with its reason (shrink-only).
/// </summary>
[Trait("Category", "Guard")]
public class PhyrexianPipsGuardTests(ITestOutputHelper output)
{
    /// <summary>Implemented Phyrexian-pip cards this setup does not cast, with why.</summary>
    private static readonly Dictionary<string, string> KnownNotCastHere = new(StringComparer.Ordinal);

    [Fact]
    public async Task EveryImplementedCardWithAPhyrexianPip_CastInARealGame_PaysTheLife()
    {
        var repo = new Majik.Core.CardData.EmbeddedCardRepository();
        var cards = ImplementedCardNames.All
            .Select(n => (Name: n, Entry: repo.GetByName(n)))
            .Where(c => c.Entry is { ManaCost: { } m } && FrontCost(m).Contains("/P}") && !c.Entry.TypeLine.Contains("Land"))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        cards.Should().NotBeEmpty();

        var problems = new List<string>();
        var notCast = new List<string>();
        foreach (var (name, entry) in cards)
        {
            var cost = Majik.Core.ValueObjects.ManaCost.Parse(FrontCost(entry!.ManaCost!));
            var paid = await FactorySpellsInAGameTests.CastPayingPhyrexianWithLife(name, cost);
            output.WriteLine($"{name} {FrontCost(entry.ManaCost!)}: {(paid is null ? "not cast" : $"paid {paid} life")}");
            if (paid is null)
            {
                if (!KnownNotCastHere.ContainsKey(name)) notCast.Add(name);
                continue;
            }
            if (KnownNotCastHere.ContainsKey(name)) problems.Add($"{name} is cast now: remove it from KnownNotCastHere");
            if (paid != 2 * cost.PhyrexianPips.Count)
                problems.Add($"{name}: paid {paid} life for {cost.PhyrexianPips.Count} Phyrexian pip(s)");
        }
        notCast.Should().BeEmpty("each implemented Phyrexian-pip card is cast here, or listed with why");
        problems.Should().BeEmpty();
        output.WriteLine($"CLASS implemented cards with a Phyrexian pip: {cards.Count}");
    }

    private static string FrontCost(string manaCost) => manaCost.Split(" // ")[0];
}

public partial class FactorySpellsInAGameTests
{
    /// <summary>
    /// #3885 guard harness — Alice casts <paramref name="name"/> on turn 1 with
    /// lands for only the non-Phyrexian part of <paramref name="cost"/> (generic
    /// paid by a colour none of its Phyrexian pips has), naming every Phyrexian
    /// pip to pay with life (auto-pay pays the rest).
    /// Creatures and graveyard cards are on both sides as targets. Returns the
    /// life Alice paid as a cost, or null when the spell was not cast.
    /// </summary>
    internal static async Task<int?> CastPayingPhyrexianWithLife(string name, Majik.Core.ValueObjects.ManaCost cost)
    {
        var pipColors = cost.PhyrexianPips.ToHashSet();
        var basics = new (Majik.Core.ValueObjects.ManaColor Color, CardSubtype Land)[]
        {
            (Majik.Core.ValueObjects.ManaColor.White, CardSubtype.Plains), (Majik.Core.ValueObjects.ManaColor.Blue, CardSubtype.Island),
            (Majik.Core.ValueObjects.ManaColor.Black, CardSubtype.Swamp), (Majik.Core.ValueObjects.ManaColor.Red, CardSubtype.Mountain),
            (Majik.Core.ValueObjects.ManaColor.Green, CardSubtype.Forest),
        };
        var generic = basics.First(b => !pipColors.Contains(b.Color)).Land;
        var lands = Enumerable.Repeat(generic, cost.Generic)
            .Concat(Enumerable.Repeat(CardSubtype.Plains, cost.White)).Concat(Enumerable.Repeat(CardSubtype.Island, cost.Blue))
            .Concat(Enumerable.Repeat(CardSubtype.Swamp, cost.Black)).Concat(Enumerable.Repeat(CardSubtype.Mountain, cost.Red))
            .Concat(Enumerable.Repeat(CardSubtype.Forest, cost.Green)).ToArray();
        var alice = new Seat { Hand = [name], Battlefield = ["Grizzly Bears"], Graveyard = ["Llanowar Elves"], Lands = lands,
            PhyrexianLifePips = Enumerable.Range(0, cost.PhyrexianPips.Count).ToArray() };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Graveyard = ["Llanowar Elves"] };
        var t = Build(alice, bob);
        var life = 0;
        t.Facade.EventBus.Subscribe<LifePaidEvent>(e => { if (e.WasCost && ReferenceEquals(e.Player, t.Alice)) Interlocked.Add(ref life, e.Amount); });

        await Play(t, alice, bob, 1, 0, new Step(true, name, () => true) { Expected = false });

        lock (t.Cast) return t.Cast.Contains(name) ? life : null;
    }
}
