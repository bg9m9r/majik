using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4134 — a player's own "you may" choice is asked of the person in that seat
/// (CR 117.x, 603.5, 605.1), named after its source card, and their answer is
/// the game's: yes does it, no leaves the game as if they had chosen not to.
/// Before the fix these were answered for the person by the bot heuristic
/// (Leyline of the Guildpact began on the battlefield, Sanctum of Ugin was
/// sacrificed, Ugin's Labyrinth asked nothing). Real games through
/// <see cref="GameFacade"/>, both seats remote; every card from a deck shell.
/// </summary>
public sealed class OptionalChoicesReachThePersonInAGameTests
{
    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    /// <summary>The yes/no prompts <paramref name="who"/> was shown for
    /// <paramref name="source"/>.</summary>
    private static List<PromptDto> AskedOf(LiveTable t, Player who, string source)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.PlayerId == who.Id && p.YesNoView?.SourceCardName == source).ToList();
    }

    private static void ShouldHaveAsked(LiveTable t, Player who, string source)
    {
        t.Problems.Should().BeEmpty();
        string seen;
        lock (t.Prompts)
            seen = string.Join("; ", t.Prompts
                .Where(p => p.YesNoView is not null || p.ChoiceView is not null)
                .Select(p => $"{(p.PlayerId == t.Alice.Id ? "Alice" : "Bob")}: {p.YesNoView?.SourceCardName}|{p.YesNoView?.Question}{p.ChoiceView?.Kind}|{p.Label}"));
        AskedOf(t, who, source).Should().NotBeEmpty(
            $"{who.Name}'s optional choice for {source} is theirs to make (#4134); seen: {seen}");
    }

    // ── opening-hand actions (CR 103.6) ─────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeylineOfTheGuildpact_InTheOpeningHand_ThePersonChoosesWhetherItBeginsOnTheBattlefield(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Leyline of the Guildpact"]), new Seat());
        var leyline = t.In(t.Alice, ZoneType.Hand, "Leyline of the Guildpact");
        t.YesNoAnswer = yes;

        await t.RunAsync(_ => null);

        ShouldHaveAsked(t, t.Alice, "Leyline of the Guildpact");
        leyline.Zone.Should().Be(yes ? ZoneType.Battlefield : ZoneType.Hand);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChancellorOfTheTangle_InTheOpeningHand_ThePersonChoosesWhetherToReveal(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Chancellor of the Tangle"]), new Seat());
        t.YesNoAnswer = yes;
        var greenAtFirstMain = 0;

        await t.RunAsync(_ =>
        {
            if (t.AliceTurn && t.Facade.CurrentPhase == StepStateType.PreCombatMain)
                greenAtFirstMain = Math.Max(greenAtFirstMain, t.Alice.ManaPool.Green);
            return null;
        });

        ShouldHaveAsked(t, t.Alice, "Chancellor of the Tangle");
        greenAtFirstMain.Should().Be(yes ? 1 : 0, "revealed, it adds {G} at the first main phase");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DevourerOfDestiny_InTheOpeningHand_ThePersonChoosesWhetherToReveal(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Devourer of Destiny"]), new Seat());
        t.YesNoAnswer = yes;

        await t.RunAsync(_ => null);

        ShouldHaveAsked(t, t.Alice, "Devourer of Destiny");
        if (yes) t.Alice.Zones.Exile.Count.Should().BeGreaterThan(0, "revealed, the first upkeep looks at four and exiles the rest");
        else t.Alice.Zones.Exile.Count.Should().Be(0);
    }

    // ── the built-in decks' cards ────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SanctumOfUgin_CastingUlamog_ThePersonChoosesWhetherToSacrificeIt(bool yes)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ulamog, the Ceaseless Hunger"], Battlefield: ["Sanctum of Ugin", .. Wastes(10)], Library: ["Wurmcoil Engine"]),
            new Seat(Battlefield: ["Wastes", "Wastes"]));
        foreach (var w in t.Bob.Zones.Battlefield.GetCards()) t.PreferTargets.Add(w.InstanceId);
        var sanctum = t.In(t.Alice, ZoneType.Battlefield, "Sanctum of Ugin");
        var wurmcoil = t.In(t.Alice, ZoneType.Library, "Wurmcoil Engine");
        var ulamog = t.In(t.Alice, ZoneType.Hand, "Ulamog, the Ceaseless Hunger");
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ulamog)));

        ShouldHaveAsked(t, t.Alice, "Sanctum of Ugin");
        sanctum.Zone.Should().Be(yes ? ZoneType.Graveyard : ZoneType.Battlefield);
        wurmcoil.Zone.Should().Be(yes ? ZoneType.Hand : ZoneType.Library);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KozileksReturn_InTheGraveyard_CastingAnEldrazi_ThePersonChoosesWhetherToExileIt(bool yes)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ulamog, the Ceaseless Hunger"], Battlefield: Wastes(10), Graveyard: ["Kozilek's Return"]),
            new Seat(Battlefield: ["Wastes", "Wastes"]));
        foreach (var w in t.Bob.Zones.Battlefield.GetCards()) t.PreferTargets.Add(w.InstanceId);
        var kr = t.In(t.Alice, ZoneType.Graveyard, "Kozilek's Return");
        var ulamog = t.In(t.Alice, ZoneType.Hand, "Ulamog, the Ceaseless Hunger");
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ulamog)));

        ShouldHaveAsked(t, t.Alice, "Kozilek's Return");
        kr.Zone.Should().Be(yes ? ZoneType.Exile : ZoneType.Graveyard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsochronScepter_Enters_ThePersonChoosesWhetherToImprint(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Isochron Scepter", "Lightning Bolt"], Battlefield: Wastes(2)), new Seat());
        var scepter = t.In(t.Alice, ZoneType.Hand, "Isochron Scepter");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(scepter)));

        ShouldHaveAsked(t, t.Alice, "Isochron Scepter");
        bolt.Zone.Should().Be(yes ? ZoneType.Exile : ZoneType.Hand);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SunderingEruption_DestroysBobsLand_BobChoosesWhetherToSearch(bool yes)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Sundering Eruption"], Battlefield: ["Mountain", .. Wastes(2)]),
            new Seat(Battlefield: ["Wastes"]));
        var eruption = t.In(t.Alice, ZoneType.Hand, "Sundering Eruption");
        var bobsLand = t.In(t.Bob, ZoneType.Battlefield, "Wastes");
        t.PreferTargets.Add(bobsLand.InstanceId);
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(eruption)));

        ShouldHaveAsked(t, t.Bob, "Sundering Eruption");
        AskedOf(t, t.Alice, "Sundering Eruption").Should().BeEmpty("the search is the destroyed land's controller's choice");
        bobsLand.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Battlefield.GetCards().Count(c => c.Name == "Wastes").Should().Be(yes ? 1 : 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SoporificSprings_Played_ThePersonChoosesWhetherToPayThreeLife(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Sink into Stupor"]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, "Sink into Stupor");
        t.YesNoAnswer = yes;
        var played = false;

        await t.RunAsync(p =>
        {
            if (played || !t.AliceTurn || !t.IsMain) return null;
            var back = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == "BackFace");
            if (back is null) return null;
            played = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, back.Id);
        });

        ShouldHaveAsked(t, t.Alice, "Soporific Springs");
        var springs = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Single(l => l.Name == "Soporific Springs");
        springs.IsTapped.Should().Be(!yes);
        t.Alice.LifeTotal.Should().Be(yes ? 17 : 20);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShatterskullTheHammerPass_PlayedAsTheBackFace_ThePersonChoosesWhetherToPayThreeLife(bool yes)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Shatterskull Smashing"]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, "Shatterskull Smashing");
        t.YesNoAnswer = yes;
        var played = false;

        await t.RunAsync(p =>
        {
            if (played || !t.AliceTurn || !t.IsMain) return null;
            var back = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == "BackFace");
            if (back is null) return null;
            played = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, back.Id);
        });

        ShouldHaveAsked(t, t.Alice, "Shatterskull, the Hammer Pass");
        var pass = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Single(l => l.Name == "Shatterskull, the Hammer Pass");
        pass.IsTapped.Should().Be(!yes);
        t.Alice.LifeTotal.Should().Be(yes ? 17 : 20);
    }

    // ── another player's choice is asked of that player's seat ───────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VexingDevil_Enters_BobChoosesWhetherToTakeFour(bool yes)
    {
        // "When this creature enters, any opponent may have it deal 4 damage
        // to them. If a player does, sacrifice this creature." Bob's choice,
        // asked of Bob's seat, never Alice's (CR 101.4).
        var t = LiveTable.Create(new Seat(Hand: ["Vexing Devil"], Battlefield: ["Mountain"]), new Seat());
        var devil = t.In(t.Alice, ZoneType.Hand, "Vexing Devil");
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(devil)));

        ShouldHaveAsked(t, t.Bob, "Vexing Devil");
        AskedOf(t, t.Alice, "Vexing Devil").Should().BeEmpty("the choice is the opponent's");
        t.Bob.LifeTotal.Should().Be(yes ? 16 : 20);
        devil.Zone.Should().Be(yes ? ZoneType.Graveyard : ZoneType.Battlefield);
    }

    // ── the generic optional trigger (TriggeredAbility.OptionalPrompt) ───

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SunTitan_Enters_ThePersonChoosesWhetherToReturnAPermanent(bool yes)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Sun Titan"], Battlefield: ["Plains", "Plains", .. Wastes(4)], Graveyard: ["Mind Stone"]),
            new Seat());
        var titan = t.In(t.Alice, ZoneType.Hand, "Sun Titan");
        var stone = t.In(t.Alice, ZoneType.Graveyard, "Mind Stone");
        t.PreferTargets.Add(stone.InstanceId);
        t.YesNoAnswer = yes;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(titan)));

        ShouldHaveAsked(t, t.Alice, "Sun Titan");
        stone.Zone.Should().Be(yes ? ZoneType.Battlefield : ZoneType.Graveyard);
    }

}
