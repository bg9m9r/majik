using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4350 — the class of "[object] has all activated abilities of [a changing
/// set of cards]" (CR 613.1f layer 6, CR 607.2a linked abilities, CR 400.7 new
/// objects, CR 201.5 a granted ability naming its card means the bearer). The
/// one construction is <see cref="GrantedActivatedAbilities"/>; the set is
/// re-read on every reconcile of the group grant.
/// </summary>
public class GrantedActivatedAbilitiesTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Every card that grants "all activated abilities of" other
    /// cards and is built through <see cref="GrantedActivatedAbilities"/>.</summary>
    private static readonly string[] BuiltThroughTheSharedConstruction = ["Agatha's Soul Cauldron"];

    private sealed record Table(Player Alice, Majik.Core.Effects.ContinuousEffectsService Effects,
        Majik.Core.Services.ZoneService Zones, Artifact Cauldron, Creature Bearer);

    private static Table Setup(System.Func<string, CardEntity?>? lookup = null)
    {
        var alice = new Player("Alice", 20);
        var bus = new Majik.Core.Events.EventBus();
        var effects = new Majik.Core.Effects.ContinuousEffectsService(bus);
        var zones = new Majik.Core.Services.ZoneService(bus);

        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 2);
        bearer.ClearSummoningSickness();
        alice.Zones.Library.AddCard(bearer);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);
        bearer.ActiveEffects = effects;

        var cauldron = AgathasSoulCauldronFactory.Create(alice, effects, bus, null, lookup ?? Repo.GetByName);
        alice.Zones.Library.AddCard(cauldron);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);
        return new Table(alice, effects, zones, cauldron, bearer);
    }

    private static ICard InGraveyard(Player owner, ICard card)
    {
        owner.Zones.Graveyard.AddCard(card);
        card.SetZone(ZoneType.Graveyard);
        return card;
    }

    private static void Exile(Artifact cauldron, ICard card)
    {
        var tap = cauldron.Abilities.OfType<ActivatedAbility>().Single();
        tap.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { card }, System.Array.Empty<object>() });
        foreach (var e in tap.Effects) e.Execute();
    }

    private static List<GrantedAbilityOrigin> Granted(Permanent bearer) =>
        bearer.Abilities.OfType<ActivatedAbility>().Select(a => a.GrantedFrom).OfType<GrantedAbilityOrigin>().ToList();

    [Fact]
    public void TwoCreatureCardsExiled_TheBearerHasTheAbilitiesOfBoth_EachMarkedWithItsCard()
    {
        var t = Setup();
        var ballista = InGraveyard(t.Alice, WalkingBallistaFactory.Create(t.Alice));
        var wolfCard = InGraveyard(t.Alice, LotlethTrollFactory.Create(t.Alice));

        Exile(t.Cauldron, wolfCard);
        var afterFirst = Granted(t.Bearer).Select(g => g.FromCardName).ToList();
        Exile(t.Cauldron, ballista);

        afterFirst.Should().OnlyContain(n => n == "Lotleth Troll").And.NotBeEmpty();
        var granted = Granted(t.Bearer);
        granted.Where(g => g.FromCardName == "Lotleth Troll").Should().HaveCount(afterFirst.Count,
            "the first card's abilities stay when a second card is exiled with the Cauldron");
        granted.Where(g => g.FromCardName == "Walking Ballista").Select(g => g.Text).Should().BeEquivalentTo(
            "{4}: Put a +1/+1 counter on this creature.",
            "Remove a +1/+1 counter from this creature: It deals 1 damage to any target.");
        granted.Should().OnlyContain(g => g.GrantedById == t.Cauldron.InstanceId && g.GrantedByName == "Agatha's Soul Cauldron");
        granted.Single(g => g.FromCardName == "Walking Ballista" && g.Text.StartsWith("Remove", System.StringComparison.Ordinal))
            .FromCardId.Should().Be(ballista.InstanceId);
    }

    [Fact]
    public void ACardThatLeavesExile_IsNoLongerExiledWithTheCauldron_AndItsAbilitiesAreLost()
    {
        // CR 400.7 / 607.2a — the card that leaves exile is a new object, no
        // longer "exiled with" the Cauldron; it stays out of the set if it is
        // exiled again by something else.
        var t = Setup();
        var ballista = InGraveyard(t.Alice, WalkingBallistaFactory.Create(t.Alice));
        Exile(t.Cauldron, ballista);
        Granted(t.Bearer).Should().HaveCount(2);

        t.Zones.MoveCard(ballista, ZoneType.Exile, ZoneType.Graveyard, t.Alice);

        ballista.ExiledWith.Should().BeNull("a card leaving exile is a new object (CR 400.7)");
        t.Cauldron.CardsExiledWithThis.Should().BeEmpty();
        Granted(t.Bearer).Should().BeEmpty("the Cauldron grants only the abilities of cards exiled with it");

        t.Zones.MoveCard(ballista, ZoneType.Graveyard, ZoneType.Exile, t.Alice);
        t.Cauldron.CardsExiledWithThis.Should().BeEmpty("exiled again by something else, it is not exiled with the Cauldron");
        Granted(t.Bearer).Should().BeEmpty();
    }

    [Fact]
    public void AGrantedAbilityThatNamesItsCard_ReadsAsTheBearer()
    {
        // CR 201.5 — a printing whose text names the card ("Remove a +1/+1
        // counter from Walking Ballista") means the object that has the ability.
        var oldText = "Walking Ballista enters with X +1/+1 counters on it.\n"
                      + "{4}: Put a +1/+1 counter on Walking Ballista.\n"
                      + "Remove a +1/+1 counter from Walking Ballista: It deals 1 damage to any target.";
        var t = Setup(name => name == "Walking Ballista"
            ? new CardEntity { Name = name, OracleText = oldText }
            : Repo.GetByName(name));
        var ballista = InGraveyard(t.Alice, WalkingBallistaFactory.Create(t.Alice));

        Exile(t.Cauldron, ballista);

        Granted(t.Bearer).Select(g => g.Text).Should().BeEquivalentTo(
            "{4}: Put a +1/+1 counter on Counter Bear.",
            "Remove a +1/+1 counter from Counter Bear: It deals 1 damage to any target.");
    }

    [Fact]
    public void PrintedActivatedLines_KeepsBattlefieldActivatedLinesOnly()
    {
        var text = "Flying\n"
                   + "{T}: Add {G}.\n"
                   + "{1}{R}: This creature gets +1/+0 until end of turn.\n"
                   + "Creatures you control have \"{T}: Tap target creature.\"\n"
                   + "{2}, Discard this card: Draw a card.\n"
                   + "{B}, Exile this card from your graveyard: Return target creature card to your hand.\n"
                   + "+1: Draw a card.\n"
                   + "Sacrifice this creature: It deals 2 damage to any target. (Reminder.)";

        GrantedActivatedAbilities.PrintedActivatedLines(text).Should().Equal(
            "{1}{R}: This creature gets +1/+0 until end of turn.",
            "Sacrifice this creature: It deals 2 damage to any target.");
    }

    /// <summary>
    /// Class guard (#4350): every card whose text grants "all activated
    /// abilities of" other cards is either built through the shared
    /// construction or not playable. A card that becomes playable another way
    /// fails here.
    /// </summary>
    [Fact]
    public void EveryPlayableAllActivatedAbilitiesOfCard_IsBuiltThroughTheSharedConstruction()
    {
        var grants = new Regex(@"\bha(s|ve) all activated abilities of\b", RegexOptions.IgnoreCase);
        var cards = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.OracleText is { } o && grants.IsMatch(o))
            .Select(c => c.Name)
            .ToList();

        cards.Should().Contain(BuiltThroughTheSharedConstruction, "the inventory finds the cards it guards");
        var playableElsewhere = cards
            .Where(n => Repo.IsImplemented(n) && CardImplementation.IsPlayable(n, out _))
            .Except(BuiltThroughTheSharedConstruction)
            .ToList();
        playableElsewhere.Should().BeEmpty(
            "a playable card that has all activated abilities of other cards must build them with GrantedActivatedAbilities");
    }
}
