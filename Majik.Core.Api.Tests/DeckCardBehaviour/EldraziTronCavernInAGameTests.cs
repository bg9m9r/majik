using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — Cavern of Souls in the Eldrazi Tron deck, which names Eldrazi. Lines 1 and 3 use the
/// "as this enters, choose a creature type" prompt (#4160).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronCavernInAGameTests
{
    private static GameCommand? ChooseEldrazi(PromptDto p)
    {
        if (p.Label?.Contains("creature type", StringComparison.OrdinalIgnoreCase) != true) return null;
        var eldrazi = p.ChoiceOptions?.FirstOrDefault(o => o.Label == "Eldrazi");
        return eldrazi is null ? null : new ChoiceCommand(p.ChoiceView!.Kind, [eldrazi.Id]);
    }

    private static string? ChosenType(LiveTable t) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .SingleOrDefault(c => c.Name == "Cavern of Souls")?.ChosenCreatureType;

    [Fact]
    [Validates("Cavern of Souls", 1)]
    public async Task Cavern_AsItEnters_ThePersonChoosesACreatureType_AndItIsPublic()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Cavern of Souls"]), new Seat());
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        t.ChoiceAnswer = ChooseEldrazi;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(cavern.InstanceId)));
        t.Problems.Should().BeEmpty();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.Label != null && p.Label.Contains("creature type", StringComparison.OrdinalIgnoreCase),
            "CR 614.12: the controller chooses as it enters");
        cavern.Zone.Should().Be(ZoneType.Battlefield);
        ChosenType(t).Should().Be("Eldrazi", "the chosen type is on the permanent's snapshot");
    }

    [Fact]
    [Validates("Cavern of Souls", 2)]
    public async Task Cavern_TapsForOneColorless_ThatPaysAnySpell()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mind Stone"], Battlefield: ["Cavern of Souls", "Wastes"]), new Seat());
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        var cavern = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        t.ManaAnswer = _ => new ChooseManaCommand([cavern.InstanceId, t.In(t.Alice, ZoneType.Battlefield, "Wastes").InstanceId]);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(stone)));
        t.Problems.Should().BeEmpty();
        stone.Zone.Should().Be(ZoneType.Battlefield, "Cavern's {C} pays a noncreature spell's generic cost");
        cavern.IsTapped.Should().BeTrue();
    }

    /// <summary>How Alice pays Matter Reshaper's {2}{C}.</summary>
    private enum Pays
    {
        /// <summary>The mana prompt names two Wastes and Cavern; nothing floats (#4384).</summary>
        PromptNamingCavern,
        /// <summary>The prompt names three Wastes and Cavern: one more source than the cost needs.</summary>
        PromptNamingMoreThanEnough,
        /// <summary>Auto-pay, the answer a bot gives.</summary>
        AutoPay,
        /// <summary>Cavern's mana is made first (CR 605.3a), then two Wastes are named.</summary>
        FloatedCavernMana,
        /// <summary>Three Wastes.</summary>
        WastesOnly,
    }

    private static async Task<(LiveTable T, ICard Reshaper)> CastReshaperIntoARejection(Pays pays)
    {
        // Bob holds Ceremonious Rejection ({U}, counter target colorless spell) with an Island open.
        // Cavern is played after the Wastes, so it is last in battlefield order.
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Matter Reshaper"], Battlefield: ["Wastes", "Wastes", "Wastes"]),
            new Seat(Hand: ["Ceremonious Rejection"], Battlefield: ["Island"]));
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var reshaper = t.In(t.Alice, ZoneType.Hand, "Matter Reshaper");
        var rejection = t.In(t.Bob, ZoneType.Hand, "Ceremonious Rejection");
        t.ChoiceAnswer = ChooseEldrazi;
        var wastes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToList();
        Guid[]? named = pays switch
        {
            Pays.PromptNamingCavern => [wastes[0], wastes[1], cavern.InstanceId],
            Pays.PromptNamingMoreThanEnough => [.. wastes, cavern.InstanceId],
            Pays.FloatedCavernMana => [wastes[0], wastes[1]],
            Pays.WastesOnly => [.. wastes],
            _ => null,
        };
        t.ManaAnswer = p => p.PlayerId != t.Alice.Id || named is null ? null : new ChooseManaCommand(named);
        var script = pays == Pays.FloatedCavernMana
            ? t.InMain(() => new PlayLandCommand(cavern.InstanceId),
                () => new ActivateManaAbilityCommand(cavern.InstanceId, "B"), () => LiveTable.Cast(reshaper))
            : t.InMain(() => new PlayLandCommand(cavern.InstanceId), () => LiveTable.Cast(reshaper));
        await t.RunAsync(script, p => t.AliceTurn && t.StackCount == 1 && rejection.Zone == ZoneType.Hand ? LiveTable.Cast(rejection) : null);
        return (t, reshaper);
    }

    private static void ShouldHaveResolvedThroughTheRejection(LiveTable t, ICard reshaper)
    {
        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Battlefield, "CR 101.2, 106.6: a spell paid with Cavern's mana for its chosen type can't be countered");
        t.In(t.Bob, ZoneType.Graveyard, "Ceremonious Rejection").Should().NotBeNull("Bob cast it and it did nothing");
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_NamedAtTheManaPrompt_PaysWithItsRestrictedMana_AndTheSpellCannotBeCountered()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(Pays.PromptNamingCavern);
        ShouldHaveResolvedThroughTheRejection(t, reshaper);
        t.Alice.ManaPool.Total.Should().Be(0, "three sources paid three mana");
    }

    [Fact]
    public async Task Cavern_NamedWithMoreSourcesThanTheCostNeeds_ItsManaIsStillTheManaSpent()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(Pays.PromptNamingMoreThanEnough);
        ShouldHaveResolvedThroughTheRejection(t, reshaper);
    }

    [Fact]
    public async Task Cavern_AutoPay_UsesItsRestrictedMana_ForTheChosenType()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(Pays.AutoPay);
        ShouldHaveResolvedThroughTheRejection(t, reshaper);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.Name == "Wastes" && p.IsTapped)
            .Should().Be(2, "Cavern takes the place of a Wastes; no extra source is tapped");
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_NamingEldrazi_ItsManaPaysAnEldraziCreatureSpell_WhichCannotBeCountered()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(Pays.FloatedCavernMana);
        ShouldHaveResolvedThroughTheRejection(t, reshaper);
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_TheSameSpellPaidWithoutItsMana_IsCountered()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(Pays.WastesOnly);
        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Graveyard, "a colorless spell paid with Wastes is countered by Ceremonious Rejection");
    }

    [Fact]
    public async Task Cavern_WhenItIsTheOnlyColorlessSource_PaysThePipWithItsPlainAbility()
    {
        // {2}{C} from Cavern and two Mountains: only Cavern's {C} ability pays the {C} pip (CR 107.4c).
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Matter Reshaper"], Battlefield: ["Mountain", "Mountain"]), new Seat());
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var reshaper = t.In(t.Alice, ZoneType.Hand, "Matter Reshaper");
        t.ChoiceAnswer = ChooseEldrazi;
        var mountains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Mountain").Select(c => c.InstanceId).ToList();
        t.ManaAnswer = _ => new ChooseManaCommand([cavern.InstanceId, .. mountains]);
        await t.RunAsync(t.InMain(() => new PlayLandCommand(cavern.InstanceId), () => LiveTable.Cast(reshaper)));
        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>The bot a player meets (BotSeat) pays with Cavern's restricted mana, so its
    /// Eldrazi creature spells can't be countered. The Wastes start in play, so a Cavern the
    /// bot plays is last in battlefield order.</summary>
    [Fact]
    public async Task ABot_WithAnUntappedCavern_CastsMatterReshaperSoItCannotBeCountered()
    {
        var repo = new Majik.Core.CardData.EmbeddedCardRepository();
        List<ICard> Deck(params (string Name, int Count)[] cards) => cards
            .SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => Majik.Core.CardData.DeckCardShellBuilder.Build(repo.GetByName(c.Name)!)))
            .ToList();
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Wastes", 3), ("Cavern of Souls", 20), ("Matter Reshaper", 17)),
            Deck(("Island", 40)), cardRepo: repo);
        facade.ReplaceAliceAgent(Majik.Bot.BotSeat.Create(facade.Alice, "Eldrazi", 1));
        facade.ReplaceBobAgent(Majik.Bot.BotSeat.Create(facade.Bob, "Default", 2));
        foreach (var wastes in facade.Alice.Zones.Library.GetCards().Where(c => c.Name == "Wastes").ToList())
        {
            facade.Alice.Zones.Library.RemoveCard(wastes);
            StartingPosition.Put(facade, facade.Alice, wastes, ZoneType.Battlefield);
        }
        var cavernWasUntapped = new HashSet<ICard>();
        var uncounterable = new List<bool>();
        facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            // CR 601.2a, 601.2h: the spell is on the stack before its mana is paid.
            if (e.ToZone == ZoneType.Stack && e.Card.Name == "Matter Reshaper"
                && facade.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Any(p => p.Name == "Cavern of Souls" && !p.IsTapped))
                cavernWasUntapped.Add(e.Card);
        });
        facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(e =>
        {
            if (cavernWasUntapped.Remove(e.Spell.Card)) uncounterable.Add(e.Spell.CannotBeCountered);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 8, ct: cts.Token, rng: new Majik.Core.Random.GameRandom(7));
        await facade.FullGameTask!;

        uncounterable.Should().NotBeEmpty("the bot casts Matter Reshaper with a Cavern ready");
        uncounterable.Should().OnlyContain(u => u);
    }

    [Fact]
    public async Task DelightedHalfling_NamedAtTheManaPrompt_MakesTheLegendarySpellUncounterable()
    {
        // Thalia {1}{W}: the Plains pays {W}, the Halfling the {1}.
        var t = LiveTable.Create(
            new Seat(Hand: ["Thalia, Guardian of Thraben"], Battlefield: ["Delighted Halfling", "Plains"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island", "Island"]));
        var thalia = t.In(t.Alice, ZoneType.Hand, "Thalia, Guardian of Thraben");
        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        var plains = t.In(t.Alice, ZoneType.Battlefield, "Plains");
        var counterspell = t.In(t.Bob, ZoneType.Hand, "Counterspell");
        t.ManaAnswer = p => p.PlayerId != t.Alice.Id ? null : new ChooseManaCommand([halfling.InstanceId, plains.InstanceId]);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(thalia)),
            p => t.AliceTurn && t.StackCount == 1 && counterspell.Zone == ZoneType.Hand ? LiveTable.Cast(counterspell) : null);
        t.Problems.Should().BeEmpty();
        counterspell.Zone.Should().Be(ZoneType.Graveyard, "Bob cast it");
        thalia.Zone.Should().Be(ZoneType.Battlefield, "CR 101.2, 106.6: paid with the Halfling's legendary-only mana");
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_NamingEldrazi_ItsColoredManaDoesNotPayACreatureSpellOfAnotherType()
    {
        // Hill Giant {3}{R} is a Giant: Cavern's one mana of any color, restricted to Eldrazi creature spells, cannot pay its {R}.
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Hill Giant"], Battlefield: ["Wastes", "Wastes", "Wastes"]), new Seat());
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var giant = t.In(t.Alice, ZoneType.Hand, "Hill Giant");
        t.ChoiceAnswer = ChooseEldrazi;
        bool? offered = null;
        var script = t.InMain(() => new PlayLandCommand(cavern.InstanceId), () => null);
        await t.RunAsync(p =>
        {
            var c = script(p);
            if (c is null && cavern.Zone == ZoneType.Battlefield && t.AliceTurn && t.IsMain && t.StackCount == 0 && offered is null)
                offered = p.LegalActions?.CastableCardIds.Contains(giant.InstanceId);
            return c;
        });
        t.Problems.Should().BeEmpty();
        cavern.Zone.Should().Be(ZoneType.Battlefield);
        offered.Should().BeFalse("CR 106.4: Cavern's colored mana is spent only on a creature spell of the chosen type");
        giant.Zone.Should().Be(ZoneType.Hand);
    }
}
