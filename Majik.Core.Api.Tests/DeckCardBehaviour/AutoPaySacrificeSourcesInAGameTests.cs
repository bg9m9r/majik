using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3683 review — auto-pay never chooses a mana ability whose cost sacrifices
/// or discards (CR 601.2g / 605.3a): which permanent to give up is the
/// player's choice. Such a source still makes a cast payable, so the cast is
/// offered; the mana prompt says auto-pay cannot pay, and the seat names the
/// source. Real games through <see cref="GameFacade"/>, deck-built cards, a
/// remote seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class AutoPaySacrificeSourcesInAGameTests
{
    [Fact]
    public async Task MayhemDevil_AutoPaid_DoesNotSacrificeThroughPhyrexianTower()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Mayhem Devil" },
                Battlefield: new[] { "Phyrexian Tower", "Grizzly Bears", "Swamp", "Mountain", "Mountain" }),
            new Seat());
        var devil = t.In(t.Alice, ZoneType.Hand, "Mayhem Devil");
        var tower = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Phyrexian Tower");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var sacrifices = new List<PermanentSacrificedEvent>();
        t.Facade.EventBus.Subscribe<PermanentSacrificedEvent>(sacrifices.Add);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(devil)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        devil.Zone.Should().Be(ZoneType.Battlefield, "the Swamp and both Mountains pay {1}{B}{R}");
        bears.Zone.Should().Be(ZoneType.Battlefield, "auto-pay does not choose a sacrifice");
        tower.IsTapped.Should().BeFalse();
        sacrifices.Should().BeEmpty();
        ManaPrompt(t).AutoPayAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task MayhemDevil_PaidWithPhyrexianTowerNamed_SacrificesTheChosenCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Mayhem Devil" },
                Battlefield: new[] { "Phyrexian Tower", "Grizzly Bears", "Swamp", "Mountain", "Mountain" }),
            new Seat());
        var devil = t.In(t.Alice, ZoneType.Hand, "Mayhem Devil");
        var tower = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Phyrexian Tower");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var swamp = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Swamp");
        var mountain = t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        t.PreferNames.Add("Grizzly Bears");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { tower.InstanceId, mountain.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(devil)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        devil.Zone.Should().Be(ZoneType.Battlefield);
        bears.Zone.Should().Be(ZoneType.Graveyard, "the Tower's {B}{B} was named, and its cost sacrifices a creature");
        tower.IsTapped.Should().BeTrue();
        swamp.IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task PhyrexianTower_AutoPaid_PaysGenericWithItsColorlessAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Grizzly Bears" },
                Battlefield: new[] { "Phyrexian Tower", "Forest" }),
            new Seat());
        var bearsInHand = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var tower = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Phyrexian Tower");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bearsInHand)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        bearsInHand.Zone.Should().Be(ZoneType.Battlefield, "the Forest pays {G} and the Tower's {C} pays {1}");
        tower.IsTapped.Should().BeTrue();
    }

    public static TheoryData<string> SacrificeSources => new()
    {
        "Goldhound", "Wild Cantor", "Skirk Prospector", "Treasure", "Eldrazi Spawn", "Eldrazi Scion",
    };

    [Theory]
    [MemberData(nameof(SacrificeSources))]
    public async Task ACastOnlyASacrificeCanPay_IsOffered_ButNotAutoPaid(string sourceName)
    {
        var (t, bears, source) = Table(sourceName);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(bears.InstanceId);
            return LiveTable.Cast(bears);
        }, maxTurns: 1);

        offered.Should().BeTrue($"the Forest and {sourceName} can pay {{1}}{{G}}");
        ManaPrompt(t).AutoPayAvailable.Should().BeFalse($"auto-pay does not sacrifice {sourceName}");
        bears.Zone.Should().Be(ZoneType.Hand, "the empty (auto-pay) answer could not pay, so the cast was reversed");
        source.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)source).IsTapped.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(SacrificeSources))]
    public async Task ACastOnlyASacrificeCanPay_IsPaid_WhenTheSourceIsNamed(string sourceName)
    {
        var (t, bears, source) = Table(sourceName);
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { forest.InstanceId, source.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Battlefield);
        source.Zone.Should().NotBe(ZoneType.Battlefield, $"{sourceName} was sacrificed for its mana");
    }

    /// <summary>
    /// The class guard: every implemented card whose own mana ability has a
    /// sacrifice or discard cost (the card data's "&lt;cost with Sacrifice or
    /// Discard&gt;: Add …" outside quotes), and every token such an ability
    /// is printed on, is built with <see cref="IManaAbility.CostSacrificesOrDiscards"/>.
    /// A card added to the pool with such an ability fails here until its
    /// ability says so. <see cref="NotYetMarked"/> is shrink-only.
    /// </summary>
    [Fact]
    public void EveryImplementedSacrificeOrDiscardManaAbility_IsKeptOutOfAutoPay()
    {
        var inventory = Inventory();
        inventory.Should().HaveCountGreaterThanOrEqualTo(9, "the pool had 9 such cards with a factory when this guard was added");

        var t = LiveTable.Create(new Seat(Battlefield: inventory.ToArray()), new Seat());
        var unmarked = inventory
            .Where(name => !((Permanent)t.In(t.Alice, ZoneType.Battlefield, name)).Abilities
                .OfType<IManaAbility>().Any(a => a.CostSacrificesOrDiscards))
            .ToList();
        unmarked.Should().BeEquivalentTo(NotYetMarked);

        var tokens = new ICard[]
        {
            TokenFactory.CreateTreasure(t.Bob),
            TokenFactory.CreateEldraziSpawn(t.Bob),
            EldraziSkyspawnerFactory.CreateEldraziScionToken(t.Bob),
        };
        foreach (var token in tokens)
            token.Abilities.OfType<IManaAbility>().Should().OnlyContain(a => a.CostSacrificesOrDiscards, token.Name);
    }

    private static readonly string[] NotYetMarked = Array.Empty<string>();

    private static readonly Regex OwnSacrificeManaAbility = new(
        @"^[^:\n""]*\b(Sacrifice|Discard)\b[^:\n""]*:\s*Add\b", RegexOptions.Multiline);

    // Every card with a factory, refused ones too: a refused permanent can still
    // be put onto the battlefield by an effect, and auto-pay would see it.
    private static List<string> Inventory() =>
        new EmbeddedCardRepository().Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => EmbeddedCardRepository.HasFactory(c.Name))
            .Where(c => c.OracleText is { } text && OwnSacrificeManaAbility.IsMatch(text))
            .Select(c => c.Name)
            .Where(n => n != "Glimpse the Impossible") // a sorcery; the ability is its Spawn tokens'
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    private static (LiveTable T, ICard Bears, ICard Source) Table(string sourceName)
    {
        var tokenSource = sourceName is "Treasure" or "Eldrazi Spawn" or "Eldrazi Scion";
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Grizzly Bears" },
                Battlefield: tokenSource ? new[] { "Forest" } : new[] { "Forest", sourceName }),
            new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        ICard source = sourceName switch
        {
            "Treasure" => TokenFactory.CreateTreasure(t.Alice),
            "Eldrazi Spawn" => TokenFactory.CreateEldraziSpawn(t.Alice),
            "Eldrazi Scion" => EldraziSkyspawnerFactory.CreateEldraziScionToken(t.Alice),
            _ => t.In(t.Alice, ZoneType.Battlefield, sourceName),
        };
        if (tokenSource && source.Zone != ZoneType.Battlefield) t.PlaceBuilt(t.Alice, source);
        if (source is Creature c) c.ClearSummoningSickness();
        return (t, bears, source);
    }

    /// <summary>
    /// #3683 review — a cost that is not a spell's or an ability's mana cost is
    /// still asked and paid when only a sacrifice source completes it: the
    /// question's offer check counts every source, and the player names the
    /// Treasure. Ghostly Prison's attack tax (CR 508.1g), escalate's extra mana
    /// (CR 702.121a).
    /// </summary>
    [Fact]
    public async Task GhostlyPrisonsTax_PayableOnlyWithATreasure_IsAskedAndPaid()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Grizzly Bears", "Wastes" }),
            new Seat(Battlefield: new[] { "Ghostly Prison" }));
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        var treasure = TokenFactory.CreateTreasure(t.Alice);
        t.Attack.Add(bears.InstanceId);
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { wastes.InstanceId, treasure.InstanceId });

        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        lock (t.Prompts)
            t.Prompts.Should().Contain(p => p.YesNoView != null && p.YesNoView.Question.Contains("{2}"),
                "Alice is asked to pay {2} for Grizzly Bears (CR 508.1g)");
        t.Bob.LifeTotal.Should().Be(18, "the tax was paid and Grizzly Bears attacked");
        treasure.Zone.Should().NotBe(ZoneType.Battlefield, "the Treasure paid half of the tax");
    }

    [Fact(Skip = "Not playable until #4233: Collective Defiance's template drops two of its modes (#4156)")]
    public async Task EscalatesExtraMana_PayableOnlyWithATreasure_IsPaid()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Collective Defiance" }, Battlefield: new[] { "Mountain", "Mountain", "Mountain" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }));
        var defiance = t.In(t.Alice, ZoneType.Hand, "Collective Defiance");
        var mountains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Mountain").Select(c => c.InstanceId).ToArray();
        var bobsBears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var treasure = TokenFactory.CreateTreasure(t.Alice);
        t.ChoiceTake = 2;
        t.PreferTargets.Add(bobsBears.InstanceId);
        t.ManaAnswer = p => new ChooseManaCommand(p.ManaPayment?.TotalCost == "{1}"
            ? new[] { treasure.InstanceId }
            : mountains);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(defiance)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        defiance.Zone.Should().Be(ZoneType.Graveyard, "Collective Defiance was cast with two modes and resolved");
        treasure.Zone.Should().NotBe(ZoneType.Battlefield, "the Treasure paid the escalate {1}");
        bobsBears.Zone.Should().Be(ZoneType.Graveyard, "the 4 damage mode resolved");
    }

    private static Majik.Core.Api.Dtos.ManaPaymentViewDto ManaPrompt(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Select(p => p.ManaPayment).OfType<Majik.Core.Api.Dtos.ManaPaymentViewDto>().Should().ContainSingle().Subject;
    }
}
