using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4815 — the "an opponent" lines that cannot be proved at three seats
/// today, each for a reason with its own open issue
/// (<see cref="UnprovedThreeSeatLines.AnOpponent"/>). Each test states the
/// printed outcome and expects it to fail: the day the engine gets it right
/// the test fails, the marker goes, the test takes a
/// <see cref="ThreeSeatProofAttribute"/> and the line leaves the list.
/// </summary>
public class ThreeSeatAnOpponentNotYetTests
{
    /// <summary>#4989 — lines no game builds.</summary>
    private const int NotBuilt = 4989;

    /// <summary>#4818 — the first opponent's permanent is taken, no target is asked.</summary>
    private const int FirstOpponentTaken = 4818;

    /// <summary>#5051 — a second firing overwrites what the first named.</summary>
    private const int OneMemory = 5051;

    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player[] Everyone => [Alice, Bob, Carol];
    private Player[] Opponents => [Bob, Carol];

    private void GiveLibrary(Player player, int cards, string name = "Island")
    {
        for (var i = 0; i < cards; i++) _game.Place(player, name, ZoneType.Library);
    }

    private Dictionary<Player, Card> GiveEach(string name, ZoneType zone = ZoneType.Battlefield) =>
        Everyone.ToDictionary(p => p, p => _game.Place(p, name, zone));

    private async Task DoAsync(Action what)
    {
        _game.PushSpell(Alice, new Sorcery("Probe", "{0}"), new Effect("probe", what));
        await _game.ResolveAsync();
    }

    private async Task<bool> BoltAsync(Player caster, object target)
    {
        var bolt = _game.Place(caster, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(caster, "R");
        var cast = await _game.CastAsync(caster, bolt, target);
        await _game.ResolveAsync();
        return cast;
    }

    private static IActivatedAbility Activated(Card card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    /// <summary>Whether a request offered Carol's permanent, Bob's too, and not Alice's.</summary>
    private void OnlyTheOpponentsPermanentsWereOffered(Dictionary<Player, Card> each) =>
        _game.Script(Alice).TargetRequestsSeen
            .Where(r => r.LegalCandidates.Contains(each[Carol]))
            .Should().NotBeEmpty("Carol's permanent is one an opponent controls")
            .And.OnlyContain(r => r.LegalCandidates.Contains(each[Bob]) && !r.LegalCandidates.Contains(each[Alice]));

    // ── A restriction on your opponents that is not enforced ────────────

    [Fact]
    public async Task Ashiok_NeitherOpponentsAbilityLetsItsControllerSearch()
    {
        _game.Place(Alice, "Ashiok, Dream Render");
        foreach (var player in Everyone) GiveLibrary(player, 2, "Forest");
        var target = _game.Place(Alice, "Mutavault");
        int Forests(Player player) => player.Zones.Battlefield.GetCards().Count(c => c.Name == "Forest");

        // Field of Ruin: "Each player searches their library for a basic land card …"
        var carols = _game.Place(Carol, "Field of Ruin");
        _game.AddMana(Carol, "2");
        (await _game.ActivateAsync(Carol, Activated(carols), target)).Should().BeTrue();
        await _game.ResolveAsync();

        Forests(Bob).Should().Be(1, "Bob does not control the ability");
        ExpectedFailure.Because(4832, () =>
            Forests(Carol).Should().Be(0, "Carol controls the ability: it cannot make her search"));
    }

    [Fact]
    public async Task Sigarda_NeitherOpponentMakesYouSacrifice()
    {
        var sigarda = _game.Place(Alice, "Sigarda, Host of Herons");
        var each = GiveEach("Grizzly Bears");
        foreach (var player in Everyone) _game.Place(player, "Island", ZoneType.Hand);

        _game.Enter(Bob, "Plaguecrafter");
        await _game.ResolveAsync();
        _game.Enter(Carol, "Plaguecrafter");
        await _game.ResolveAsync();

        ExpectedFailure.Because(4983, () =>
        {
            sigarda.Zone.Should().Be(ZoneType.Battlefield);
            each[Alice].Zone.Should().Be(ZoneType.Battlefield, "neither Bob's nor Carol's ability makes Alice sacrifice");
        });
    }

    [Fact]
    public async Task GrandAbolisher_DuringYourTurn_NeitherOpponentCastsASpell()
    {
        _game.Place(Alice, "Grand Abolisher");
        _game.SetTurn(Alice, StepStateType.PreCombatMain);

        var casts = new[] { await BoltAsync(Bob, Alice), await BoltAsync(Carol, Alice) };

        ExpectedFailure.Because(3828, () => casts.Should().Equal(false, false));
    }

    [Fact]
    public void Maha_SetsTheToughnessOfBothOpponentsCreatures()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Place(Alice, "Maha, Its Feathers Night");

        ExpectedFailure.Because(4789, () =>
        {
            ((Creature)each[Bob]).Toughness.Should().Be(1);
            ((Creature)each[Carol]).Toughness.Should().Be(1, "Carol is an opponent too");
        });
        ((Creature)each[Alice]).Toughness.Should().Be(2);
    }

    [Fact]
    public async Task SoaringThoughtThief_TheThirdSeatsGraveyardCounts()
    {
        var thief = (Creature)await _game.EnterAsync(Alice, "Soaring Thought-Thief");
        var before = thief.Power;
        GiveLibrary(Carol, 12);

        await DoAsync(() => Fx.Mill(Carol, 8));

        ExpectedFailure.Because(4790, () => thief.Power.Should().Be(before + 1));
    }

    [Fact]
    public async Task AvenMindcensor_BothOpponentsSearchOnlyTheirTopFour()
    {
        _game.Place(Alice, "Aven Mindcensor");
        foreach (var player in Everyone)
        {
            GiveLibrary(player, 4, "Lightning Bolt");
            GiveLibrary(player, 1, "Forest");
        }
        var target = _game.Place(Carol, "Mutavault");
        var field = _game.Place(Alice, "Field of Ruin");
        _game.AddMana(Alice, "2");

        // Field of Ruin: "Each player searches their library for a basic land card …"
        (await _game.ActivateAsync(Alice, Activated(field), target)).Should().BeTrue();
        await _game.ResolveAsync();

        Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Forest", "Alice searches her whole library");
        ExpectedFailure.Because(NotBuilt, () =>
        {
            foreach (var opponent in Opponents)
                opponent.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Forest",
                    $"{opponent.Name}'s Forest is the fifth card of their library");
        });
    }

