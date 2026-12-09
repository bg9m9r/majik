using Majik.Core.Game.Offering;
using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4700 / #4698 — widening the pool to Legacy and Vintage gave rows to 104
/// cards that already had a card definition, which makes them playable unless
/// they are refused. Each is proved in a real game, line by line (#4886), or refused:
/// <see cref="EveryCardTheWideningGaveARow_IsProved_OrRefused"/>.
/// </summary>
public sealed class PoolWideningCardsInAGameTests
{
    /// <summary>The names that had a definition and had no row before the widening.</summary>
    private static readonly string[] GivenARow =
    [
        "Aboleth Spawn", "Amped Raptor", "Animate Dead", "Berserk", "Brago, King Eternal", "Brain Freeze", "Brainstorm",
        "Bridge from Below", "Burning Wish", "Cabal Ritual", "Cabal Therapy", "Conversion", "Cunning Wish", "Dark Ritual",
        "Daze", "Death Wish", "Decree of Pain", "Dig Through Time", "Drifting Meadow", "Engineered Plague", "Exhume",
        "Eye of Ugin", "Field of the Dead", "Fireblast", "Foil", "Force of Will", "Fury", "Goblin Lackey",
        "Goblin Recruiter", "Goblin Sledder", "Goblin Welder", "Golgari Grave-Troll", "Grief", "Hammer of Nazahn",
        "Hogaak, Arisen Necropolis", "Karakas", "Lightning Rift", "Living Wish", "Lotus Petal",
        "Lurrus of the Dream-Den", "Mana Crypt", "Mana Vault", "Miscalculation", "Misdirection", "Mishra's Workshop",
        "Mizzix's Mastery", "Mother of Runes", "Mox Diamond", "Muxus, Goblin Grandee", "Mystic Sanctuary",
        "Mystical Tutor", "Nadu, Winged Wisdom", "Necropotence", "Null Rod", "Oko, Thief of Crowns", "Pernicious Deed",
        "Phlage, Titan of Fire's Fury", "Phyrexian Altar", "Phyrexian Walker", "Ponder", "Pyroblast", "Pyrokinesis",
        "Reanimate", "Red Elemental Blast", "Remote Isle", "Rite of Flame", "Sai of the Shinobi", "Seething Song",
        "Sensei's Divining Top", "Show and Tell", "Simian Spirit Guide", "Skullclamp", "Slippery Karst", "Smoke",
        "Smoldering Crater", "Snap", "Sneak Attack", "Snuff Out", "Sol Ring", "Spellseeker", "Sphere of Resistance",
        "Spiteful Prankster", "Stasis", "Static Orb", "Strip Mine", "Sulfuric Vortex", "Swords to Plowshares",
        "Tendrils of Agony", "The One Ring", "Tibalt's Trickery", "Treasure Cruise", "Underworld Breach",
        "Up the Beanstalk", "Uro, Titan of Nature's Wrath", "Urza's Bauble", "Vampiric Tutor", "Veteran Explorer",
        "Wasteland", "Wheel of Fortune", "Winter Orb", "Worldly Tutor", "Yawgmoth's Bargain", "Yawgmoth's Will",
        "Yorion, Sky Nomad",
    ];

