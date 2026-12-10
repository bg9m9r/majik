using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4815 — the lines that name what "an opponent controls" or what "your
/// opponents control", at a table of three (CR 102.2, 102.3): a permanent of
/// either opponent is a legal target and the controller's own is not, and
/// "your opponents" is both of them. Carol, the third seat, is the one
/// chosen: a "the other player" shortcut reaches only Bob. Each proof plays
/// the card built by name in a real game and is claimed in
/// <c>three-seat-proofs.tsv</c>.
/// </summary>
public class ThreeSeatAnOpponentControlsTests
{
    private const OpponentWordings An = OpponentWordings.AnOpponent;

    /// <summary>What a line does to the permanent it picks.</summary>
    public enum Hit { Exiled, Destroyed, Returned, Tapped, Weakened, Stolen }

    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player[] Everyone => [Alice, Bob, Carol];

    private Dictionary<Player, Card> GiveEach(string name, bool tapped = false)
    {
        var given = Everyone.ToDictionary(p => p, p => _game.Place(p, name));
        if (tapped) foreach (var card in given.Values) ((Permanent)card).Tap();
        return given;
    }

    /// <summary>Every request that offered Carol's permanent offered Bob's
    /// too, and never Alice's own (CR 102.2: an opponent is another player).</summary>
    private void OnlyTheOpponentsPermanentsWereOffered(Dictionary<Player, Card> each) =>
        _game.Script(Alice).TargetRequestsSeen
            .Where(r => r.LegalCandidates.Contains(each[Carol]))
            .Should().NotBeEmpty("Carol's permanent is one an opponent controls")
            .And.OnlyContain(r => r.LegalCandidates.Contains(each[Bob]) && !r.LegalCandidates.Contains(each[Alice]));

    private void WasHit(Card card, Hit how)
    {
        switch (how)
        {
            case Hit.Exiled: card.Zone.Should().Be(ZoneType.Exile); break;
            case Hit.Destroyed: card.Zone.Should().Be(ZoneType.Graveyard); break;
            case Hit.Returned: card.Zone.Should().Be(ZoneType.Hand); break;
            case Hit.Tapped: ((Permanent)card).IsTapped.Should().BeTrue(); break;
            case Hit.Weakened: ((Creature)card).Power.Should().BeLessThan(2); break;
            case Hit.Stolen: ((Permanent)card).Controller.Should().BeSameAs(Alice); break;
        }
    }

    private static void Untouched(Card card, Player owner, bool tapped)
    {
        card.Zone.Should().Be(ZoneType.Battlefield, $"{owner.Name}'s permanent was not chosen");
        var permanent = (Permanent)card;
        permanent.IsTapped.Should().Be(tapped, $"{owner.Name}'s permanent was not chosen");
        permanent.Controller.Should().BeSameAs(owner);
        if (permanent is Creature { Name: "Grizzly Bears" } bears) bears.Power.Should().Be(2);
    }

    private void OnlyCarolsWasHit(Dictionary<Player, Card> each, Hit how, bool tapped)
    {
        OnlyTheOpponentsPermanentsWereOffered(each);
        WasHit(each[Carol], how);
        Untouched(each[Bob], Bob, tapped);
        Untouched(each[Alice], Alice, tapped);
    }