    // ── A line built for another text, or with a resolver a game leaves null ──

    [Fact]
    public async Task Sheoldred_AnOpponentWhoDraws_LosesTwoLife()
    {
        _game.Place(Alice, "Sheoldred, the Apocalypse");
        foreach (var player in Everyone) GiveLibrary(player, 2);

        await DoAsync(() => Fx.DrawCards(Bob, 1));
        var bobAfterHisDraw = Bob.LifeTotal;
        await DoAsync(() => Fx.DrawCards(Carol, 1));

        ExpectedFailure.Because(3735, () =>
        {
            bobAfterHisDraw.Should().Be(18);
            Carol.LifeTotal.Should().Be(18, "Carol is an opponent too");
        });
    }

    [Fact]
    public async Task FalkenrathPitFighter_ActivatesWhenTheThirdSeatLostLife()
    {
        var fighter = _game.Place(Alice, "Falkenrath Pit Fighter");
        var held = _game.Place(Alice, "Island", ZoneType.Hand);
        GiveLibrary(Alice, 2);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        _game.AddMana(Alice, "1R");
        _game.Script(Alice).QueueFromHand(held);
        _game.Script(Alice).QueueFromBattlefield(fighter);

        var before = await _game.ActivateAsync(Alice, Activated(fighter));
        await DoAsync(() => Fx.LoseLife(Carol, 1));
        var after = await _game.ActivateAsync(Alice, Activated(fighter));
        await _game.ResolveAsync();

        ExpectedFailure.Because(NotBuilt, () =>
        {
            before.Should().BeFalse("no opponent lost life this turn");
            after.Should().BeTrue("an opponent lost life this turn: Carol");
            Alice.Zones.Hand.Count.Should().Be(2, "discard a card, draw two");
        });
    }

