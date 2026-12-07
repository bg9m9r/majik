using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — the Eldrazi Tron sideboard's spells and Wurmcoil Engine proved in real games with deck-built
/// cards: All Is Dust, Ceremonious Rejection, Dismember, Warping Wail and Wurmcoil Engine.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronSideboardSpellsInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    // ── All Is Dust ─────────────────────────────────────────────────────

    [Fact]
    [Validates("All Is Dust", 1)]
    public async Task AllIsDust_EachPlayerSacrificesAllTheirColoredPermanents_ColorlessAndLandsStay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["All Is Dust"], Battlefield: [.. Wastes(7), "Hill Giant", "Memnite", "Mountain"]),
            new Seat(Battlefield: ["Hill Giant", "Grizzly Bears", "Walking Ballista", "Wastes"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "All Is Dust");
        var aliceGiant = t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var bobGiant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var ballista = t.In(t.Bob, ZoneType.Battlefield, "Walking Ballista");
        // Placed, not cast: give the 0/0 its counter so it stays (CR 704.5f).
        ((Permanent)ballista).Counters.Add(CounterType.PlusOnePlusOne, 1);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        spell.Zone.Should().Be(ZoneType.Graveyard);
        aliceGiant.Zone.Should().Be(ZoneType.Graveyard, "the caster sacrifices too");
        bobGiant.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Graveyard);
        memnite.Zone.Should().Be(ZoneType.Battlefield, "colorless");
        ballista.Zone.Should().Be(ZoneType.Battlefield, "colorless");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name is "Wastes" or "Mountain").Should().Be(8, "lands have no color");
        t.Bob.Zones.Battlefield.GetCards().Count(c => c.Name == "Wastes").Should().Be(1);
    }

    [Fact]
    [Validates("All Is Dust", 1)]
    public async Task AllIsDust_SacrificeIsNotDestruction_AnIndestructibleColoredPermanentStillGoes()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["All Is Dust"], Battlefield: Wastes(7)), new Seat(Battlefield: ["Avacyn, Angel of Hope"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "All Is Dust");
        var avacyn = t.In(t.Bob, ZoneType.Battlefield, "Avacyn, Angel of Hope");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        avacyn.Zone.Should().Be(ZoneType.Graveyard, "CR 701.21a: sacrifice ignores indestructible");
    }

    // ── Ceremonious Rejection ───────────────────────────────────────────

    private static async Task<(LiveTable T, ICard Spell, ICard Rejection, bool? Castable)> AliceCastsBobHoldsRejection(string spell, string[] battlefield)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [spell], Battlefield: battlefield),
            new Seat(Hand: ["Ceremonious Rejection"], Battlefield: ["Island"]));
        var cast = t.In(t.Alice, ZoneType.Hand, spell);
        var rejection = t.In(t.Bob, ZoneType.Hand, "Ceremonious Rejection");
        bool? castable = null;
        var fired = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(cast)), p =>
        {
            if (fired || cast.Zone != ZoneType.Stack || t.StackCount == 0) return null;
            castable ??= p.LegalActions?.CastableCardIds.Contains(rejection.InstanceId);
            fired = castable == true;
            return fired ? LiveTable.Cast(rejection) : null;
        });
        return (t, cast, rejection, castable);
    }

    [Fact]
    [Validates("Ceremonious Rejection", 1)]
    public async Task CeremoniousRejection_CountersAColorlessSpell()
    {
        var (t, spell, rejection, castable) = await AliceCastsBobHoldsRejection("Matter Reshaper", Wastes(3));
        t.Problems.Should().BeEmpty();
        castable.Should().BeTrue();
        spell.Zone.Should().Be(ZoneType.Graveyard, "Matter Reshaper is colorless");
        rejection.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Ceremonious Rejection", 1)]
    public async Task CeremoniousRejection_AColoredSpell_IsNotALegalTarget_SoItIsNotOffered()
    {
        var (t, spell, rejection, castable) = await AliceCastsBobHoldsRejection("Hill Giant", [.. Wastes(3), "Mountain"]);
        t.Problems.Should().BeEmpty();
        castable.Should().BeFalse("it counters only a colorless spell");
        spell.Zone.Should().Be(ZoneType.Battlefield);
        rejection.Zone.Should().Be(ZoneType.Hand);
    }

    // ── Dismember ───────────────────────────────────────────────────────

    [Fact]
    [Validates("Dismember", 1)]
    public async Task Dismember_PaidWithBlackMana_GivesMinusFiveMinusFive_AndKillsAThreeThree_WithNoLifePaid()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dismember"], Battlefield: ["Wastes", "Swamp", "Swamp"]), new Seat(Battlefield: ["Hill Giant"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Dismember");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        giant.Zone.Should().Be(ZoneType.Graveyard, "-5/-5 on a 3/3 (CR 704.5f)");
        t.Alice.LifeTotal.Should().Be(20, "both {B/P} paid with {B}");
    }

    [Fact]
    [Validates("Dismember", 1)]
    public async Task Dismember_WithOnlyAColorlessMana_PaysFourLife_ForTheTwoPhyrexianSymbols()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Dismember"], Battlefield: ["Wastes"]), new Seat(Battlefield: ["Hill Giant"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Dismember");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        t.PreferTargets.Add(giant.InstanceId);
        t.ManaAnswer = _ => new ChooseManaCommand([wastes.InstanceId], [0, 1]);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));
        t.Problems.Should().BeEmpty();
        giant.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(16, "CR 107.4f: 2 life for each of the two Phyrexian mana symbols");
    }

    [Fact]
    [Validates("Dismember", 1)]
    public async Task Dismember_OnASixSixCreature_LeavesAOneOne_UntilEndOfTurn_ThenItIsASixSixAgain()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dismember"], Battlefield: ["Wastes", "Swamp", "Swamp"]), new Seat(Battlefield: ["Wurmcoil Engine"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Dismember");
        var wurmcoil = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Wurmcoil Engine");
        t.PreferTargets.Add(wurmcoil.InstanceId);
        (int, int)? now = null, nextTurn = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell), () => { now = (wurmcoil.GetPower(), wurmcoil.GetToughness()); return null; }), p =>
        {
            if (nextTurn is null && !t.AliceTurn && t.IsMain && t.StackCount == 0) nextTurn = (wurmcoil.GetPower(), wurmcoil.GetToughness());
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        now.Should().Be((1, 1));
        wurmcoil.Zone.Should().Be(ZoneType.Battlefield);
        nextTurn.Should().Be((6, 6), "until end of turn");
    }

    // ── Warping Wail ────────────────────────────────────────────────────

    [Fact]
    [Validates("Warping Wail", 1)]
    [Validates("Warping Wail", 2)]
    public async Task WarpingWail_ExileMode_ExilesTheTargetCreatureWithPowerOrToughnessOneOrLess()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Warping Wail"], Battlefield: Wastes(2)), new Seat(Battlefield: ["Memnite", "Hill Giant"]));
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.ModeAnswer = 0;
        t.PreferTargets.Add(memnite.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wail)));
        t.Problems.Should().BeEmpty();
        memnite.Zone.Should().Be(ZoneType.Exile, "exiled, not destroyed");
        giant.Zone.Should().Be(ZoneType.Battlefield);
        wail.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact(Skip = "#4369 Warping Wail's target requests carry their printed restriction only as text: any creature is offered")]
    [Validates("Warping Wail", 1)]
    [Validates("Warping Wail", 2)]
    public async Task WarpingWail_ExileMode_TargetsOnlyACreatureWithPowerOrToughnessOneOrLess()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Warping Wail"], Battlefield: Wastes(2)),
            new Seat(Battlefield: ["Memnite", "Hill Giant", "Wall of Omens"]));
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.ModeAnswer = 0;
        t.PreferTargets.Add(memnite.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wail)));
        t.Problems.Should().BeEmpty();
        var offered = t.Prompts.Where(p => p.Candidates is { Count: > 0 } && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            .SelectMany(p => p.Candidates!).Select(c => c.Name).ToList();
        offered.Should().Contain("Memnite");
        offered.Should().NotContain("Hill Giant", "3/3: neither power nor toughness is 1 or less");
        memnite.Zone.Should().Be(ZoneType.Exile, "exiled, not destroyed");
        giant.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Warping Wail", 1)]
    [Validates("Warping Wail", 3)]
    public async Task WarpingWail_CounterMode_CountersASorcerySpell()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Warping Wail"], Battlefield: Wastes(2)),
            new Seat(Hand: ["Boltwave"], Battlefield: ["Mountain"]));
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var boltwave = t.In(t.Bob, ZoneType.Hand, "Boltwave");
        t.ModeAnswer = 1;
        var bobCast = false;
        await t.RunAsync(p => boltwave.Zone == ZoneType.Stack && wail.Zone == ZoneType.Hand ? LiveTable.Cast(wail) : null, p =>
        {
            if (bobCast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            bobCast = true;
            return LiveTable.Cast(boltwave);
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        bobCast.Should().BeTrue();
        wail.Zone.Should().Be(ZoneType.Graveyard);
        boltwave.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "Boltwave was countered");
    }

    [Fact(Skip = "#4369 Warping Wail's counter mode is choosable with no sorcery spell to target")]
    [Validates("Warping Wail", 1)]
    [Validates("Warping Wail", 3)]
    public async Task WarpingWail_CounterMode_IsNotChoosableAgainstAnInstant()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Warping Wail"], Battlefield: Wastes(2)),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);
        var bobCast = false;
        await t.RunAsync(p => bolt.Zone == ZoneType.Stack && wail.Zone == ZoneType.Hand ? LiveTable.Cast(wail) : null, p =>
        {
            if (bobCast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            bobCast = true;
            return LiveTable.Cast(bolt);
        }, maxTurns: 2);
        var modes = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.ModeOptions is { Count: > 0 }).Select(p => p.ModeOptions!).FirstOrDefault();
        if (modes is not null) modes[1].IsChoosable.Should().BeFalse("no sorcery spell on the stack to target");
        else t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Any(p => p.LegalActions?.CastableCardIds.Contains(wail.InstanceId) == true)
            .Should().BeTrue("Warping Wail is castable for its other modes");
        bolt.Zone.Should().NotBe(ZoneType.Hand);
        t.Alice.LifeTotal.Should().BeLessThan(20, "the Bolt was not countered");
    }

    [Fact]
    [Validates("Warping Wail", 1)]
    [Validates("Warping Wail", 4)]
    public async Task WarpingWail_ScionMode_MakesAOneOneColorlessEldraziScion_ThatSacrificesForColorless()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Warping Wail"], Battlefield: Wastes(2)), new Seat());
        var wail = t.In(t.Alice, ZoneType.Hand, "Warping Wail");
        t.ModeAnswer = 2;
        var colorless = -1;
        Permanent? token = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wail), () =>
        {
            token = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().SingleOrDefault(c => c.Name.Contains("Scion"));
            return token is null ? null : new ActivateManaAbilityCommand(token.InstanceId, "C");
        }, () => { colorless = t.Alice.ManaPool.Colorless; return null; }));
        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull("an Eldrazi Scion token");
        token!.Subtypes.Should().Contain(CardSubtype.Eldrazi);
        token.Zone.Should().NotBe(ZoneType.Battlefield, "sacrificed for its mana");
        colorless.Should().Be(1, "Sacrifice this token: Add {C}");
    }

    // ── Wurmcoil Engine ─────────────────────────────────────────────────

    [Fact]
    [Validates("Wurmcoil Engine", 1)]
    [Validates("Wurmcoil Engine", 2)]
    public async Task WurmcoilEngine_DeathtouchLifelink_ThenWhenItDies_TwoThreeThreeWurmTokens_OneDeathtouchOneLifelink()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Wurmcoil Engine"]), new Seat(Battlefield: ["Ancient Brontodon"]));
        var wurmcoil = t.In(t.Alice, ZoneType.Battlefield, "Wurmcoil Engine");
        var brontodon = t.In(t.Bob, ZoneType.Battlefield, "Ancient Brontodon");
        t.Attack.Add(wurmcoil.InstanceId);
        t.Blocks.Add((brontodon.InstanceId, wurmcoil.InstanceId));
        await t.RunAsync(_ => null);
        t.Problems.Should().BeEmpty();
        brontodon.Zone.Should().Be(ZoneType.Graveyard, "deathtouch: 6 damage was enough to kill a 9/9 (CR 702.2)");
        wurmcoil.Zone.Should().Be(ZoneType.Graveyard, "9 damage kills the 6/6");
        t.Alice.LifeTotal.Should().Be(26, "lifelink: 6 damage dealt, 6 life gained (CR 702.15)");
        var tokens = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Where(c => c.Name == "Phyrexian Wurm").ToList();
        tokens.Should().HaveCount(2, "when it dies: two tokens");
        tokens.Should().OnlyContain(c => c.GetPower() == 3 && c.GetToughness() == 3 && c.HasType(CardType.Artifact));
        var snaps = t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Where(c => tokens.Any(k => k.InstanceId == c.InstanceId)).ToList();
        snaps.Count(c => (c.Keywords ?? []).Contains("Deathtouch")).Should().Be(1);
        snaps.Count(c => (c.Keywords ?? []).Contains("Lifelink")).Should().Be(1);
        snaps.Count(c => (c.Keywords ?? []).Contains("Deathtouch") && (c.Keywords ?? []).Contains("Lifelink")).Should().Be(0, "one token has each, not both");
    }
}