    [Fact]
    public void EveryCardTheWideningGaveARow_IsProved_OrRefused()
    {
        var repo = EmbeddedCardRepository.Shared;
        GivenARow.Where(n => repo.GetByName(n) is null).Should().BeEmpty("each has a row");
        // #4886: proved is the card's done record, every printed line claimed
        // by a real-game test ([Validates], here and elsewhere); the engine
        // refuses the rest. A game that is not the harness's is asked.
        using var facade = GameFacade.Create(new Majik.Core.Game.GameSetup(
            [new Majik.Core.Game.SeatSetup("a", GivenARow.Select(n => DeckCardShellBuilder.Build(repo.GetByName(n)!)).ToList()),
             new Majik.Core.Game.SeatSetup("b", Array.Empty<ICard>())],
            repo, new Majik.Core.Game.GameOptions { UnprovedCardsArePlayable = false }));
        var playable = facade.Seats[0].Zones.GetZone(ZoneType.Library).GetCards()
            .Where(c => repo.IsImplemented(repo.GetByName(c.Name)!.Name) && CardImplementation.IsPlayable(c, out _))
            .Select(c => repo.GetByName(c.Name)!.Name).ToList();
        playable.Should().NotBeEmpty();
        playable.Where(n => !(CardRecords.All.GetValueOrDefault(n) is { } record && record.Lines.All(l => l.IsProved)))
            .Should().BeEmpty("a playable card has every printed line proved in a real game, or it is refused");
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private static Card[] Fill(TestGame g, Player p, ZoneType zone, params string[] names) =>
        names.Select(n => g.Place(p, n, zone)).ToArray();

    private static IActivatedAbility NonMana(ICard card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    private static Task<bool> Tap(TestGame g, Player p, ICard source) =>
        g.ActAsync(p, new PriorityAction.ActivateManaAbility(source, source.Abilities.OfType<IManaAbility>().First()));

    /// <summary>Casts with the alternative cost the priority prompt offers.</summary>
    private static Task<bool> CastWith(TestGame g, Player p, ICard card, string kind, params object[] targets)
    {
        foreach (var target in targets) g.Script(p).QueueTargets([target]);
        CastOption option;
        using (g.Game.EnterScope())
        {
            option = CastOptions.Candidates(p, g.Context(p)).First(o => ReferenceEquals(o.Card, card) && o.Kind == kind);
        }

        return g.ActAsync(p, new PriorityAction.CastSpell(card, [],
            AlternativeCost: option.Alternative, AdditionalCosts: option.Additional));
    }

    private static object OnStack(TestGame g, ICard card) =>
        g.Services.Stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single(s => ReferenceEquals(s.Card, card));

    /// <summary>Bob has a Grizzly Bears spell on the stack.</summary>
    private static async Task<(Card Card, object Spell)> BobCasts(TestGame g, string name, string mana)
    {
        var card = g.Place(g.Bob, name, ZoneType.Hand);
        g.SetTurn(g.Bob);
        g.AddMana(g.Bob, mana);
        (await g.CastAsync(g.Bob, card)).Should().BeTrue();
        return (card, OnStack(g, card));
    }

    // ── Mana ────────────────────────────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Dark Ritual", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Seething Song", 1)]
    public async Task Rituals_AddTheirMana()
    {
        var g = new TestGame();
        var ritual = g.Place(g.Alice, "Dark Ritual", ZoneType.Hand);
        var song = g.Place(g.Alice, "Seething Song", ZoneType.Hand);
        g.AddMana(g.Alice, "B");
        (await g.CastAsync(g.Alice, ritual)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.ManaPool.Black.Should().Be(3);

        g.AddMana(g.Alice, "R");
        (await g.CastAsync(g.Alice, song)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.ManaPool.Red.Should().Be(5);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Sol Ring", 1)]
    public async Task SolRing_TapsForTwo_AndPhyrexianWalker_CostsNothing()
    {
        var g = new TestGame();
        var ring = g.Place(g.Alice, "Sol Ring");
        var walker = g.Place(g.Alice, "Phyrexian Walker", ZoneType.Hand);
        (await Tap(g, g.Alice, ring)).Should().BeTrue();
        g.Alice.ManaPool.Colorless.Should().Be(2);
        ((Permanent)ring).IsTapped.Should().BeTrue();

        (await g.CastAsync(g.Alice, walker)).Should().BeTrue();
        await g.ResolveAsync();
        var body = (Creature)walker;
        body.Zone.Should().Be(ZoneType.Battlefield);
        (body.Power, body.Toughness).Should().Be((0, 3));
        g.Alice.ManaPool.Colorless.Should().Be(2, "it took none of the mana");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Lotus Petal", 1)]
    public async Task LotusPetal_SacrificeIsSeen()
    {
        var g = new TestGame();
        var petal = g.Place(g.Alice, "Lotus Petal");
        var sacrificed = g.Record<PermanentSacrificedEvent>();

        (await Tap(g, g.Alice, petal)).Should().BeTrue();
        sacrificed.Should().ContainSingle().Which.SacrificedCard.Should().BeSameAs(petal);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Lotus Petal", 1)]
    public async Task LotusPetal_IsSacrificedForOneManaOfTheChosenColor()
    {
        var g = new TestGame();
        var petal = g.Place(g.Alice, "Lotus Petal");
        var bolt = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);

        var red = petal.Abilities.OfType<ManaAbility>().Single(a => a.ManaGenerated.ToString().Contains('R'));
        (await g.ActAsync(g.Alice, new PriorityAction.ActivateManaAbility(petal, red))).Should().BeTrue();
        (await g.CastAsync(g.Alice, bolt, g.Bob)).Should().BeTrue();
        petal.Zone.Should().Be(ZoneType.Graveyard);
        await g.ResolveAsync();
        g.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Phyrexian Altar", 1)]
    public async Task PhyrexianAltar_SacrificesACreatureForMana()
    {
        var g = new TestGame();
        var altar = g.Place(g.Alice, "Phyrexian Altar");
        var bears = g.Place(g.Alice, "Grizzly Bears");
        var bolt = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);

        var red = altar.Abilities.OfType<ManaAbility>().Single(a => a.ManaGenerated.ToString().Contains('R'));
        (await g.ActAsync(g.Alice, new PriorityAction.ActivateManaAbility(altar, red))).Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        g.Alice.ManaPool.Red.Should().Be(1);
        (await g.CastAsync(g.Alice, bolt, g.Bob)).Should().BeTrue();
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Mishra's Workshop", 1)]
    public async Task MishrasWorkshop_ManaCastsArtifactSpellsOnly()
    {
        var g = new TestGame();
        var shop = g.Place(g.Alice, "Mishra's Workshop");
        var bears = g.Place(g.Alice, "Grizzly Bears", ZoneType.Hand);
        var sphere = g.Place(g.Alice, "Sphere of Resistance", ZoneType.Hand);
        g.Place(g.Alice, "Forest");

        (await g.CastAsync(g.Alice, bears)).Should().BeFalse("{1} cannot come from the Workshop");
        (await g.CastAsync(g.Alice, sphere)).Should().BeTrue();
        await g.ResolveAsync();
        sphere.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)shop).IsTapped.Should().BeTrue();
    }

    // ── Costs and statics ───────────────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Sphere of Resistance", 1)]
    public async Task SphereOfResistance_AddsOneToEverySpell_OfBothPlayers()
    {
        var g = new TestGame();
        g.Place(g.Bob, "Sphere of Resistance");
        var bolt = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);
        g.AddMana(g.Alice, "R");
        (await g.CastAsync(g.Alice, bolt, g.Bob)).Should().BeFalse("it costs {1}{R} now");
        g.AddMana(g.Alice, "1");
        (await g.CastAsync(g.Alice, bolt, g.Bob)).Should().BeTrue();

        var theirs = g.Place(g.Bob, "Lightning Bolt", ZoneType.Hand);
        g.AddMana(g.Bob, "R");
        (await g.CastAsync(g.Bob, theirs, g.Alice)).Should().BeFalse("the Sphere's controller pays it too");
    }

    // ── Alternative costs ───────────────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Force of Will", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Force of Will", 2)]
    public async Task ForceOfWill_PaysOneLifeAndExilesABlueCard_ToCounter()
    {
        var g = new TestGame();
        var force = g.Place(g.Alice, "Force of Will", ZoneType.Hand);
        var blue = g.Place(g.Alice, "Opt", ZoneType.Hand);
        var (bears, spell) = await BobCasts(g, "Grizzly Bears", "1G");

        (await CastWith(g, g.Alice, force, CastOptions.PitchKind, spell)).Should().BeTrue();
        g.Alice.LifeTotal.Should().Be(19);
        blue.Zone.Should().Be(ZoneType.Exile);
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    // CR 118.9 — the printed alternative costs read from the card text (#4804);
    // each card's cases are in CastOptionsInAGameTests.

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Daze", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Daze", 2)]
    public async Task Daze_ReturnsAnIsland_ToCounterUnlessItsControllerPaysOne()
    {
        var g = new TestGame();
        var daze = g.Place(g.Alice, "Daze", ZoneType.Hand);
        var island = g.Place(g.Alice, "Island");
        var (bears, spell) = await BobCasts(g, "Grizzly Bears", "1G");

        (await CastWith(g, g.Alice, daze, CastOptions.AlternativeKind, spell)).Should().BeTrue();
        island.Zone.Should().Be(ZoneType.Hand);
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard, "Bob has no {1} to pay");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Fireblast", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Fireblast", 2)]
    public async Task Fireblast_SacrificesTwoMountains_ToDealFour()
    {
        var g = new TestGame();
        var fireblast = g.Place(g.Alice, "Fireblast", ZoneType.Hand);
        var mountains = Fill(g, g.Alice, ZoneType.Battlefield, "Mountain", "Mountain");

        (await CastWith(g, g.Alice, fireblast, CastOptions.AlternativeKind, g.Bob)).Should().BeTrue();
        mountains.Should().OnlyContain(m => m.Zone == ZoneType.Graveyard);
        await g.ResolveAsync();
        g.Bob.LifeTotal.Should().Be(16);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Foil", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Foil", 2)]
    public async Task Foil_DiscardsAnIslandCardAndAnotherCard_ToCounter()
    {
        var g = new TestGame();
        var foil = g.Place(g.Alice, "Foil", ZoneType.Hand);
        var discarded = Fill(g, g.Alice, ZoneType.Hand, "Island", "Opt");
        var (bears, spell) = await BobCasts(g, "Grizzly Bears", "1G");

        (await CastWith(g, g.Alice, foil, CastOptions.AlternativeKind, spell)).Should().BeTrue();
        discarded.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard);
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snuff Out", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Snuff Out", 2)]
    public async Task SnuffOut_PaysFourLife_WithASwamp_ToDestroyANonblackCreature()
    {
        var g = new TestGame();
        var snuff = g.Place(g.Alice, "Snuff Out", ZoneType.Hand);
        g.Place(g.Alice, "Swamp");
        var bears = g.Place(g.Bob, "Grizzly Bears");

        (await CastWith(g, g.Alice, snuff, CastOptions.AlternativeKind, bears)).Should().BeTrue();
        g.Alice.LifeTotal.Should().Be(16);
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ── Refused: part of the text cannot be used ────────────────────────

    /// <summary>Owner decision, 2026-12-07: a card with a way to pay, or an
    /// ability, no player can use is refused, with the item that fixes it. The
    /// deck check and the card a game builds both say so.</summary>
    [Theory]
    [InlineData("Simian Spirit Guide", "#4824")]
    public void APartlyWorkingCard_IsRefused(string name, string item)
    {
        var g = new TestGame();
        var card = g.Place(g.Alice, name, ZoneType.Hand);

        CardImplementation.IsPlayable(card, out var reason).Should().BeFalse();
        reason.Should().Contain(item);
        DeckCheck.Problems([new(name, 4), new("Forest", 56)], [], Majik.Core.Rules.GameFormat.Legacy, EmbeddedCardRepository.Shared)
            .Should().ContainSingle(p => p.Kind == Majik.Core.Rules.DeckProblemKind.NotImplemented)
            .Which.CardName.Should().Be(name);
    }

    // CR 903.4b: a deck list cannot yet carry the colour chosen for these
    // commanders (#4829). None has a definition, so no game starts with one.
    [Theory]
    [InlineData("The Prismatic Piper")]
    [InlineData("Faceless One")]
    [InlineData("Clara Oswald")]
    public void ACommanderWhoseColourIsChosenBeforeTheGame_IsRefused(string name)
    {
        DeckCheck.Problems([new(name, 1, IsCommander: true), new("Wastes", 99)], [], Majik.Core.Rules.GameFormat.Commander, EmbeddedCardRepository.Shared)
            .Should().ContainSingle(p => p.Kind == Majik.Core.Rules.DeckProblemKind.NotImplemented)
            .Which.CardName.Should().Be(name);
    }

    // ── Counters and removal ────────────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Miscalculation", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Miscalculation", 2)]
    public async Task Miscalculation_CountersUnlessTwoIsPaid_AndCycles()
    {
        var g = new TestGame(alice: new(Deck: ["Forest"]));
        var calc = g.Place(g.Alice, "Miscalculation", ZoneType.Hand);
        var spare = g.Place(g.Alice, "Miscalculation", ZoneType.Hand);
        var (bears, spell) = await BobCasts(g, "Grizzly Bears", "1G");
        g.AddMana(g.Bob, "1");
        g.AddMana(g.Alice, "1U");
        (await g.CastAsync(g.Alice, calc, spell)).Should().BeTrue();
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard, "one mana is not {2}");

        g.AddMana(g.Alice, "2");
        (await g.ActivateAsync(g.Alice, NonMana(spare))).Should().BeTrue();
        spare.Zone.Should().Be(ZoneType.Graveyard);
        await g.ResolveAsync();
        g.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be("Forest");
    }

    [Theory]
    [InlineData("Pyroblast")]
    [InlineData("Red Elemental Blast")]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Pyroblast", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Pyroblast", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Pyroblast", 3)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Red Elemental Blast", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Red Elemental Blast", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Red Elemental Blast", 3)]
    public async Task ABlast_CountersABlueSpell_OrDestroysABluePermanent(string name)
    {
        var g = new TestGame();
        var counter = g.Place(g.Alice, name, ZoneType.Hand);
        var destroy = g.Place(g.Alice, name, ZoneType.Hand);
        var pirate = g.Place(g.Bob, "Lord of Atlantis");
        var (opt, spell) = await BobCasts(g, "Opt", "U");
        g.AddMana(g.Alice, "RR");

        g.Script(g.Alice).QueueMode(0);
        (await g.CastAsync(g.Alice, counter, spell)).Should().BeTrue();
        await g.ResolveAsync();
        opt.Zone.Should().Be(ZoneType.Graveyard);

        g.Script(g.Alice).QueueMode(1);
        (await g.CastAsync(g.Alice, destroy, pirate)).Should().BeTrue();
        await g.ResolveAsync();
        pirate.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Pyroblast", 3)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Red Elemental Blast", 3)]
    public async Task ABlast_LeavesWhatIsNotBlue()
    {
        var g = new TestGame();
        var pyro = g.Place(g.Alice, "Pyroblast", ZoneType.Hand);
        var reb = g.Place(g.Alice, "Red Elemental Blast", ZoneType.Hand);
        var bears = g.Place(g.Bob, "Grizzly Bears");
        g.AddMana(g.Alice, "RR");

        g.Script(g.Alice).QueueMode(1);
        (await g.CastAsync(g.Alice, reb, bears)).Should().BeFalse("\"target blue permanent\" cannot target it");
        g.Script(g.Alice).QueueMode(1);
        (await g.CastAsync(g.Alice, pyro, bears)).Should().BeTrue("\"target permanent\", destroyed only if blue");
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Swords to Plowshares", 1)]
    public async Task SwordsToPlowshares_ExilesAndItsControllerGainsItsPower()
    {
        var g = new TestGame();
        var swords = g.Place(g.Alice, "Swords to Plowshares", ZoneType.Hand);
        var giant = g.Place(g.Bob, "Hill Giant");
        g.AddMana(g.Alice, "W");

        (await g.CastAsync(g.Alice, swords, giant)).Should().BeTrue();
        await g.ResolveAsync();
        giant.Zone.Should().Be(ZoneType.Exile);
        g.Bob.LifeTotal.Should().Be(23);
        g.Alice.LifeTotal.Should().Be(20);
    }

    // ── Spells that read the turn ───────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Brainstorm", 1)]
    public async Task Brainstorm_DrawsThree_AndPutsTheTwoChosenBackInTheChosenOrder()
    {
        var g = new TestGame(alice: new(Deck: ["Forest", "Island", "Swamp", "Plains"]));
        var storm = g.Place(g.Alice, "Brainstorm", ZoneType.Hand);
        var held = g.Place(g.Alice, "Mountain", ZoneType.Hand);
        g.AddMana(g.Alice, "U");
        (await g.CastAsync(g.Alice, storm)).Should().BeTrue();
        g.Script(g.Alice).QueueChoice(offered => new[] { "Island", "Mountain" }
            .Select(n => offered.Single(o => ((ICard)o).Name == n)).ToList());

        await g.ResolveAsync();
        g.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().BeEquivalentTo("Forest", "Swamp");
        g.Alice.Zones.Library.GetCards().Select(c => c.Name).Should().Equal("Island", "Mountain", "Plains");
        held.Zone.Should().Be(ZoneType.Library);
    }

    [Theory]
    [InlineData("Mystical Tutor", "U")]
    [InlineData("Worldly Tutor", "G")]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Mystical Tutor", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Worldly Tutor", 1)]
    public async Task ATutor_ThatFindsNothing_StillShuffles(string tutor, string mana)
    {
        var g = new TestGame(alice: new(Deck: ["Forest", "Island"]));
        var card = g.Place(g.Alice, tutor, ZoneType.Hand);
        var shuffled = g.Record<LibraryShuffledEvent>();
        g.AddMana(g.Alice, mana);

        (await g.CastAsync(g.Alice, card)).Should().BeTrue();
        await g.ResolveAsync();
        shuffled.Should().ContainSingle();
    }

    // ── Tutors and wishes ───────────────────────────────────────────────

    [Theory]
    [InlineData("Mystical Tutor", "U", "Lightning Bolt", "Opt", 20)]
    [InlineData("Worldly Tutor", "G", "Grizzly Bears", "Hill Giant", 20)]
    [InlineData("Vampiric Tutor", "B", "Grizzly Bears", "Opt", 18)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Mystical Tutor", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Worldly Tutor", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Vampiric Tutor", 1)]
    public async Task ATutor_PutsTheCardTheControllerPicksOnTop(string tutor, string mana, string first, string second, int life)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [tutor], Battlefield: [mana switch { "U" => "Island", "G" => "Forest", _ => "Swamp" }], Library: [first, second]),
            new Seat());
        var wanted = t.In(t.Alice, ZoneType.Library, second);
        t.PreferTargets.Add(wanted.InstanceId);
        var spell = t.In(t.Alice, ZoneType.Hand, tutor);
        var revealed = new List<ICard>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => revealed.Add(e.Card));
        ICard? top = null;
        var lifeAfter = 0;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(spell),
            () => { top = t.Alice.Zones.Library.GetCards().First(); lifeAfter = t.Alice.LifeTotal; return null; }));

        t.Problems.Should().BeEmpty();
        top.Should().BeSameAs(wanted);
        lifeAfter.Should().Be(life);
        revealed.Should().Equal(tutor == "Vampiric Tutor" ? [] : new[] { wanted });
    }

    /// <summary>Treasure Cruise: "Delve. Draw three cards." Refused while
    /// delve could not be paid (#3858); with one Island the player exiles
    /// seven cards and draws three.</summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Treasure Cruise", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Treasure Cruise", 2)]
    public async Task TreasureCruise_Delve_PaysSevenOfItsCostAndDrawsThree()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Treasure Cruise"],
                Battlefield: ["Island"],
                Graveyard: Enumerable.Repeat("Shock", 7).ToArray(),
                Library: Enumerable.Repeat("Opt", 5).ToArray()),
            new Seat());
        var cruise = t.In(t.Alice, ZoneType.Hand, "Treasure Cruise");
        CardImplementation.IsPlayable(cruise, out _).Should().BeTrue("its delve can be paid");
        t.ChoiceTake = 7;
        var hand = t.Alice.Zones.Hand.GetCards().Count();

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cruise)));

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().ContainSingle(p => p.Label != null && p.Label.StartsWith("Delve:", StringComparison.Ordinal));
        t.Prompts.Last(p => p.ManaPayment is not null).ManaPayment!.RemainingCost.Should().Be("{U}", "seven exiled cards pay for {7}");
        cruise.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Exile.GetCards().Should().HaveCount(7);
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(hand - 1 + 3);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Spellseeker", 1)]
    public async Task Spellseeker_FindsAnInstantOrSorceryOfManaValueTwoOrLess()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Spellseeker"], Battlefield: ["Island", "Island", "Island"], Library: ["Opt", "Lightning Bolt", "Treasure Cruise"]),
            new Seat());
        var bolt = t.In(t.Alice, ZoneType.Library, "Lightning Bolt");
        var cruise = t.In(t.Alice, ZoneType.Library, "Treasure Cruise");
        t.PreferTargets.Add(cruise.InstanceId);
        t.PreferTargets.Add(bolt.InstanceId);
        var seeker = t.In(t.Alice, ZoneType.Hand, "Spellseeker");
        var revealed = new List<ICard>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => revealed.Add(e.Card));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(seeker)));

        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Hand);
        cruise.Zone.Should().Be(ZoneType.Library, "its mana value is 8");
        revealed.Should().Equal(bolt);
    }

    [Theory]
    [InlineData("Burning Wish", "1R", "Wrath of God", "Opt")]
    [InlineData("Cunning Wish", "2U", "Opt", "Wrath of God")]
    [InlineData("Living Wish", "1G", "Grizzly Bears", "Opt")]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Burning Wish", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Cunning Wish", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Living Wish", 1)]
    public async Task AWish_FetchesAMatchingSideboardCard_AndExilesItself(string wish, string mana, string wanted, string not)
    {
        var g = new TestGame(alice: new(Sideboard: [not, wanted]));
        var card = g.Place(g.Alice, wish, ZoneType.Hand);
        g.AddMana(g.Alice, mana);
        (await g.CastAsync(g.Alice, card)).Should().BeTrue();
        g.Script(g.Alice).QueueFromPile(offered =>
        {
            offered.Select(c => c.Name).Should().Equal([wanted]);
            return offered[0];
        });

        await g.ResolveAsync();
        g.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal(wanted);
        card.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Death Wish", 1)]
    public async Task DeathWish_FetchesAnyCard_HalvesLifeRoundedUp_AndExilesItself()
    {
        var g = new TestGame(alice: new(Life: 15, Sideboard: ["Forest"]));
        var wish = g.Place(g.Alice, "Death Wish", ZoneType.Hand);
        g.AddMana(g.Alice, "1BB");
        (await g.CastAsync(g.Alice, wish)).Should().BeTrue();
        g.Script(g.Alice).QueueFromPile(offered => offered[0]);

        await g.ResolveAsync();
        g.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal("Forest");
        g.Alice.LifeTotal.Should().Be(7);
        wish.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Veteran Explorer", 1)]
    public async Task VeteranExplorer_Dies_AndEachPlayerMayFetchTwoBasics()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Veteran Explorer", "Mountain"], Library: ["Forest", "Forest"]),
            new Seat(Library: ["Island", "Island"]));
        var explorer = t.In(t.Alice, ZoneType.Battlefield, "Veteran Explorer");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(explorer.InstanceId);
        var lands = (Alice: 0, Bob: 0);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(bolt),
            () =>
            {
                lands = (t.Alice.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land)),
                    t.Bob.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land)));
                return null;
            }));

        t.Problems.Should().BeEmpty();
        explorer.Zone.Should().Be(ZoneType.Graveyard);
        lands.Should().Be((3, 2));
    }

    // ── Permanents ──────────────────────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Goblin Sledder", 1)]
    public async Task GoblinSledder_SacrificesAGoblinToPumpTheTarget()
    {
        var g = new TestGame();
        var sledder = g.Place(g.Alice, "Goblin Sledder");
        var piker = g.Place(g.Alice, "Goblin Piker");
        var bears = (Creature)g.Place(g.Alice, "Grizzly Bears");
        g.Script(g.Alice).QueueFromBattlefield(piker);

        (await g.ActivateAsync(g.Alice, NonMana(sledder), bears)).Should().BeTrue();
        piker.Zone.Should().Be(ZoneType.Graveyard);
        sledder.Zone.Should().Be(ZoneType.Battlefield);
        await g.ResolveAsync();
        (bears.Power, bears.Toughness).Should().Be((3, 3));
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Karakas", 2)]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task Karakas_TapsForWhite_OrReturnsALegendaryCreature()
    {
        var g = new TestGame();
        var karakas = g.Place(g.Alice, "Karakas");
        var other = g.Place(g.Alice, "Karakas", ZoneType.Hand);
        var bears = g.Place(g.Bob, "Grizzly Bears");
        var thalia = g.Place(g.Bob, "Thalia, Guardian of Thraben");

        (await g.ActivateAsync(g.Alice, NonMana(karakas), bears)).Should().BeFalse("not legendary");
        (await g.ActivateAsync(g.Alice, NonMana(karakas), thalia)).Should().BeTrue();
        await g.ResolveAsync();
        thalia.Zone.Should().Be(ZoneType.Hand);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        other.Zone.Should().Be(ZoneType.Hand);
        ((Permanent)karakas).IsTapped.Should().BeTrue();
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Karakas", 1)]
    public async Task Karakas_TapsForWhite()
    {
        var g = new TestGame();
        var karakas = g.Place(g.Alice, "Karakas");

        (await Tap(g, g.Alice, karakas)).Should().BeTrue();
        g.Alice.ManaPool.White.Should().Be(1);
    }

    [Theory]
    [InlineData("Strip Mine", "Forest", true)]
    [InlineData("Wasteland", "Forest", false)]
    [InlineData("Wasteland", "Karakas", true)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Strip Mine", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Wasteland", 2)]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task AMine_IsSacrificedToDestroyALand(string mine, string target, bool legal)
    {
        var g = new TestGame();
        var source = g.Place(g.Alice, mine);
        var land = g.Place(g.Bob, target);

        (await g.ActivateAsync(g.Alice, NonMana(source), land)).Should().Be(legal);
        g.Services.Decisions.IllegalAnswers(Majik.Core.Decisions.SeatKind.Bot).Should().Be(legal ? 0 : 1);
        source.Zone.Should().Be(legal ? ZoneType.Graveyard : ZoneType.Battlefield, "the sacrifice is a cost");
        await g.ResolveAsync();
        land.Zone.Should().Be(legal ? ZoneType.Graveyard : ZoneType.Battlefield);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Strip Mine", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Wasteland", 1)]
    public async Task TheMines_TapForColorless()
    {
        var g = new TestGame();
        var mines = Fill(g, g.Alice, ZoneType.Battlefield, "Strip Mine", "Wasteland");

        foreach (var mine in mines) (await Tap(g, g.Alice, mine)).Should().BeTrue();
        g.Alice.ManaPool.Colorless.Should().Be(2);
    }

    [Theory]
    [InlineData("Drifting Meadow", "W")]
    [InlineData("Remote Isle", "U")]
    [InlineData("Slippery Karst", "G")]
    [InlineData("Smoldering Crater", "R")]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Drifting Meadow", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Drifting Meadow", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Drifting Meadow", 3)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Remote Isle", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Remote Isle", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Remote Isle", 3)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Slippery Karst", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Slippery Karst", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Slippery Karst", 3)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Smoldering Crater", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Smoldering Crater", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Smoldering Crater", 3)]
    public async Task ACyclingLand_EntersTapped_TapsForItsColor_AndCycles(string name, string color)
    {
        var g = new TestGame(alice: new(Deck: ["Forest"]));
        var played = g.Place(g.Alice, name, ZoneType.Hand);
        var cycled = g.Place(g.Alice, name, ZoneType.Hand);

        (await g.ActAsync(g.Alice, new PriorityAction.PlayLand(played))).Should().BeTrue();
        ((Permanent)played).IsTapped.Should().BeTrue();
        ((Permanent)played).Untap();
        (await Tap(g, g.Alice, played)).Should().BeTrue();
        g.Alice.ManaPool.ToString().Should().Contain(color);

        g.AddMana(g.Alice, "2");
        (await g.ActivateAsync(g.Alice, NonMana(cycled))).Should().BeTrue();
        cycled.Zone.Should().Be(ZoneType.Graveyard);
        await g.ResolveAsync();
        g.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be("Forest");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Lightning Rift", 1)]
    public async Task LightningRift_PaysOneOnACycle_ForTwoDamage()
    {
        var g = new TestGame(alice: new(Deck: ["Forest", "Forest"]));
        g.Place(g.Alice, "Lightning Rift");
        var isle = g.Place(g.Alice, "Remote Isle", ZoneType.Hand);
        g.AddMana(g.Alice, "3");
        g.Script(g.Alice).QueueTargets([g.Bob]);
        g.Script(g.Alice).QueueYesNo(true);

        (await g.ActivateAsync(g.Alice, NonMana(isle))).Should().BeTrue();
        await g.ResolveAsync();
        g.Bob.LifeTotal.Should().Be(18);
        g.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Field of the Dead", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Field of the Dead", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Field of the Dead", 3)]
    public async Task FieldOfTheDead_EntersTapped_AndMakesAZombieAtSevenNames()
    {
        var g = new TestGame();
        Fill(g, g.Alice, ZoneType.Battlefield, "Forest", "Island", "Swamp", "Mountain", "Plains");
        var field = g.Place(g.Alice, "Field of the Dead", ZoneType.Hand);

        (await g.ActAsync(g.Alice, new PriorityAction.PlayLand(field))).Should().BeTrue();
        await g.ResolveAsync();
        ((Permanent)field).IsTapped.Should().BeTrue();
        Zombies().Should().Be(0, "six names");

        g.Enter(g.Alice, "Wastes");
        await g.ResolveAsync();
        Zombies().Should().Be(1, "another land entered with seven names");

        ((Permanent)field).Untap();
        (await Tap(g, g.Alice, field)).Should().BeTrue();
        g.Alice.ManaPool.Colorless.Should().Be(1);

        int Zombies() => g.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Zombie");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Sneak Attack", 1)]
    public async Task SneakAttack_PutsAChosenCreatureWithHaste_AndSacrificesItAtEndStep()
    {
        var g = new TestGame();
        var sneak = g.Place(g.Alice, "Sneak Attack");
        var bears = g.Place(g.Alice, "Grizzly Bears", ZoneType.Hand);
        var giant = (Creature)g.Place(g.Alice, "Hill Giant", ZoneType.Hand);
        var sacrificed = g.Record<PermanentSacrificedEvent>();
        g.AddMana(g.Alice, "R");
        g.Script(g.Alice).QueueYesNo(true);
        g.Script(g.Alice).QueueFromHand(giant);

        (await g.ActivateAsync(g.Alice, NonMana(sneak))).Should().BeTrue();
        await g.ResolveAsync();
        giant.Zone.Should().Be(ZoneType.Battlefield);
        bears.Zone.Should().Be(ZoneType.Hand);
        g.Script(g.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(giant, g.Bob)]));
        await g.RunTurnAsync(g.Alice, turn: 1);
        g.Bob.LifeTotal.Should().Be(17, "haste");
        giant.Zone.Should().Be(ZoneType.Graveyard);
        sacrificed.Should().ContainSingle("it is sacrificed, not only put into the graveyard")
            .Which.SacrificedCard.Should().BeSameAs(giant);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Up the Beanstalk", 1)]
    public async Task UpTheBeanstalk_DrawsAsItEnters_AndForEachManaValueFiveSpell()
    {
        var g = new TestGame(alice: new(Deck: ["Forest", "Island", "Swamp"]));
        var stalk = g.Place(g.Alice, "Up the Beanstalk", ZoneType.Hand);
        var wurm = g.Place(g.Alice, "Craw Wurm", ZoneType.Hand);
        var bears = g.Place(g.Alice, "Grizzly Bears", ZoneType.Hand);
        g.AddMana(g.Alice, "1G");
        (await g.CastAsync(g.Alice, stalk)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.Zones.Library.GetCards().Should().HaveCount(2);

        g.AddMana(g.Alice, "4GG");
        (await g.CastAsync(g.Alice, wurm)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.Zones.Library.GetCards().Should().HaveCount(1);

        g.AddMana(g.Alice, "1G");
        (await g.CastAsync(g.Alice, bears)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.Zones.Library.GetCards().Should().HaveCount(1, "mana value 2");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Up the Beanstalk", 1)]
    public async Task UpTheBeanstalk_CountsTheXOfASpell()
    {
        var g = new TestGame(alice: new(Deck: ["Forest", "Island"]));
        g.Place(g.Alice, "Up the Beanstalk");
        var ballista = g.Place(g.Alice, "Walking Ballista", ZoneType.Hand);
        g.AddMana(g.Alice, "6");
        g.Script(g.Alice).QueueX(3);

        (await g.CastAsync(g.Alice, ballista)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.Zones.Library.GetCards().Should().HaveCount(1, "{X}{X} with X = 3 is mana value 6 (CR 202.3e)");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Bridge from Below", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Bridge from Below", 2)]
    public async Task BridgeFromBelow_MakesZombiesForYourDeaths_AndIsExiledByTheirs()
    {
        var g = new TestGame();
        var bridge = g.Place(g.Alice, "Bridge from Below", ZoneType.Graveyard);
        var mine = g.Place(g.Alice, "Grizzly Bears");
        var theirs = g.Place(g.Bob, "Grizzly Bears");
        var bolts = Fill(g, g.Alice, ZoneType.Hand, "Lightning Bolt", "Lightning Bolt");
        g.AddMana(g.Alice, "RR");

        (await g.CastAsync(g.Alice, bolts[0], mine)).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Zombie").Should().Be(1);
        bridge.Zone.Should().Be(ZoneType.Graveyard);

        (await g.CastAsync(g.Alice, bolts[1], theirs)).Should().BeTrue();
        await g.ResolveAsync();
        bridge.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Eye of Ugin", 1)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Eye of Ugin", 2)]
    public async Task EyeOfUgin_ReducesColorlessEldrazi_AndSearchesForAColorlessCreature()
    {
        var g = new TestGame(alice: new(Deck: ["Grizzly Bears", "Memnite"]));
        var eye = g.Place(g.Alice, "Eye of Ugin");
        var mimic = g.Place(g.Alice, "Eldrazi Mimic", ZoneType.Hand);
        var revealed = g.Record<CardRevealedEvent>();

        (await g.CastAsync(g.Alice, mimic)).Should().BeTrue("{2} less {2} is nothing");
        await g.ResolveAsync();

        g.AddMana(g.Alice, "7");
        (await g.ActivateAsync(g.Alice, NonMana(eye))).Should().BeTrue();
        await g.ResolveAsync();
        g.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal("Memnite");
        revealed.Select(e => e.Card.Name).Should().Equal("Memnite");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Bridge from Below", 2)]
    public async Task BridgeFromBelow_ReadsWhoseGraveyard_NotWhoControlledTheCreature()
    {
        var g = new TestGame();
        var bridge = g.Place(g.Alice, "Bridge from Below", ZoneType.Graveyard);
        // Bob's creature, under Alice's control.
        var theirs = g.Place(g.Alice, (Card)g.Game.CreateCard(g.Bob, "Grizzly Bears"));
        var bolt = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);
        g.AddMana(g.Alice, "R");
        theirs.Controller.Should().BeSameAs(g.Alice);
        theirs.Owner.Should().BeSameAs(g.Bob);

        (await g.CastAsync(g.Alice, bolt, theirs)).Should().BeTrue();
        await g.ResolveAsync();

        g.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Zombie");
        bridge.Zone.Should().Be(ZoneType.Exile, "it went to an opponent's graveyard");
    }

    // ── Elementals ──────────────────────────────────────────────────────

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Fury", 2)]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Fury", 3)]
    public async Task Fury_DividesFourDamage_AndCanBeEvokedByExilingARedCard()
    {
        var g = new TestGame();
        var fury = g.Place(g.Alice, "Fury", ZoneType.Hand);
        var red = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);
        var bears = g.Place(g.Bob, "Grizzly Bears");
        var elf = g.Place(g.Bob, "Llanowar Elves");

        var scope = g.Game.EnterScope();
        var kinds = CastOptions.Candidates(g.Alice, g.Context(g.Alice)).Where(o => ReferenceEquals(o.Card, fury)).Select(o => o.Kind).ToList();
        scope.Dispose();
        kinds.Should().Contain(CastOptions.EvokeKind);
        (await CastWith(g, g.Alice, fury, CastOptions.EvokeKind)).Should().BeTrue();
        red.Zone.Should().Be(ZoneType.Exile);
        g.Script(g.Alice).QueueTargets([bears, elf]);
        g.Script(g.Alice).QueueDamageDivision(2, 2);
        await g.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        elf.Zone.Should().Be(ZoneType.Graveyard);
        fury.Zone.Should().Be(ZoneType.Graveyard, "evoked");
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.Validates("Fury", 1)]
    public async Task Fury_DealsItsCombatDamageTwice()
    {
        var g = new TestGame();
        var fury = (Creature)g.Place(g.Alice, "Fury");
        g.Script(g.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(fury, g.Bob)]));

        await g.RunTurnAsync(g.Alice, turn: 1);

        g.Bob.LifeTotal.Should().Be(14, "double strike: 3 first-strike damage, then 3 regular damage (CR 702.4b)");
    }

}
