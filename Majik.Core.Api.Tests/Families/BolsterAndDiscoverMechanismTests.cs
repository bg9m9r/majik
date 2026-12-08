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
}
