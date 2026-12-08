using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using static Majik.Core.Api.Tests.Families.KeywordActionProof;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4928 — the mechanism proofs of bolster (CR 701.39) and discover
/// (CR 701.57), in real games with the printed cards. A done record that cites
/// one of these families leans on them for the copies, replacement effects and
/// zone changes of its line; the card itself is played by
/// <see cref="BolsterAndDiscoverLinesInAGameTests"/>.
/// </summary>
public sealed class BolsterAndDiscoverMechanismTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 20).ToArray();

    private static TestSeat Deck() => new(Deck: Library);

    private static string Mana(string name) =>
        (EmbeddedCardRepository.Shared.GetByName(name)!.ManaCost ?? "")
            .Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    private static async Task<Card> Cast(TestGame game, Player player, string name, params object[] targets)
    {
        var card = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, Mana(name));
        (await game.CastAsync(player, card, targets)).Should().BeTrue($"{name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
        return card;
    }

    /// <summary>The spell is cast, then copied by Reverberate, and both resolve.</summary>
    private static async Task CastAndCopy(TestGame game, string name)
    {
        await Cast(game, game.Alice, name);
        var spell = game.Services.Stack.GetAll().Single();
        var reverberate = game.Place(game.Alice, "Reverberate", ZoneType.Hand);
        game.AddMana(game.Alice, "RR");
        game.Script(game.Alice).QueueTargets([spell]);
        (await game.CastAsync(game.Alice, reverberate)).Should().BeTrue("Reverberate copies the spell");
        await game.ResolveAsync();
    }

    private static void Leave(TestGame game, ICard card, ZoneType to = ZoneType.Graveyard)
    {
        using var scope = game.Game.EnterScope();
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, to);
    }

    private static int Counters(Permanent permanent) => permanent.Counters.Count(CounterType.PlusOnePlusOne);

    // ── Bolster (CR 701.39) ─────────────────────────────────────────────

    [Fact]
    [ProvesKeywordAction(F.Bolster, KeywordActionProof.Action)]
    public async Task Bolster_PutsTheCountersOnTheCreatureWithTheLeastToughness_AsItIsNow_AndThePlayerChoosesAmongTies()
    {
        using var game = new TestGame(Deck(), Deck());
        var seen = game.Record<KeywordActionEvent>();

        // CR 701.39a with no creature: nothing is chosen, and she bolstered.
        game.Place(game.Alice, "Hardened Scales");
        var theirs = (Creature)game.Place(game.Bob, "Memnite");
        await Cast(game, game.Alice, "Cached Defenses");
        await game.ResolveAsync();
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Bolster && e.Player == game.Alice && e.Amount == 3 && e.Objects.Count == 0);
        Counters(theirs).Should().Be(0, "the other player's creature is not one she controls");
        Leave(game, game.Alice.Zones.Battlefield.GetCards().Single());

        // "a creature you control with the least toughness": the 2/2, not the 3/3.
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        seen.Clear();
        await Cast(game, game.Alice, "Cached Defenses");
        await game.ResolveAsync();
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Bolster && e.Player == game.Alice && e.Amount == 3 && e.Objects.Single() == bears);
        Counters(bears).Should().Be(3);
        (bears.Power, bears.Toughness).Should().Be((5, 5));
        Counters(giant).Should().Be(0);
        game.Script(game.Alice).TargetRequestsSeen.Should().BeEmpty("bolster targets nothing (CR 115.10a)");

        // Toughness as it is now (CR 613.4): the Bears are 5/5, so the 3/3 is next.
        using var scope = game.Game.EnterScope();
        (await BolsterAction.BolsterAsync(game.Alice, 1)).Should().BeSameAs(giant);
        Counters(giant).Should().Be(1);

        // "or tied for least toughness": the Giant is 4/4; two 4/4s are tied and
        // she chooses, among those two only.
        var other = (Creature)game.Place(game.Alice, "Hill Giant");
        CountersService.Add(other, CounterType.PlusOnePlusOne, 1);
        IReadOnlyList<ICard>? offered = null;
        game.Script(game.Alice).QueueFromBattlefield(tied => { offered = tied; return other; });
        (await BolsterAction.BolsterAsync(game.Alice, 1, game.Script(game.Alice))).Should().BeSameAs(other);
        offered.Should().BeEquivalentTo([giant, other]);
        Counters(other).Should().Be(2);
        Counters(giant).Should().Be(1);

        // The largest N the family claims.
        seen.Clear();
        (await BolsterAction.BolsterAsync(game.Alice, F.Get(F.Bolster).MaxAmount)).Should().BeSameAs(giant);
        Counters(giant).Should().Be(1 + F.Get(F.Bolster).MaxAmount);
        seen.Select(e => (e.Action, e.Amount)).Should().Equal((F.Bolster, F.Get(F.Bolster).MaxAmount));
        Counters(theirs).Should().Be(0);
    }

    [Fact]
    [ProvesKeywordAction(F.Bolster, Replacement)]
    public async Task Bolster_HardenedScalesAddsACounter()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, "Hardened Scales");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");

        await Cast(game, game.Alice, "Cached Defenses");
        await game.ResolveAsync();

        Counters(bears).Should().Be(4, "that many plus one (CR 614.1a)");
    }

    [Fact]
    [ProvesKeywordAction(F.Bolster, Copy)]
    public async Task Bolster_ACopiedSpellBolstersToo_AndChoosesAfresh()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");

        await CastAndCopy(game, "Cached Defenses");

        // CR 707.10 — the copy resolves first: the 2/2 becomes 5/5. The choice
        // is made as each one resolves (CR 608.2), so the spell finds the 3/3.
        seen.Select(e => (e.Action, e.Amount, e.Objects.Single())).Should().Equal(
            (F.Bolster, 3, bears), (F.Bolster, 3, giant));
        Counters(bears).Should().Be(3);
        Counters(giant).Should().Be(3);
    }

    [Fact]
    [ProvesKeywordAction(F.Bolster, ZoneChange)]
    public async Task Bolster_StillHappensWhenItsSourceHasLeft_AndACreatureThatLeftIsNotChosen()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");

        // CR 603.6c, 113.7a — "When this creature dies": the trigger resolves
        // from the graveyard, and the dead creature is no creature she controls.
        var captain = (Creature)game.Place(game.Alice, "Abzan Skycaptain");
        Leave(game, captain);
        await game.ResolveAsync();
        Counters(giant).Should().Be(2);
        Counters(captain).Should().Be(0);

        // CR 113.7a — an "enters" trigger whose source left before it resolved:
        // the 2/2 that would have been chosen is gone (CR 400.7), the 5/5 is not.
        var mage = await game.EnterAsync(game.Alice, "Sandcrafter Mage");
        Leave(game, mage, ZoneType.Hand);
        await game.ResolveAsync();
        Counters(giant).Should().Be(3);
        seen.Select(e => (e.Action, e.Player, e.Amount, e.Objects.Single())).Should().Equal(
            (F.Bolster, game.Alice, 2, giant), (F.Bolster, game.Alice, 1, giant));
    }

    // ── Discover (CR 701.57) ────────────────────────────────────────────

    private static TestSeat Top(params string[] top) => new(Deck: [.. top, .. Enumerable.Repeat("Wastes", 10)]);

    private static List<string> LibraryOf(Player player) => player.Zones.Library.GetCards().Select(c => c.Name).ToList();

    private static ICard In(Player player, ZoneType zone, string name) =>
        player.Zones.GetZone(zone).GetCards().Single(c => c.Name == name);

    /// <summary>A spell of the test's whose one instruction is "discover N".</summary>
    private static async Task Discover(TestGame game, Player player, int count)
    {
        game.PushSpell(player, game.Game.CreateCard(player, "Shock"), new DiscoverEffect(count));
        await game.ResolveAsync();
    }

    [Fact]
    [ProvesKeywordAction(F.Discover, KeywordActionProof.Action)]
    public async Task Discover_ExilesUntilANonlandCardOfManaValueNOrLess_CastsItFreeOrPutsItIntoTheHand_AndBottomsTheRest()
    {
        // Mana value 4, 3, 2 under a land.
        using var game = new TestGame(Top("Wastes", "Hill Giant", "Centaur Courser", "Grizzly Bears"), Top("Centaur Courser"));
        var seen = game.Record<KeywordActionEvent>();

        // CR 701.57a — discover 3: the land and the 4 are passed over, the 3
        // is "mana value N or less". She casts it without paying.
        game.Script(game.Alice).QueueYesNo(true);
        Leave(game, game.Place(game.Alice, "Primordial Gnawer"));
        await game.ResolveAsync();

        var ogre = In(game.Alice, ZoneType.Battlefield, "Centaur Courser");
        ((Card)ogre).WasCast.Should().BeTrue("it was cast, not put onto the battlefield");
        game.Alice.ManaPool.Total.Should().Be(0);
        game.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        var library = LibraryOf(game.Alice);
        library.Should().HaveCount(13);
        library[0].Should().Be("Grizzly Bears", "the exiling stopped at the discovered card");
        library.Skip(11).Should().BeEquivalentTo(["Wastes", "Hill Giant"], "the rest go on the bottom");
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Discover && e.Player == game.Alice && e.Amount == 3 && e.Objects.Single() == ogre);
        LibraryOf(game.Bob).Should().HaveCount(11, "\"your library\"");

        // "If you don't cast it, put that card into your hand."
        seen.Clear();
        game.Script(game.Alice).QueueYesNo(false);
        Leave(game, game.Place(game.Alice, "Primordial Gnawer"));
        await game.ResolveAsync();

        var bears = In(game.Alice, ZoneType.Hand, "Grizzly Bears");
        LibraryOf(game.Alice).Should().HaveCount(12);
        seen.Should().ContainSingle().Which.Objects.Should().Equal([bears], "the discovered card, cast or not (CR 701.57c)");

        // CR 701.57b — no such card in the library (the 4 is the only nonland
        // card left): every card is exiled and put back, and she discovered.
        seen.Clear();
        Leave(game, game.Place(game.Alice, "Primordial Gnawer"));
        await game.ResolveAsync();

        LibraryOf(game.Alice).Should().HaveCount(12).And.Contain("Hill Giant");
        game.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        game.Alice.Zones.Hand.GetCards().Should().Equal(bears);
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Discover && e.Amount == 3 && e.Objects.Count == 0);
    }

    [Fact]
    public async Task Discover_TheSmallestAndTheLargestNumberTheFamilyClaims()
    {
        // Mana value 11, 8, 1.
        using var game = new TestGame(Top("Darksteel Colossus", "Scaled Wurm", "Eager Cadet"));
        var seen = game.Record<KeywordActionEvent>();
        var max = F.Get(F.Discover).MaxAmount;

        game.Script(game.Alice).QueueYesNo(false);
        await Discover(game, game.Alice, max);
        var wurm = In(game.Alice, ZoneType.Hand, "Scaled Wurm");

        game.Script(game.Alice).QueueYesNo(true);
        await Discover(game, game.Alice, 1);
        var cadet = In(game.Alice, ZoneType.Battlefield, "Eager Cadet");

        seen.Select(e => (e.Action, e.Amount, e.Objects.Single())).Should().Equal((F.Discover, max, wurm), (F.Discover, 1, cadet));
        LibraryOf(game.Alice).Should().HaveCount(11).And.Contain("Darksteel Colossus");
    }

    [Fact]
    public async Task Discover_TheCardIsCastWithItsTargets_AndACardThatCannotBeCastIsPutIntoTheHand()
    {
        using var game = new TestGame(Top("Lightning Bolt", "Pacifism"), Top());

        // CR 601.2c — the spell cast this way has its targets chosen as it is cast.
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([game.Bob]);
        await Discover(game, game.Alice, 3);
        game.Bob.LifeTotal.Should().Be(17);
        In(game.Alice, ZoneType.Graveyard, "Lightning Bolt");

        // An Aura with no creature to enchant can't be cast (CR 303.4a, 601.2c):
        // "If you don't cast it, put that card into your hand."
        game.Script(game.Alice).QueueYesNo(true);
        await Discover(game, game.Alice, 3);
        In(game.Alice, ZoneType.Hand, "Pacifism");
        game.Alice.Zones.Exile.GetCards().Should().BeEmpty();
    }

    [Fact]
    [ProvesKeywordAction(F.Discover, ZoneChange)]
    public async Task Discover_StillHappensWhenItsSourceHasLeft_AndTheCardIsCastOnAnotherPlayersTurn()
    {
        using var game = new TestGame(Top("Centaur Courser", "Hill Giant"), Top());
        var seen = game.Record<KeywordActionEvent>();
        var casts = game.Record<Majik.Core.Domain.DomainEvents.SpellCastEvent>();

        // CR 603.6c, 113.7a — "When this creature dies": the trigger resolves
        // with its source in the graveyard. CR 608.2g — the card is cast as
        // the ability resolves, whatever its type and whoever's turn it is.
        game.SetTurn(game.Bob);
        game.Script(game.Alice).QueueYesNo(true);
        Leave(game, game.Place(game.Alice, "Primordial Gnawer"));
        await game.ResolveAsync();
        var ogre = In(game.Alice, ZoneType.Battlefield, "Centaur Courser");
        casts.Should().ContainSingle().Which.Spell.Controller.Should().BeSameAs(game.Alice);

        // CR 113.7a — an "enters" trigger whose source left before it resolved.
        game.SetTurn(game.Alice);
        game.Script(game.Alice).QueueYesNo(true);
        var carnosaur = await game.EnterAsync(game.Alice, "Trumpeting Carnosaur");
        Leave(game, carnosaur, ZoneType.Hand);
        await game.ResolveAsync();
        var giant = In(game.Alice, ZoneType.Battlefield, "Hill Giant");

        seen.Select(e => (e.Action, e.Player, e.Amount, e.Objects.Single())).Should().Equal(
            (F.Discover, game.Alice, 3, ogre), (F.Discover, game.Alice, 5, giant));
    }
}
