using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3983 — the class "choose a card name" / "name a card" (CR 201.3): every
/// implemented card whose text says so asks its controller through the one name
/// prompt (<see cref="CardNameChoice"/>, any card's name; a bot names a card it
/// has seen). A card that chooses as it enters (CR 614.12) registers a
/// <see cref="ChooseCardNameReplacement"/> in the game build; a card that chooses
/// as it resolves is listed with the real-game test that proves it. No card
/// takes its name from a hook in the game build. <see cref="Known"/> only shrinks.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ChooseCardNameGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex NamesACard = new(
        @"\bchoose (?:a|any) (?:nonland )?card name\b|\bname a (?:nonland )?card\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Cards that choose the name as a spell or ability resolves, and
    /// the real-game test that proves it.</summary>
    private static readonly Dictionary<string, string> AskedAsItResolves = new(StringComparer.Ordinal)
    {
        ["Cabal Therapist"] = "NameACardInAGameTests.CabalTherapist_NamesLightningBolt_BobDiscardsBothCopies_AndKeepsTheShock",
        ["The Stone Brain"] = "EldraziTronSideboardArtifactsInAGameTests.TheStoneBrain_NamesACard_ExilesUpToFourFromGraveyardHandAndLibrary_AndTheyDrawForEachFromHand",
    };

    /// <summary>Implemented cards that still do not ask. Shrink-only.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal);

    private static IReadOnlyList<string> TheClass() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => NamesACard.IsMatch(e.OracleText ?? string.Empty))
            .Select(e => e.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    private static bool AsksAsItEnters(string name)
    {
        using var game = new TestGame();
        var owner = game.Alice;
        var services = game.Services;
        var card = game.Game.CreateCard(owner, name);
        return services.Replacements.Registered<ZoneMoveIntent>()
            .OfType<ChooseCardNameReplacement>()
            .Any(r => r.Applies(new ZoneMoveIntent(card, ZoneType.Hand, ZoneType.Battlefield, owner), Array.Empty<object>()));
    }

    [Fact]
    public void TheClass_IsFoundInTheCardData()
    {
        TheClass().Should().Contain(["Pithing Needle", "Meddling Mage", "Phyrexian Revoker", "Sorcerous Spyglass",
            "Anointed Peacekeeper", "Cabal Therapist", "The Stone Brain"]);
    }

    [Fact]
    public void EveryCardThatNamesACard_AsksThroughTheNamePrompt_OrIsKnown()
    {
        var notAsked = TheClass()
            .Where(n => !AskedAsItResolves.ContainsKey(n) && !AsksAsItEnters(n))
            .ToList();

        notAsked.Except(Known.Keys).Should().BeEmpty(
            "a card that names a card asks its controller (CR 201.3, 614.12): register CardNameChoice.AskAsItEnters, or ask with CardNameChoice.AskAsync and list the real-game test here");
        Known.Keys.Except(notAsked).Should().BeEmpty("a Known card that now asks leaves the list (shrink-only)");
        AskedAsItResolves.Keys.Except(TheClass()).Should().BeEmpty("the list names cards in the class");
    }

    // The game build of a card that names a card takes no name from outside:
    // no public Create overload has a name or name-selector parameter.
    [Fact]
    public void NoFactoryInTheClass_TakesItsNameFromAHook_OnItsPublicPath()
    {
        var factories = typeof(CardNameChoice).Assembly.GetTypes()
            .Select(t => (Type: t, Names: t.GetCustomAttributes<CardNameAttribute>().Select(a => a.Name).ToList()))
            .Where(x => x.Names.Intersect(TheClass()).Any())
            .ToList();
        factories.Should().NotBeEmpty();
        var hooks = factories
            .SelectMany(f => f.Type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "Create")
                .SelectMany(m => m.GetParameters())
                .Where(p => p.Name is "nameSelector" or "chosenName" or "game")
                .Select(p => $"{f.Type.Name}.{p.Member.Name}({p.Name})"))
            .ToList();
        hooks.Should().BeEmpty("the name is asked in the game, not handed in");
    }

    // The bot's naming policy: a card it has seen, an opponent's hand it can
    // see first, then permanents, then graveyard and exile; a land's name is
    // left out for "a nonland card name".
    [Fact]
    public void TheBotNames_ACardItHasSeen_TheRevealedHandFirst()
    {
        using var table = new TestGame();
        var alice = table.Alice;
        var bob = table.Bob;
        Card Put(string name, string cost, ZoneType zone, Majik.Core.Cards.Types.CardType type)
        {
            var c = type == Majik.Core.Cards.Types.CardType.Land ? (Card)new Land(name) : new Instant(name, cost);
            c.SetOwner(bob);
            c.SetController(bob);
            return table.Place(bob, c, zone);
        }
        var inHand = Put("Thoughtseize", "{B}", ZoneType.Hand, Majik.Core.Cards.Types.CardType.Instant);
        Put("Hidden Card", "{5}", ZoneType.Hand, Majik.Core.Cards.Types.CardType.Instant);
        Put("Lightning Bolt", "{R}", ZoneType.Graveyard, Majik.Core.Cards.Types.CardType.Instant);
        Put("Island", "", ZoneType.Battlefield, Majik.Core.Cards.Types.CardType.Land);
        var game = table.Context(alice);

        using (HandReveals.ShowTo(alice, new ICard[] { inHand }))
        {
            CardNameChoice.SuggestNames(game, alice, nonlandOnly: true).Should().Equal("Thoughtseize", "Lightning Bolt");
            CardNameChoice.SuggestNames(game, alice, nonlandOnly: false).Should().Equal("Thoughtseize", "Island", "Lightning Bolt");
        }
    }

    // A card an opponent exiled face down (Hideaway, foretell) is hidden from
    // the chooser (CR 406.3): the bot does not name it.
    [Fact]
    public void TheBotDoesNotName_ACardExiledFaceDown()
    {
        using var table = new TestGame();
        var alice = table.Alice;
        var bob = table.Bob;
        var hidden = new Instant("Hidden Exile", "{4}");
        hidden.SetOwner(bob);
        table.Place(bob, hidden, ZoneType.Exile);
        hidden.MarkExiledFaceDown(new[] { bob });
        var open = new Instant("Lightning Bolt", "{R}");
        open.SetOwner(bob);
        table.Place(bob, open, ZoneType.Exile);
        var game = table.Context(alice);

        CardNameChoice.SuggestNames(game, alice).Should().Equal("Lightning Bolt");
        CardNameChoice.SuggestNames(game, bob).Should().BeEmpty("Bob's own cards are not an opponent's");
    }

    [Fact]
    public void AnyCardsName_IsNameable_AWordThatIsNoCardsNameIsNot()
    {
        CardNameChoice.Nameable("lightning bolt", nonlandOnly: true).Should().Be("Lightning Bolt");
        CardNameChoice.IsNameable("Island", nonlandOnly: false).Should().BeTrue();
        CardNameChoice.IsNameable("Island", nonlandOnly: true).Should().BeFalse("a land's name is not a nonland card name");
        CardNameChoice.IsNameable("Not A Card Name", nonlandOnly: false).Should().BeFalse();
        CardNameChoice.IsNameable("", nonlandOnly: false).Should().BeFalse();
    }
}
