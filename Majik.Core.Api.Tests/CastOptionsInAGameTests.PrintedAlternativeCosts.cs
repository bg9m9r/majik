using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 118.9 / 601.2b / 601.2h — a card's printed "You may [cost] rather than
/// pay this spell's mana cost" is one cast option on the priority prompt
/// (<c>Kind = "Alternative"</c>), and the cast asks what the cost takes
/// (#4804, #4169). Each card is played in a real game through the facade,
/// against its whole printed text.
/// </summary>
public partial class CastOptionsInAGameTests
{
    private const string Alternative = "alternative";

    private static (string, ZoneType)[] Hand(params string[] names) => names.Select(n => (n, ZoneType.Hand)).ToArray();

    private static readonly (string, ZoneType)[] Nothing = Array.Empty<(string, ZoneType)>();
    private static readonly CardSubtype[] NoLands = Array.Empty<CardSubtype>();

    /// <summary>Bob casts <paramref name="spell"/> once, as soon as he may.</summary>
    private static Func<PromptDto, Player, GameCommand?> BobCasts(Table t, ICard spell, Func<PromptDto, Player, GameCommand?> otherwise)
    {
        var cast = false;
        return (p, me) =>
        {
            if (ReferenceEquals(me, t.Bob) && !cast && p.LegalActions?.CastableCardIds.Contains(spell.InstanceId) == true)
            {
                cast = true;
                return new CastSpellCommand(spell.InstanceId, Array.Empty<Guid>(), null, null);
            }
            return otherwise(p, me);
        };
    }

    /// <summary>Answers a cost's choice prompt with the named cards (the
    /// default script takes the first candidates).</summary>
    private static Func<PromptDto, Player, GameCommand?> Choosing(Table t, params string[] names) => (p, me) =>
    {
        if (!ReferenceEquals(me, t.Alice) || !p.ExpectedKinds.Contains(nameof(ChoiceCommand))) return null;
        if (p.ChoiceView is not { } view || p.ChoiceOptions is not { } options) return null;
        if (p.Label?.Contains("to cast", StringComparison.Ordinal) != true) return null;
        var picks = names.Select(n => options.FirstOrDefault(o => o.Label.Contains(n, StringComparison.Ordinal))).ToList();
        return picks.Any(o => o is null) ? null : new ChoiceCommand(view.Kind, picks.Select(o => o!.Id).ToList());
    };