    private static IActivatedAbility Activated(Card card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    // ── When this enters: target … an opponent controls ─────────────────

    [Theory]
    [ThreeSeatCase("Borrowed Time", 1, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Brutal Cathar // Moonrage Brute", 1, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Cast Out", 2, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Cogwork Wrestler", 2, An, "Grizzly Bears", false, Hit.Weakened)]
    [ThreeSeatCase("Conclave Tribunal", 2, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Conquering Manticore", 2, An, "Grizzly Bears", false, Hit.Stolen)]
    [ThreeSeatCase("Floodpits Drowner", 3, An, "Grizzly Bears", false, Hit.Tapped)]
    [ThreeSeatCase("Frost Lynx", 1, An, "Grizzly Bears", false, Hit.Tapped)]
    [ThreeSeatCase("Glass Casket", 1, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Harbinger of the Tides", 2, An, "Grizzly Bears", true, Hit.Returned)]
    [ThreeSeatCase("Leyline Binding", 3, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Magmatic Hellkite", 2, An, "Mutavault", false, Hit.Destroyed)]
    [ThreeSeatCase("Merfolk Trickster", 2, An, "Grizzly Bears", false, Hit.Tapped)]
    [ThreeSeatCase("Meteor Golem", 1, An, "Grizzly Bears", false, Hit.Destroyed)]
    [ThreeSeatCase("Portable Hole", 1, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Ravenous Chupacabra", 1, An, "Grizzly Bears", false, Hit.Destroyed)]
    [ThreeSeatCase("Reflector Mage", 1, An, "Grizzly Bears", false, Hit.Returned)]
    [ThreeSeatCase("Seal Away", 2, An, "Grizzly Bears", true, Hit.Exiled)]
    [ThreeSeatCase("Static Prison", 1, An, "Grizzly Bears", false, Hit.Exiled)]
    [ThreeSeatCase("Tidebinder Mage", 1, An, "Grizzly Bears", false, Hit.Tapped)]
    [ThreeSeatCase("Witch Enchanter // Witch-Blessed Meadow", 1, An, "Memnite", false, Hit.Destroyed)]
    public async Task WhenItEnters_ItTargetsAPermanentOfEitherOpponent(string card, string permanent, bool tapped, Hit how)
    {
        var each = GiveEach(permanent, tapped);
        _game.Script(Alice).QueueTargets([each[Carol]]);
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Carol).QueueYesNo(false);
        _game.Enter(Alice, card);

        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, how, tapped);
    }

    // ── Spells: target … an opponent controls ───────────────────────────

    [Theory]
    [ThreeSeatCase("Assassin's Trophy", 1, An, "BG", "Grizzly Bears", Hit.Destroyed)]
    [ThreeSeatCase("Feed the Swarm", 1, An, "1B", "Grizzly Bears", Hit.Destroyed)]
    [ThreeSeatCase("Into the Flood Maw", 2, An, "U", "Grizzly Bears", Hit.Returned)]
    [ThreeSeatCase("Sink into Stupor // Soporific Springs", 1, An, "1UU", "Grizzly Bears", Hit.Returned)]
    public async Task ASpell_TargetsAPermanentOfEitherOpponent(string card, string mana, string permanent, Hit how)
    {
        var each = GiveEach(permanent);
        var spell = _game.Place(Alice, card, ZoneType.Hand);
        _game.AddMana(Alice, mana);
        _game.Script(Carol).QueueYesNo(false);

        (await _game.CastAsync(Alice, spell, each[Carol])).Should().BeTrue($"{card} is cast");
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, how, tapped: false);
    }

    [Fact]
    [ThreeSeatProof("Beastie Beatdown", 1, An)]
    [ThreeSeatProof("Beastie Beatdown", 3, An)]
    public async Task BeastieBeatdown_FightsACreatureOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var spell = _game.Place(Alice, "Beastie Beatdown", ZoneType.Hand);
        _game.AddMana(Alice, "RG");

        (await _game.CastAsync(Alice, spell, each[Alice], each[Carol])).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyTheOpponentsPermanentsWereOffered(each);
        each[Carol].Zone.Should().Be(ZoneType.Graveyard, "Alice's Bears dealt 2 damage to it");
        each[Bob].Zone.Should().Be(ZoneType.Battlefield);
        each[Alice].Zone.Should().Be(ZoneType.Battlefield, "the damage goes one way");
    }

    /// <summary>Alice attacks Carol and targets Bob's creature: "an opponent
    /// controls", not only the defending player.</summary>
    [Fact]
    [ThreeSeatProof("Glorybringer", 2, An)]
    public async Task Glorybringer_Exerted_HitsACreatureOfEitherOpponent()
    {
        var glorybringer = (Creature)_game.Place(Alice, "Glorybringer");
        var each = GiveEach("Grizzly Bears");
        for (var i = 0; i < 2; i++) _game.Place(Alice, "Island", ZoneType.Library);
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(glorybringer, Carol)]));
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueTargets([each[Bob]]);

        await _game.RunTurnAsync(Alice);

        OnlyTheOpponentsPermanentsWereOffered(each);
        each[Bob].Zone.Should().Be(ZoneType.Graveyard, "4 damage to the creature chosen");
        each[Carol].Zone.Should().Be(ZoneType.Battlefield);
        each[Alice].Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── Activated abilities: target … an opponent controls ──────────────

    [Fact]
    [ThreeSeatProof("Demolition Field", 2, An)]
    public async Task DemolitionField_DestroysANonbasicLandOfEitherOpponent()
    {
        var each = GiveEach("Mutavault");
        var field = _game.Place(Alice, "Demolition Field");
        _game.AddMana(Alice, "2");
        _game.Script(Carol).QueueYesNo(false);
        _game.Script(Alice).QueueYesNo(false);

        (await _game.ActivateAsync(Alice, Activated(field), each[Carol])).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, Hit.Destroyed, tapped: false);
    }

    [Fact]
    [ThreeSeatProof("Ifnir Deadlands", 3, An)]
    public async Task IfnirDeadlands_ShrinksACreatureOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var deadlands = _game.Place(Alice, "Ifnir Deadlands");
        _game.AddMana(Alice, "2BB");
        _game.SetTurn(Alice, StepStateType.PreCombatMain);

        (await _game.ActivateAsync(Alice, Activated(deadlands), each[Carol])).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, Hit.Destroyed, tapped: false);
    }

    [Fact]
    [ThreeSeatProof("Boseiju, Who Endures", 2, An)]
    public async Task Boseiju_Channelled_DestroysANonbasicLandOfEitherOpponent()
    {
        var each = GiveEach("Mutavault");
        var boseiju = _game.Place(Alice, "Boseiju, Who Endures", ZoneType.Hand);
        _game.AddMana(Alice, "1G");
        _game.Script(Carol).QueueYesNo(false);

        (await _game.ActivateAsync(Alice, Activated(boseiju), each[Carol])).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, Hit.Destroyed, tapped: false);
    }

    // ── Your opponents' creatures ───────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Cower in Fear", 1, An)]
    public async Task CowerInFear_ShrinksTheCreaturesOfBothOpponents()
    {
        var each = GiveEach("Grizzly Bears");
        var spell = _game.Place(Alice, "Cower in Fear", ZoneType.Hand);
        _game.AddMana(Alice, "1BB");

        (await _game.CastAsync(Alice, spell)).Should().BeTrue();
        await _game.ResolveAsync();

        ((Creature)each[Bob]).Power.Should().Be(1);
        ((Creature)each[Carol]).Power.Should().Be(1, "Carol is an opponent too");
        ((Creature)each[Alice]).Power.Should().Be(2);
    }

    [Fact]
    [ThreeSeatProof("Waker of Waves", 1, An)]
    public void WakerOfWaves_WeakensTheCreaturesOfBothOpponents()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Place(Alice, "Waker of Waves");

        ((Creature)each[Bob]).Power.Should().Be(1);
        ((Creature)each[Carol]).Power.Should().Be(1, "Carol is an opponent too");
        ((Creature)each[Alice]).Power.Should().Be(2);
    }