    [Fact]
    public async Task FellwarStone_MakesAColourOfTheThirdSeatsLand()
    {
        _game.Place(Carol, "Mountain");
        var stone = _game.Place(Alice, "Fellwar Stone");
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        var red = Majik.Core.CardData.Factories.FellwarStoneFactory.AbilityForColor((Artifact)stone, "R");

        await _game.ActAsync(Alice, new PriorityAction.ActivateManaAbility(stone, red));
        var cast = await _game.CastAsync(Alice, bolt, Bob);

        ExpectedFailure.Because(NotBuilt, () =>
            cast.Should().BeTrue("a land an opponent controls could produce red: Carol's Mountain"));
    }

    [Fact]
    public async Task ObstinateBaloth_EntersWhenTheThirdSeatMakesYouDiscardIt()
    {
        var baloth = _game.Place(Alice, "Obstinate Baloth", ZoneType.Hand);
        foreach (var opponent in Opponents) _game.Place(opponent, "Island", ZoneType.Hand);
        var liliana = _game.Place(Carol, "Liliana of the Veil");
        var plusOne = liliana.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);
        _game.SetTurn(Carol, StepStateType.PreCombatMain, 3);

        (await _game.ActAsync(Carol, new PriorityAction.ActivateLoyaltyAbility(plusOne, []))).Should().BeTrue();
        await _game.ResolveAsync();

