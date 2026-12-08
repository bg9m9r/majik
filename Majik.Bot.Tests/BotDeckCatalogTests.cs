using FluentAssertions;
using Majik.Bot.Decks;
using Xunit;

namespace Majik.Bot.Tests;

public class BotDeckCatalogTests
{
    [Fact]
    public void Catalog_ContainsAllArchetypes()
    {
        BotDeckCatalog.AllArchetypes.Should().BeEquivalentTo(new[]
        {
            "Burn", "Prowess", "BorosEnergy", "Yawg",
            "Affinity", "RubyStorm", "Belcher", "GoryoVengeance", "LivingEnd",
            "EldraziTron", "GrixisReanimator", "DimirMidrange", "EldraziRamp",
            "Neobrand", "EsperBlink", "SultaiMidrange", "MonoBlackMidrange",
            "AzoriusBlink", "AzoriusControl", "BorosLandDestruction", "Rhinos",
            "DomainZoo", "AzoriusLotusBelcher",
        });
    }

    /// <summary>#4886 — a player is offered only the decks a game plays in
    /// full: <see cref="BotDeckCatalog.Archetypes"/> leaves out every deck
    /// with a refused main-deck card, in a test process as in a client.</summary>
    [Fact]
    public void Archetypes_AreTheDecksAGamePlaysInFull()
    {
        BotDeckCatalog.Archetypes.Should().BeEquivalentTo(
            BotDeckCatalog.AllArchetypes.Where(a => BotDeckAvailability.Of(a).IsAvailable));
        BotDeckCatalog.Archetypes.Should().Contain(new[] { "Burn", "Yawg" }, "their cards are each proved in a real game");
        foreach (var archetype in BotDeckCatalog.Archetypes)
        {
            var deck = BotDeckAvailability.Of(archetype);
            deck.Refused.Should().BeEmpty($"{archetype} is offered to a player");
            deck.PlayableCards.Should().Be(deck.MainDeckCards);
        }
        BotDeckCatalog.AllArchetypes.Except(BotDeckCatalog.Archetypes).Should().OnlyContain(
            a => BotDeckAvailability.Of(a).Refused.Count > 0, "a deck is left out only for a card a game refuses");
        BotDeckCatalog.Get("Belcher").Should().NotBeEmpty("a deck that is not offered still has its list");
    }

    /// <summary>#4817 — a deck is judged for the table it will sit at: at
    /// three seats a game also refuses a card with a line that names
    /// opponents and has no three-seat proof, and the deck says so.</summary>
    [Fact]
    public void AtATableOfThree_ADeckAlsoLosesTheCardsNotProvedAtThreeSeats()
    {
        var cards = Majik.Core.CardData.EmbeddedCardRepository.Shared;
        foreach (var archetype in BotDeckCatalog.AllArchetypes)
        {
            var atTwo = BotDeckAvailability.Of(archetype, cards, seats: 2);
            atTwo.Should().BeEquivalentTo(BotDeckAvailability.Of(archetype), "a table of two is the answer with no number");
            var atThree = BotDeckAvailability.Of(archetype, cards, seats: 3);
            var more = atThree.Refused.Select(r => r.Name).Except(atTwo.Refused.Select(r => r.Name)).ToList();
            more.Should().BeEquivalentTo(
                BotDeckCatalog.Get(archetype).Distinct()
                    .Where(n => atTwo.Refused.All(r => r.Name != n) && Majik.Core.CardData.ThreeSeatProofs.RefusalOf(n) is not null),
                $"{archetype} loses at three seats exactly the cards with an unproved three-seat line");
            atThree.Refused.Where(r => more.Contains(r.Name)).Should().OnlyContain(r => r.NotProved);
            atThree.PlayableCards.Should().Be(atTwo.PlayableCards - atThree.Refused.Where(r => more.Contains(r.Name)).Sum(r => r.Copies));
        }
        // Burn's Goblin Guide names the defending player, whose proof waits for multi-defender combat (#4816).
        if (Majik.Core.CardData.ThreeSeatProofs.RefusalOf("Goblin Guide") is not null)
            BotDeckAvailability.Of("Burn", cards, seats: 3).Refused.Should().Contain(r => r.Name == "Goblin Guide" && r.Copies == 4);
    }

    [Fact]
    public void Label_StripsBotPrefix_AndSpacesName()
    {
        BotDeckCatalog.Label("BorosEnergy").Should().Be("Boros Energy");
        BotDeckCatalog.Label("DomainZoo").Should().Be("Domain Zoo");
    }

    [Fact]
    public void Get_ReturnsDeckListForKnownArchetype()
    {
        var list = BotDeckCatalog.Get("Burn");
        list.Should().NotBeEmpty();
    }

    [Fact]
    public void Get_UnknownArchetype_Throws()
    {
        var act = () => BotDeckCatalog.Get("Mystery");
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void DisplayName_KnownArchetypes_ContainsBotPrefix()
    {
        BotDeckCatalog.DisplayName("Burn").Should().Contain("Bot").And.Contain("Burn");
    }

    // ── Sideboard contract (deferral #8) ───────────────────────────────

    [Fact]
    public void GetSideboard_ReturnsFifteenCards_ForFilledArchetype()
    {
        // RubyStorm has Wishes maindeck, so its sideboard is load-bearing.
        BotDeckCatalog.GetSideboard("RubyStorm").Should().HaveCount(15);
        BotDeckCatalog.GetSideboard("Burn").Should().HaveCount(15);
    }

    [Fact]
    public void GetSideboard_UnknownArchetype_Throws()
    {
        var act = () => BotDeckCatalog.GetSideboard("Mystery");
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void GetSideboard_EveryKnownArchetype_IsEitherEmptyOrExactlyFifteen()
    {
        foreach (var archetype in BotDeckCatalog.AllArchetypes)
        {
            var sb = BotDeckCatalog.GetSideboard(archetype);
            sb.Should().NotBeNull();
            (sb.Count == 0 || sb.Count == 15).Should().BeTrue(
                $"archetype '{archetype}' sideboard must be empty (not yet filled) " +
                $"or a legal 15 cards, but had {sb.Count}");
        }
    }

    [Fact]
    public void GetSideboard_EveryKnownArchetype_IsFilled()
    {
        // All ~24 archetypes ship a 15-card sideboard. If a future archetype
        // is added without one, GetSideboard still returns empty (no crash) —
        // this test then flags that it needs a list.
        var unfilled = BotDeckCatalog.AllArchetypes
            .Where(a => BotDeckCatalog.GetSideboard(a).Count == 0)
            .ToList();

        unfilled.Should().BeEmpty(
            "every bot archetype should ship a 15-card sideboard; " +
            "unfilled archetypes default to empty and need a list");
    }
}