    [Fact]
    [ThreeSeatProof("Massacre Wurm", 1, An)]
    [ThreeSeatProof("Massacre Wurm", 2, An)]
    public async Task MassacreWurm_KillsTheCreaturesOfBothOpponents_AndEachLosesLifeForTheirOwn()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Place(Carol, "Grizzly Bears");
        _game.Enter(Alice, "Massacre Wurm");

        await _game.ResolveAsync();

        each[Bob].Zone.Should().Be(ZoneType.Graveyard);
        each[Carol].Zone.Should().Be(ZoneType.Graveyard);
        each[Alice].Zone.Should().Be(ZoneType.Battlefield);
        Bob.LifeTotal.Should().Be(18, "one of Bob's creatures died");
        Carol.LifeTotal.Should().Be(16, "two of Carol's did: \"that player\" is the one whose creature died");
        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ThreeSeatProof("Thundermaw Hellkite", 3, An)]
    public async Task ThundermawHellkite_TapsTheFliersOfBothOpponents()
    {
        var each = GiveEach("Wind Drake");
        _game.Enter(Alice, "Thundermaw Hellkite");

        await _game.ResolveAsync();

        ((Permanent)each[Bob]).IsTapped.Should().BeTrue();
        ((Permanent)each[Carol]).IsTapped.Should().BeTrue("Carol is an opponent too");
        ((Permanent)each[Alice]).IsTapped.Should().BeFalse();
    }

    [Fact]
    [ThreeSeatProof("Nighthawk Scavenger", 2, An)]
    public void NighthawkScavenger_CountsTheGraveyardsOfBothOpponents()
    {
        _game.Place(Bob, "Grizzly Bears", ZoneType.Graveyard);
        _game.Place(Carol, "Lightning Bolt", ZoneType.Graveyard);
        _game.Place(Alice, "Forest", ZoneType.Graveyard);

        var scavenger = (Creature)_game.Place(Alice, "Nighthawk Scavenger");

        scavenger.Power.Should().Be(3, "1 plus creature (Bob's graveyard) and instant (Carol's); Alice's land is not counted");
    }

    // ── Permanents your opponents control enter tapped ──────────────────

    [Theory]
    [ThreeSeatCase("Thalia, Heretic Cathar", 2, An)]
    [ThreeSeatCase("Archon of Emeria", 3, An)]
    public async Task NonbasicLandsOfBothOpponents_EnterTapped(string card)
    {
        _game.Place(Alice, card);

        var bobs = (Permanent)await _game.EnterAsync(Bob, "Mutavault");
        var carols = (Permanent)await _game.EnterAsync(Carol, "Mutavault");
        var alices = (Permanent)await _game.EnterAsync(Alice, "Mutavault");
        var basic = (Permanent)await _game.EnterAsync(Carol, "Forest");

        bobs.IsTapped.Should().BeTrue();
        carols.IsTapped.Should().BeTrue("Carol is an opponent too");
        alices.IsTapped.Should().BeFalse();
        basic.IsTapped.Should().BeFalse("a basic land is not held");
    }

    [Fact]
    [ThreeSeatProof("Thalia, Heretic Cathar", 2, An)]
    public async Task Thalia_CreaturesOfBothOpponents_EnterTapped()
    {
        _game.Place(Alice, "Thalia, Heretic Cathar");

        var bobs = (Permanent)await _game.EnterAsync(Bob, "Grizzly Bears");
        var carols = (Permanent)await _game.EnterAsync(Carol, "Grizzly Bears");
        var alices = (Permanent)await _game.EnterAsync(Alice, "Grizzly Bears");

        bobs.IsTapped.Should().BeTrue();
        carols.IsTapped.Should().BeTrue("Carol is an opponent too");
        alices.IsTapped.Should().BeFalse();
    }

    // ── Your opponents' spells cost more ────────────────────────────────

    [Fact]
    [ThreeSeatProof("Aura of Silence", 1, An)]
    public async Task AuraOfSilence_TaxesTheArtifactSpellsOfBothOpponents()
    {
        _game.Place(Alice, "Aura of Silence");

        var turn = 1;
        foreach (var opponent in new[] { Bob, Carol })
        {
            _game.SetTurn(opponent, StepStateType.PreCombatMain, turn++);
            var memnite = _game.Place(opponent, "Memnite", ZoneType.Hand);
            (await _game.CastAsync(opponent, memnite)).Should().BeFalse($"{opponent.Name}'s Memnite costs {{2}}");
            _game.AddMana(opponent, "2");
            (await _game.CastAsync(opponent, memnite)).Should().BeTrue();
            await _game.ResolveAsync();
            opponent.ManaPool.Total.Should().Be(0, $"{opponent.Name} paid the two");
        }

        _game.SetTurn(Alice, StepStateType.PreCombatMain, turn);
        var mine = _game.Place(Alice, "Memnite", ZoneType.Hand);
        (await _game.CastAsync(Alice, mine)).Should().BeTrue("Alice's own spells cost what they print");
    }

    [Fact]
    [ThreeSeatProof("Solitary Sanctuary", 1, An)]
    [ThreeSeatProof("Solitary Sanctuary", 2, An)]
    public async Task SolitarySanctuary_TapsACreatureOfEitherOpponent_AndSeesItTapped()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Script(Alice).QueueTargets([each[Carol]]);
        _game.Script(Alice).QueueTargets([each[Alice]]);
        _game.Enter(Alice, "Solitary Sanctuary");

        await _game.ResolveAsync();

        OnlyTheOpponentsPermanentsWereOffered(each);
        ((Permanent)each[Carol]).IsTapped.Should().BeTrue();
        ((Permanent)each[Bob]).IsTapped.Should().BeFalse();
        ((Creature)each[Alice]).Power.Should().Be(3, "Alice tapped an untapped creature an opponent controls: Carol's");
    }

    [Fact]
    [ThreeSeatProof("Wistfulness", 1, An)]
    public async Task Wistfulness_CastWithGreen_ExilesAnArtifactOfEitherOpponent()
    {
        var each = GiveEach("Memnite");
        var wistfulness = _game.Place(Alice, "Wistfulness", ZoneType.Hand);
        _game.AddMana(Alice, "3GG");
        _game.Script(Alice).QueueTargets([each[Carol]]);

        (await _game.CastAsync(Alice, wistfulness)).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, Hit.Exiled, tapped: false);
    }

    [Fact]
    [ThreeSeatProof("Faebloom Trick", 1, An)]
    public async Task FaebloomTrick_TapsACreatureOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var trick = _game.Place(Alice, "Faebloom Trick", ZoneType.Hand);
        _game.AddMana(Alice, "2U");
        _game.Script(Alice).QueueTargets([each[Carol]]);

        (await _game.CastAsync(Alice, trick)).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, Hit.Tapped, tapped: false);
    }

    [Fact]
    [ThreeSeatProof("Brazen Borrower // Petty Theft", 4, An)]
    public async Task PettyTheft_ReturnsAPermanentOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var borrower = _game.Place(Alice, "Brazen Borrower // Petty Theft", ZoneType.Hand);
        _game.AddMana(Alice, "1U");
        _game.Script(Alice).QueueTargets([each[Carol]]);

        (await _game.ActAsync(Alice, new PriorityAction.CastSpell(borrower, [each[Carol]],
            AlternativeCost: new AdventureAlternativeCost(borrower.AdventureSpec!)))).Should().BeTrue();
        await _game.ResolveAsync();

        OnlyCarolsWasHit(each, Hit.Returned, tapped: false);
    }

    [Fact]
    [ThreeSeatProof("Lord Skitter, Sewer King", 1, An)]
    public async Task LordSkitter_ExilesACardFromEitherOpponentsGraveyard()
    {
        var buried = Everyone.ToDictionary(p => p, p => _game.Place(p, "Grizzly Bears", ZoneType.Graveyard));
        _game.Place(Alice, "Lord Skitter, Sewer King");
        _game.Script(Alice).QueueTargets([buried[Carol]]);

        await _game.EnterAsync(Alice, "Typhoid Rats");
        await _game.ResolveAsync();

        OnlyTheOpponentsPermanentsWereOffered(buried);
        buried[Carol].Zone.Should().Be(ZoneType.Exile);
        buried[Bob].Zone.Should().Be(ZoneType.Graveyard);
        buried[Alice].Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [ThreeSeatProof("Cryptic Command", 1, An, 3)]
    public async Task CrypticCommand_TapsTheCreaturesOfBothOpponents()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Place(Alice, "Island", ZoneType.Library);
        var command = _game.Place(Alice, "Cryptic Command", ZoneType.Hand);
        _game.AddMana(Alice, "1UUU");
        _game.Script(Alice).QueueModes(2, 3);

        (await _game.CastAsync(Alice, command)).Should().BeTrue();
        await _game.ResolveAsync();

        ((Permanent)each[Bob]).IsTapped.Should().BeTrue();
        ((Permanent)each[Carol]).IsTapped.Should().BeTrue("Carol is an opponent too");
        ((Permanent)each[Alice]).IsTapped.Should().BeFalse();
    }

    [Fact]
    [ThreeSeatProof("Plague Engineer", 3, An)]
    public async Task PlagueEngineer_ShrinksTheChosenTypeOfBothOpponents()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Script(Alice).QueueChoice(options => [options.First(o => o.ToString() == "Bear")]);

        await _game.EnterAsync(Alice, "Plague Engineer");

        ((Creature)each[Bob]).Power.Should().Be(1);
        ((Creature)each[Carol]).Power.Should().Be(1, "Carol is an opponent too");
        ((Creature)each[Alice]).Power.Should().Be(2);
    }

    // ── Your opponents can't ────────────────────────────────────────────

    private async Task<bool> BoltAsync(Player caster, object target)
    {
        var bolt = _game.Place(caster, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(caster, "R");
        var cast = await _game.CastAsync(caster, bolt, target);
        await _game.ResolveAsync();
        return cast;
    }

    [Theory]
    [ThreeSeatCase("Voice of Victory", 2, An)]
    public async Task DuringYourTurn_NeitherOpponentCastsASpell(string card)
    {
        _game.Place(Alice, card);

        _game.SetTurn(Alice, StepStateType.PreCombatMain, 1);
        (await BoltAsync(Bob, Alice)).Should().BeFalse("it is Alice's turn");
        (await BoltAsync(Carol, Alice)).Should().BeFalse("Carol is an opponent too");

        _game.SetTurn(Bob, StepStateType.PreCombatMain, 2);
        (await BoltAsync(Carol, Alice)).Should().BeTrue("it is Bob's turn, not Alice's");
        (await BoltAsync(Bob, Alice)).Should().BeTrue();
    }

    [Fact]
    [ThreeSeatProof("Void Winnower", 1, An)]
    public async Task VoidWinnower_NeitherOpponentCastsAnEvenSpell()
    {
        _game.Place(Alice, "Void Winnower");

        var turn = 1;
        foreach (var opponent in new[] { Bob, Carol })
        {
            _game.SetTurn(opponent, StepStateType.PreCombatMain, turn++);
            var bears = _game.Place(opponent, "Grizzly Bears", ZoneType.Hand);
            _game.AddMana(opponent, "1G");
            (await _game.CastAsync(opponent, bears)).Should().BeFalse($"{opponent.Name}'s Bears has mana value 2");
            (await BoltAsync(opponent, Alice)).Should().BeTrue("mana value 1 is odd");
        }

        _game.SetTurn(Alice, StepStateType.PreCombatMain, turn);
        var mine = _game.Place(Alice, "Grizzly Bears", ZoneType.Hand);
        _game.AddMana(Alice, "1G");
        (await _game.CastAsync(Alice, mine)).Should().BeTrue();
    }

    [Fact]
    [ThreeSeatProof("Drannith Magistrate", 1, An)]
    public async Task DrannithMagistrate_NeitherOpponentCastsFromTheGraveyard()
    {
        _game.Place(Alice, "Drannith Magistrate");

        async Task<bool> FlashBackAsync(Player player, int turn)
        {
            _game.SetTurn(player, StepStateType.PreCombatMain, turn);
            for (var i = 0; i < 2; i++) _game.Place(player, "Island", ZoneType.Library);
            for (var i = 0; i < 2; i++) _game.Place(player, "Forest", ZoneType.Hand);
            var looting = _game.Place(player, "Faithless Looting", ZoneType.Graveyard);
            _game.AddMana(player, "2R");
            var cast = await _game.ActAsync(player, new PriorityAction.CastSpell(looting, [],
                AlternativeCost: new FlashbackAlternativeCost(ManaCost.Parse("{2}{R}"))));
            await _game.ResolveAsync();
            return cast;
        }

        (await FlashBackAsync(Bob, 1)).Should().BeFalse();
        (await FlashBackAsync(Carol, 2)).Should().BeFalse("Carol is an opponent too");
        (await FlashBackAsync(Alice, 3)).Should().BeTrue("Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Ranger-Captain of Eos", 2, An)]
    public async Task RangerCaptain_Sacrificed_NeitherOpponentCastsANoncreatureSpell()
    {
        var captain = _game.Place(Alice, "Ranger-Captain of Eos");

        (await _game.ActivateAsync(Alice, Activated(captain))).Should().BeTrue();
        await _game.ResolveAsync();

        (await BoltAsync(Bob, Alice)).Should().BeFalse();
        (await BoltAsync(Carol, Alice)).Should().BeFalse("Carol is an opponent too");
        (await BoltAsync(Alice, Bob)).Should().BeTrue();
    }

    [Fact]
    [ThreeSeatProof("Roiling Vortex", 3, An)]
    public async Task RoilingVortex_NeitherOpponentGainsLife()
    {
        var vortex = _game.Place(Alice, "Roiling Vortex");
        _game.AddMana(Alice, "R");

        (await _game.ActivateAsync(Alice, Activated(vortex))).Should().BeTrue();
        await _game.ResolveAsync();
        foreach (var player in Everyone)
        {
            _game.PushSpell(Alice, new Sorcery("Probe", "{0}"), new Effect("probe", () => Fx.GainLife(player, 3)));
            await _game.ResolveAsync();
        }

        Bob.LifeTotal.Should().Be(20);
        Carol.LifeTotal.Should().Be(20, "Carol is an opponent too");
        Alice.LifeTotal.Should().Be(23);
    }

    [Fact]
    [ThreeSeatProof("Karn, the Great Creator", 1, An)]
    public async Task KarnTheGreatCreator_NeitherOpponentActivatesAnArtifact()
    {
        _game.Place(Alice, "Karn, the Great Creator");
        var baubles = Everyone.ToDictionary(p => p, p => _game.Place(p, "Mishra's Bauble"));

        (await _game.ActivateAsync(Bob, Activated(baubles[Bob]), Bob)).Should().BeFalse();
        (await _game.ActivateAsync(Carol, Activated(baubles[Carol]), Carol)).Should().BeFalse("Carol is an opponent too");
        (await _game.ActivateAsync(Alice, Activated(baubles[Alice]), Alice)).Should().BeTrue();
    }

    [Fact]
    [ThreeSeatProof("Vines of Vastwood", 2, An)]
    public async Task VinesOfVastwood_NeitherOpponentTargetsTheCreature()
    {
        var bears = _game.Place(Alice, "Grizzly Bears");
        var vines = _game.Place(Alice, "Vines of Vastwood", ZoneType.Hand);
        _game.AddMana(Alice, "G");
        (await _game.CastAsync(Alice, vines, bears)).Should().BeTrue();
        await _game.ResolveAsync();

        (await BoltAsync(Bob, bears)).Should().BeFalse();
        (await BoltAsync(Carol, bears)).Should().BeFalse("Carol is an opponent too");
        (await BoltAsync(Alice, bears)).Should().BeTrue("Alice is not her own opponent");
    }

    // ── Look at an opponent's hand ──────────────────────────────────────

    [Theory]
    [ThreeSeatCase("Anointed Peacekeeper", 2, An)]
    [ThreeSeatCase("Sorcerous Spyglass", 1, An)]
    public async Task AsItEnters_YouChooseWhichOpponentsHandToLookAt(string card)
    {
        IReadOnlyList<object>? offered = null;
        _game.Script(Alice).QueueChoice(options => { offered = options; return [Carol]; });
        _game.Script(Alice).QueueCardName("Lightning Bolt");

        await _game.EnterAsync(Alice, card);

        offered.Should().BeEquivalentTo(new object[] { Bob, Carol }, "either opponent's hand can be looked at");
    }

    [Fact]
    [ThreeSeatProof("Anointed Peacekeeper", 3, An)]
    public async Task AnointedPeacekeeper_TaxesTheNamedSpellOfBothOpponents()
    {
        _game.Script(Alice).QueueChoice(_ => [Carol]);
        _game.Script(Alice).QueueCardName("Lightning Bolt");
        await _game.EnterAsync(Alice, "Anointed Peacekeeper");

        foreach (var opponent in new[] { Bob, Carol })
        {
            var bolt = _game.Place(opponent, "Lightning Bolt", ZoneType.Hand);
            _game.AddMana(opponent, "R");
            (await _game.CastAsync(opponent, bolt, Alice)).Should().BeFalse($"{opponent.Name}'s Bolt costs {{2}} more");
            _game.AddMana(opponent, "2");
            (await _game.CastAsync(opponent, bolt, Alice)).Should().BeTrue();
            await _game.ResolveAsync();
        }

        (await BoltAsync(Alice, Bob)).Should().BeTrue("Alice's own spells cost what they print");
    }

    // ── Your opponents can't block ──────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Void Winnower", 2, An)]
    public async Task VoidWinnower_NeitherOpponentBlocksWithAnEvenCreature()
    {
        _game.Place(Alice, "Void Winnower");
        var attacker = (Creature)_game.Place(Alice, "Memnite");
        var each = GiveEach("Grizzly Bears");
        for (var i = 0; i < 4; i++) _game.Place(Alice, "Island", ZoneType.Library);

        var turn = 2;
        foreach (var opponent in new[] { Carol, Bob })
        {
            _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(attacker, opponent)]));
            _game.Script(opponent).QueueBlockers(new BlockPlan([new BlockerDeclaration((Creature)each[opponent], attacker)]));
            await _game.RunTurnAsync(Alice, turn);
            turn += 3;

            opponent.LifeTotal.Should().Be(19, $"{opponent.Name}'s Bears has mana value 2 and cannot block");
            attacker.Zone.Should().Be(ZoneType.Battlefield);
        }
    }
}