        ExpectedFailure.Because(NotBuilt, () =>
            baloth.Zone.Should().Be(ZoneType.Battlefield, "Carol controls the ability that made Alice discard it"));
    }

    [Fact]
    public async Task PawpatchRecruit_RewardsWhenTheThirdSeatTargetsYourCreature()
    {
        _game.Place(Alice, "Pawpatch Recruit");
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        var dreadmaw = _game.Place(Alice, "Colossal Dreadmaw");
        _game.Script(Alice).QueueTargets([bears]);

        await BoltAsync(Carol, dreadmaw);

        ExpectedFailure.Because(NotBuilt, () => bears.Power.Should().Be(3, "Carol controls the spell"));
    }

    [Fact]
    public async Task ArtistsTalent_AtLevelThree_AddsTwoToDamageToEitherOpponent()
    {
        var talent = _game.Place(Alice, "Artist's Talent");
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        foreach (var level in talent.Abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ToList())
        {
            _game.AddMana(Alice, "2R");
            (await _game.ActivateAsync(Alice, level)).Should().BeTrue();
            await _game.ResolveAsync();
        }
        _game.Script(Alice).QueueYesNo(false);
        _game.Script(Alice).QueueYesNo(false);

        await BoltAsync(Alice, Bob);
        await BoltAsync(Alice, Carol);

        ExpectedFailure.Because(NotBuilt, () =>
        {
            Bob.LifeTotal.Should().Be(15);
            Carol.LifeTotal.Should().Be(15, "Carol is an opponent too");
        });
    }

    // ── The first opponent's permanent is taken: no target is asked (#4818) ──

    [Fact]
    public async Task Oko_ExchangesWithACreatureOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var oko = (Permanent)_game.Place(Alice, "Oko, Thief of Crowns");
        CountersService.Add(oko, CounterType.Loyalty, 2, replacements: null);
        var minusFive = oko.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -5);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        _game.Script(Alice).QueueTargets([each[Alice]]);
        _game.Script(Alice).QueueTargets([each[Carol]]);

        await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(minusFive, []));
        await _game.ResolveAsync();

        ExpectedFailure.Because(FirstOpponentTaken, () =>
        {
            OnlyTheOpponentsPermanentsWereOffered(each);
            ((Permanent)each[Carol]).Controller.Should().BeSameAs(Alice, "Carol's creature was the target");
            ((Permanent)each[Bob]).Controller.Should().BeSameAs(Bob);
        });
    }

    [Fact]
    public async Task TeferisEmblem_ExilesAPermanentOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var teferi = (Permanent)_game.Place(Alice, "Teferi, Hero of Dominaria");
        CountersService.Add(teferi, CounterType.Loyalty, 4, replacements: null);
        var minusEight = teferi.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -8);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        GiveLibrary(Alice, 1);
        (await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(minusEight, []))).Should().BeTrue();
        await _game.ResolveAsync();
        _game.Script(Alice).QueueTargets([each[Carol]]);

        await DoAsync(() => Fx.DrawCards(Alice, 1));

        ExpectedFailure.Because(FirstOpponentTaken, () =>
        {
            OnlyTheOpponentsPermanentsWereOffered(each);
            each[Carol].Zone.Should().Be(ZoneType.Exile, "Carol's permanent was the target");
            each[Bob].Zone.Should().Be(ZoneType.Battlefield);
        });
    }

    // ── An opponent decides, and nobody is asked ────────────────────────

    [Fact]
    public async Task KarnScionOfUrza_PlusOne_TheChosenOpponentChoosesTheCard()
    {
        var karn = _game.Place(Alice, "Karn, Scion of Urza");
        GiveLibrary(Alice, 1, "Lightning Bolt");
        GiveLibrary(Alice, 1, "Colossal Dreadmaw");
        var plusOne = karn.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        var carolWasAsked = false;
        _game.Script(Alice).QueueChoice(_ => [Carol]);
        _game.Script(Carol).QueueChoice(options => { carolWasAsked = true; return [options[0]]; });

        (await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(plusOne, []))).Should().BeTrue();
        await _game.ResolveAsync();

        ExpectedFailure.Because(4687, () => carolWasAsked.Should().BeTrue("an opponent chooses one of them"));
    }

    [Fact]
    public async Task WishclawTalisman_AnOpponentGainsControlOfIt()
    {
        var talisman = (Permanent)_game.Place(Alice, "Wishclaw Talisman");
        GiveLibrary(Alice, 2);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        _game.AddMana(Alice, "1");
        _game.Script(Alice).QueueChoice(_ => [Carol]);

        foreach (var ability in talisman.Abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ToList())
            await _game.ActivateAsync(Alice, ability);
        await _game.ResolveAsync();

        ExpectedFailure.Because(4412, () => talisman.Controller.Should().BeSameAs(Carol, "an opponent gains control: the one chosen"));
    }

    // ── A triggered or activated line that is not run ───────────────────

    [Fact]
    public async Task DeceiverExarch_TapsAPermanentOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        _game.Script(Alice).QueueMode(1);
        _game.Script(Alice).QueueTargets([each[Carol]]);
        _game.Enter(Alice, "Deceiver Exarch");

        await _game.ResolveAsync();

        ExpectedFailure.Because(4912, () => ((Permanent)each[Carol]).IsTapped.Should().BeTrue());
    }

    [Fact]
    public async Task Shadowspear_BothOpponentsPermanentsLoseIndestructible()
    {
        var spear = _game.Place(Alice, "Shadowspear");
        var citadels = Opponents.Select(o => (Permanent)_game.Place(o, "Darksteel Citadel")).ToList();
        foreach (var ability in spear.Abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ToList())
        {
            _game.AddMana(Alice, "1");
            await _game.ActivateAsync(Alice, ability);
            await _game.ResolveAsync();
        }

        ExpectedFailure.Because(4913, () =>
        {
            foreach (var citadel in citadels) citadel.HasEffectiveKeyword("Indestructible").Should().BeFalse();
        });
    }

    [Fact]
    public async Task AbolethSpawn_CopiesTheEnterTriggerOfTheThirdSeatsCreature()
    {
        _game.Place(Alice, "Aboleth Spawn");
        GiveLibrary(Alice, 2);
        GiveLibrary(Carol, 2);
        _game.Script(Alice).QueueYesNo(true);

        // Elvish Visionary: "When this creature enters, draw a card."
        _game.Enter(Carol, "Elvish Visionary");
        await _game.ResolveAsync();

        ExpectedFailure.Because(4798, () => Alice.Zones.Hand.Count.Should().Be(1, "the copy draws for Alice"));
    }

    // ── One memory for every firing of a trigger ────────────────────────

    [Fact]
    public async Task UnsettledMariner_WhenOneOpponentRespondsToTheOther_CountersBothSpells()
    {
        _game.Place(Alice, "Unsettled Mariner");
        foreach (var opponent in Opponents) _game.Script(opponent).QueueYesNo(false);

        foreach (var opponent in Opponents)
        {
            var bolt = _game.Place(opponent, "Lightning Bolt", ZoneType.Hand);
            _game.AddMana(opponent, "R");
            (await _game.CastAsync(opponent, bolt, Alice)).Should().BeTrue();
        }
        await _game.ResolveAsync();

        ExpectedFailure.Because(OneMemory, () => Alice.LifeTotal.Should().Be(20, "neither opponent paid {1}"));
    }

    [Fact]
    public async Task Kalitas_ExilesTheCreaturesOfBothOpponentsThatWouldDieAtOnce()
    {
        _game.Place(Alice, "Kalitas, Traitor of Ghet");
        var each = GiveEach("Grizzly Bears");
        var wrath = _game.Place(Carol, "Day of Judgment", ZoneType.Hand);
        _game.SetTurn(Carol, StepStateType.PreCombatMain, 2);
        _game.AddMana(Carol, "2WW");

        (await _game.CastAsync(Carol, wrath)).Should().BeTrue();
        await _game.ResolveAsync();

        ExpectedFailure.Because(3930, () =>
        {
            foreach (var opponent in Opponents) each[opponent].Zone.Should().Be(ZoneType.Exile);
        });
    }

    // ── Spells the engine refuses for another reason ────────────────────

    [Theory]
    [InlineData("Archive Trap", "3UU", 4877)]
    [InlineData("Atarka's Command", "RG", 4233)]
    [InlineData("Baleful Mastery", "3B", 4236)]
    [InlineData("Fact or Fiction", "3U", 4912)]
    [InlineData("Kaya's Guile", "1WB", 4043)]
    [InlineData("Veil of Summer", "G", 3947)]
    [InlineData("Zealous Persecution", "WB", 4405)]
    public async Task ACardNotImplementedInFull_IsRefused_AtAnyNumberOfSeats(string card, string mana, int issue)
    {
        var spell = _game.Place(Alice, card, ZoneType.Hand);
        _game.AddMana(Alice, mana);

        var cast = await _game.CastAsync(Alice, spell);

        ExpectedFailure.Because(issue, () => cast.Should().BeTrue());
        CardImplementation.IsPlayable(spell, out var reason).Should().BeFalse();
        reason.Should().Contain(issue == 4405 ? "not supported yet" : $"#{issue}");
    }

    [Fact]
    public async Task ShelteredByGhosts_IsRefused()
    {
        var bears = _game.Place(Alice, "Grizzly Bears");
        var aura = _game.Place(Alice, "Sheltered by Ghosts", ZoneType.Hand);
        _game.AddMana(Alice, "1W");

        var cast = await _game.CastAsync(Alice, aura, bears);

        ExpectedFailure.Because(4790, () => cast.Should().BeTrue());
    }

    [Fact]
    public async Task Crime_HasNoLiveDefinition()
    {
        var buried = _game.Place(Carol, "Grizzly Bears", ZoneType.Graveyard);
        var crime = _game.Place(Alice, "Crime // Punishment", ZoneType.Hand);
        _game.AddMana(Alice, "3WB");

        var cast = await _game.CastAsync(Alice, crime, buried);
        await _game.ResolveAsync();

        ExpectedFailure.Because(3730, () =>
        {
            cast.Should().BeTrue();
            ((Permanent)buried).Controller.Should().BeSameAs(Alice, "a card from an opponent's graveyard: Carol's");
        });
    }
}