    /// <summary>The prompts that ask Alice what a cost takes (each seat also
    /// starts with seven Wastes in hand, so her cleanup step asks for a discard).</summary>
    private static List<PromptDto> ChoicePrompts(IEnumerable<PromptDto> prompts, Table t) =>
        prompts.Where(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChoiceCommand))
            && p.Label?.Contains("to cast", StringComparison.Ordinal) == true).ToList();

    // ---- Allosaurus Rider -------------------------------------------------

    [Fact]
    public async Task AllosaurusRider_IsCastByExilingTwoGreenCardsTheCasterChooses()
    {
        // "You may exile two green cards from your hand rather than pay this
        // spell's mana cost." Three green cards: the player chooses two.
        var t = Build(Hand("Allosaurus Rider", "Generous Ent", "Giant Growth", "Llanowar Elves"),
            new[] { CardSubtype.Forest, CardSubtype.Forest }, Nothing, NoLands);
        var rider = t.Find(t.Alice, "Allosaurus Rider");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, rider, Alternative),
            Choosing(t, "Giant Growth", "Llanowar Elves"));

        var option = Offered(prompts, rider, "Alternative");
        option.Should().NotBeNull("CR 118.9 — the printed alternative cost is offered: two lands cannot pay {5}{G}{G}");
        option!.Id.Should().Be(Alternative);
        option.ManaCost.Should().Be("{0}", "the exile is the whole cost");
        option.Label.Should().Be("Cast Allosaurus Rider: exile two green cards from your hand rather than pay this spell's mana cost");
        Offered(prompts, rider, "Normal").Should().BeNull("{5}{G}{G} cannot be paid");
        var choice = ChoicePrompts(prompts, t).Should().ContainSingle("CR 601.2h — the player chooses the two cards").Subject;
        choice.ChoiceView!.Min.Should().Be(2);
        choice.ChoiceView.Max.Should().Be(2);
        choice.ChoiceOptions!.Should().HaveCount(3, "every green card in hand but the Rider itself");
        choice.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "nothing is paid yet");

        rider.Zone.Should().Be(ZoneType.Battlefield);
        t.Find(t.Alice, "Giant Growth").Zone.Should().Be(ZoneType.Exile);
        t.Find(t.Alice, "Llanowar Elves").Zone.Should().Be(ZoneType.Exile);
        t.Find(t.Alice, "Generous Ent").Zone.Should().NotBe(ZoneType.Exile, "the card not chosen is not exiled");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was paid");
        // "Allosaurus Rider's power and toughness are each equal to 1 plus the number of lands you control."
        ((Permanent)rider).GetEffectivePower().Should().Be(3);
        ((Permanent)rider).GetEffectiveToughness().Should().Be(3);
    }

    [Fact]
    public async Task AllosaurusRider_IsNotOffered_WithOneGreenCardToExile()
    {
        var t = Build(Hand("Allosaurus Rider", "Giant Growth", "Opt"), NoLands, Nothing, NoLands);
        var rider = t.Find(t.Alice, "Allosaurus Rider");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, rider, "Alternative").Should().BeNull("CR 601.2b — one green card cannot pay for two");
        t.Find(t.Alice, "Giant Growth").Zone.Should().NotBe(ZoneType.Exile);
    }

    // ---- The Shoals -------------------------------------------------------

    [Fact]
    public async Task NourishingShoal_ExilesAGreenCard_AndXIsItsManaValue()
    {
        // "You may exile a green card with mana value X from your hand rather
        // than pay this spell's mana cost. You gain X life."
        var t = Build(Hand("Nourishing Shoal", "Autochthon Wurm", "Giant Growth"), NoLands, Nothing, NoLands);
        var shoal = t.Find(t.Alice, "Nourishing Shoal");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, shoal, Alternative),
            Choosing(t, "Autochthon Wurm"));

        Offered(prompts, shoal, "Alternative")!.ManaCost.Should().Be("{0}");
        ChoicePrompts(prompts, t).Should().ContainSingle("the player chooses which green card, and so X");
        prompts.Should().NotContain(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseXCommand)),
            "CR 107.3b — X is the exiled card's mana value, not announced");
        t.Find(t.Alice, "Autochthon Wurm").Zone.Should().Be(ZoneType.Exile);
        t.Find(t.Alice, "Giant Growth").Zone.Should().NotBe(ZoneType.Exile);
        t.Alice.LifeTotal.Should().Be(35, "X is 15, Autochthon Wurm's mana value");
        shoal.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task NourishingShoal_WithTheOtherCard_GainsThatCardsManaValue()
    {
        var t = Build(Hand("Nourishing Shoal", "Autochthon Wurm", "Giant Growth"), NoLands, Nothing, NoLands);
        var shoal = t.Find(t.Alice, "Nourishing Shoal");

        await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, shoal, Alternative), Choosing(t, "Giant Growth"));

        t.Alice.LifeTotal.Should().Be(21, "X is 1, Giant Growth's mana value");
        t.Find(t.Alice, "Giant Growth").Zone.Should().Be(ZoneType.Exile);
        t.Find(t.Alice, "Autochthon Wurm").Zone.Should().NotBe(ZoneType.Exile);
    }

    [Fact]
    public async Task DisruptingShoal_CountersASpellWhoseManaValueIsTheExiledCards()
    {
        // "You may exile a blue card with mana value X from your hand rather
        // than pay this spell's mana cost. Counter target spell if its mana value is X."
        var t = Build(Hand("Disrupting Shoal", "Opt", "Counterspell"), NoLands,
            Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var shoal = t.Find(t.Alice, "Disrupting Shoal");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, shoal, Alternative, when: () => bolt.Zone == ZoneType.Stack)),
            Choosing(t, "Opt"));

        Offered(prompts, shoal, "Alternative").Should().NotBeNull();
        t.Find(t.Alice, "Opt").Zone.Should().Be(ZoneType.Exile);
        t.Find(t.Alice, "Counterspell").Zone.Should().Be(ZoneType.Hand);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "X is 1 and Lightning Bolt's mana value is 1: it is countered");
    }

    [Fact]
    public async Task DisruptingShoal_DoesNotCounter_WhenTheExiledCardsManaValueDiffers()
    {
        var t = Build(Hand("Disrupting Shoal", "Opt", "Counterspell"), NoLands,
            Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var shoal = t.Find(t.Alice, "Disrupting Shoal");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, shoal, Alternative, when: () => bolt.Zone == ZoneType.Stack)),
            Choosing(t, "Counterspell"));

        t.Find(t.Alice, "Counterspell").Zone.Should().Be(ZoneType.Exile, "CR 601.2h — the cost was paid");
        t.Alice.LifeTotal.Should().Be(17, "X is 2 and Lightning Bolt's mana value is 1: it resolves");
    }

    [Fact]
    public async Task AShoal_IsNotOffered_WithNoCardOfItsColourToExile()
    {
        var t = Build(Hand("Nourishing Shoal", "Opt", "Lightning Bolt"), NoLands, Nothing, NoLands);
        var shoal = t.Find(t.Alice, "Nourishing Shoal");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, shoal, "Alternative").Should().BeNull("no green card is in hand, and the Shoal does not exile itself");
    }

    // ---- Daze -------------------------------------------------------------

    [Fact]
    public async Task Daze_ReturnsTheOnlyIsland_AndCountersASpellItsControllerCannotPayFor()
    {
        // "You may return an Island you control to its owner's hand rather than
        // pay this spell's mana cost. Counter target spell unless its controller pays {1}."
        var t = Build(Hand("Daze"), new[] { CardSubtype.Island },
            Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var daze = t.Find(t.Alice, "Daze");
        var bolt = t.Find(t.Bob, "Lightning Bolt");
        var island = t.Alice.Zones.Battlefield.GetCards().Single();

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, daze, Alternative, when: () => bolt.Zone == ZoneType.Stack)));

        var option = Offered(prompts, daze, "Alternative");
        option.Should().NotBeNull("one Island cannot pay {1}{U}; returning it can");
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Daze: return an Island you control to its owner's hand rather than pay this spell's mana cost");
        ChoicePrompts(prompts, t).Should().BeEmpty("with one Island there is nothing to choose");
        island.Zone.Should().Be(ZoneType.Hand, "the only Island is returned to its owner's hand");
        t.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "Bob tapped his only Mountain for the Bolt and cannot pay {1}");
        daze.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task Daze_DoesNotCounter_WhenTheSpellsControllerPays()
    {
        var t = Build(Hand("Daze"), new[] { CardSubtype.Island },
            Hand("Lightning Bolt"), new[] { CardSubtype.Mountain, CardSubtype.Mountain });
        var daze = t.Find(t.Alice, "Daze");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, daze, Alternative, when: () => bolt.Zone == ZoneType.Stack)));

        t.Alice.LifeTotal.Should().Be(17, "Bob pays {1} with his second Mountain and the Bolt resolves");
        t.Bob.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped);
    }

    [Fact]
    public async Task Daze_IsNotOffered_WithNoIsland()
    {
        var t = Build(Hand("Daze"), new[] { CardSubtype.Swamp },
            Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var daze = t.Find(t.Alice, "Daze");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1, BobCasts(t, bolt, (_, _) => null));

        Offered(prompts, daze, "Alternative").Should().BeNull("a Swamp is not an Island");
        t.Alice.LifeTotal.Should().Be(17);
    }

    // ---- Fireblast --------------------------------------------------------

    [Fact]
    public async Task Fireblast_IsCastBySacrificingTwoMountainsTheCasterChooses()
    {
        // "You may sacrifice two Mountains rather than pay this spell's mana
        // cost. Fireblast deals 4 damage to any target."
        var t = Build(Hand("Fireblast"), new[] { CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain },
            Nothing, NoLands);
        var fireblast = t.Find(t.Alice, "Fireblast");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, fireblast, Alternative));

        var option = Offered(prompts, fireblast, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        var choice = ChoicePrompts(prompts, t).Should().ContainSingle("with three Mountains the player chooses two (CR 601.2h)").Subject;
        choice.ChoiceView!.Min.Should().Be(2);
        choice.ChoiceOptions!.Should().HaveCount(3);
        t.Bob.LifeTotal.Should().Be(16, "Fireblast deals 4 damage");
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.HasSubtype(CardSubtype.Mountain)).Should().Be(2);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().ContainSingle()
            .Which.IsTapped.Should().BeFalse("no mana was paid");
        fireblast.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task Fireblast_IsNotOffered_WithOneMountain()
    {
        var t = Build(Hand("Fireblast"), new[] { CardSubtype.Mountain, CardSubtype.Forest }, Nothing, NoLands);
        var fireblast = t.Find(t.Alice, "Fireblast");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, fireblast, "Alternative").Should().BeNull("one Mountain cannot pay for two");
    }

    /// <summary>CR 118.9d / 601.2f — a cost increase applies to a spell cast
    /// for an alternative cost. CR 601.2g-h — mana abilities come before costs
    /// are paid, so a Mountain tapped for Trinisphere's {3} is then sacrificed.</summary>
    [Fact]
    public async Task Fireblast_UnderTrinisphere_PaysThreeMana_AndStillSacrificesTwoMountains()
    {
        var t = Build(Hand("Fireblast"), new[] { CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain },
            new[] { ("Trinisphere", ZoneType.Battlefield) }, NoLands);
        var fireblast = t.Find(t.Alice, "Fireblast");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, fireblast, Alternative));

        Offered(prompts, fireblast, "Alternative")!.ManaCost.Should().Be("{3}", "Trinisphere sets the least a spell costs");
        t.Bob.LifeTotal.Should().Be(16);
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.HasSubtype(CardSubtype.Mountain)).Should().Be(2);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().ContainSingle()
            .Which.IsTapped.Should().BeTrue("all three Mountains were tapped for {3}");
    }

    [Fact]
    public async Task ACancelledFireblast_SacrificesNothing_AndIsOfferedAgain()
    {
        var t = Build(Hand("Fireblast"), new[] { CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain },
            Nothing, NoLands);
        var fireblast = t.Find(t.Alice, "Fireblast");
        var cast = CastOnce(t, fireblast, Alternative);
        var casting = false;
        var cancelled = false;
        var offeredAfterCancel = false;
        ZoneType? zoneAfterCancel = null;

        await Play(t, firstSlot: 0, maxTurns: 1,
            (p, me) =>
            {
                if (cancelled) zoneAfterCancel ??= fireblast.Zone;
                if (cancelled && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == fireblast.InstanceId && o.Id == Alternative) == true)
                    offeredAfterCancel = true;
                var command = cast(p, me);
                if (command != null) casting = true;
                return command;
            },
            (p, me) =>
            {
                // The first casting prompt is the choice of Mountains.
                if (!casting || cancelled || !ReferenceEquals(me, t.Alice)) return null;
                p.ExpectedKinds.Should().Contain(nameof(ChoiceCommand));
                p.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "a casting prompt may be cancelled");
                cancelled = true;
                return new CancelCastCommand();
            });

        cancelled.Should().BeTrue();
        zoneAfterCancel.Should().Be(ZoneType.Hand, "CR 732.1 — the cancelled cast is reversed");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.HasSubtype(CardSubtype.Mountain)).Should().Be(3, "no Mountain was sacrificed");
        t.Bob.LifeTotal.Should().Be(20);
        offeredAfterCancel.Should().BeTrue("the alternative cost is still available");
    }

    // ---- Foil -------------------------------------------------------------

    [Fact]
    public async Task Foil_IsCastByDiscardingAnIslandCardAndAnotherCard()
    {
        // "You may discard an Island card and another card rather than pay
        // this spell's mana cost. Counter target spell."
        var t = Build(Hand("Foil", "Island", "Opt", "Giant Growth"), NoLands,
            Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var foil = t.Find(t.Alice, "Foil");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1,
            BobCasts(t, bolt, CastOnce(t, foil, Alternative, when: () => bolt.Zone == ZoneType.Stack)),
            Choosing(t, "Giant Growth"));

        var option = Offered(prompts, foil, "Alternative");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        var choice = ChoicePrompts(prompts, t).Should().ContainSingle(
            "the only Island card is taken without asking; the other card is chosen").Subject;
        choice.ChoiceOptions!.Select(o => o.Label).Should().NotContain(l => l.Contains("Island"),
            "the Island card pays the first part, so it is not \"another card\"");
        t.Find(t.Alice, "Island").Zone.Should().Be(ZoneType.Graveyard, "discarded");
        t.Find(t.Alice, "Giant Growth").Zone.Should().Be(ZoneType.Graveyard, "discarded");
        t.Find(t.Alice, "Opt").Zone.Should().Be(ZoneType.Hand);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "the Bolt is countered");
    }

    [Fact]
    public async Task Foil_IsNotOffered_WithoutAnIslandCard()
    {
        // An Island card with no other card to discard is PrintedAlternativeCostTests' case:
        // each seat here starts with seven Wastes in hand.
        var t = Build(Hand("Foil", "Opt", "Giant Growth"), NoLands, Hand("Lightning Bolt"), new[] { CardSubtype.Mountain });
        var foil = t.Find(t.Alice, "Foil");
        var bolt = t.Find(t.Bob, "Lightning Bolt");

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1, BobCasts(t, bolt, (_, _) => null));

        Offered(prompts, foil, "Alternative").Should().BeNull("no card in hand is an Island card");
        t.Alice.LifeTotal.Should().Be(17);
    }

    // ---- Snuff Out --------------------------------------------------------

    [Fact]
    public async Task SnuffOut_IsCastForFourLife_WhileItsCasterControlsASwamp()
    {
        // "If you control a Swamp, you may pay 4 life rather than pay this
        // spell's mana cost. Destroy target nonblack creature. It can't be regenerated."
        var t = Build(Hand("Snuff Out"), new[] { CardSubtype.Swamp },
            new[] { ("Grizzly Bears", ZoneType.Battlefield) }, NoLands);
        var snuffOut = t.Find(t.Alice, "Snuff Out");
        var bears = t.Find(t.Bob, "Grizzly Bears");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, snuffOut, Alternative));

        var option = Offered(prompts, snuffOut, "Alternative");
        option.Should().NotBeNull("one Swamp cannot pay {3}{B}; 4 life can");
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Cast Snuff Out: pay 4 life rather than pay this spell's mana cost");
        t.Alice.LifeTotal.Should().Be(16, "CR 601.2h — 4 life is paid as the spell is cast");
        bears.Zone.Should().Be(ZoneType.Graveyard, "the nonblack creature is destroyed");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was paid");
    }

    [Fact]
    public async Task SnuffOut_IsNotOffered_WhenTheOnlyCreatureIsBlack()
    {
        var t = Build(Hand("Snuff Out"), new[] { CardSubtype.Swamp },
            new[] { ("Typhoid Rats", ZoneType.Battlefield) }, NoLands);
        var snuffOut = t.Find(t.Alice, "Snuff Out");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, snuffOut, "Alternative").Should().BeNull("CR 601.2c — a black creature is not a legal target");
        t.Find(t.Bob, "Typhoid Rats").Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task SnuffOut_IsNotOffered_WithoutASwamp()
    {
        var t = Build(Hand("Snuff Out"), new[] { CardSubtype.Island },
            new[] { ("Grizzly Bears", ZoneType.Battlefield) }, NoLands);
        var snuffOut = t.Find(t.Alice, "Snuff Out");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, snuffOut, "Alternative").Should().BeNull("\"If you control a Swamp\"");
    }

    [Fact]
    public async Task SnuffOut_IsNotOffered_ToAPlayerWithLessThanFourLife()
    {
        var t = Build(Hand("Snuff Out"), new[] { CardSubtype.Swamp },
            new[] { ("Grizzly Bears", ZoneType.Battlefield) }, NoLands);
        t.Alice.LoseLife(17);
        var snuffOut = t.Find(t.Alice, "Snuff Out");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        Offered(prompts, snuffOut, "Alternative").Should().BeNull("CR 119.4 — a player with 3 life cannot pay 4");
    }
}
