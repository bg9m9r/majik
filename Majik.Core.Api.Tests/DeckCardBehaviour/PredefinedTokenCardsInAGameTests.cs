using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4889 — every other printed line of cards that make or watch predefined
/// tokens, each played in a real game. A line that is only "create N tokens"
/// is proved by its family
/// (<see cref="Families.PredefinedTokenLinesInAGameTests"/>).
/// </summary>
public sealed class PredefinedTokenCardsInAGameTests
{
    // ── the investigators ───────────────────────────────────────────────

    [Theory]
    [InlineData("Thraben Inspector")]
    [InlineData("Novice Inspector")]
    [Validates("Thraben Inspector", 1)]
    [Validates("Novice Inspector", 1)]
    public async Task AnInspectorThatEnters_Investigates(string inspector)
    {
        var t = LiveTable.Create(new Seat(Hand: [inspector], Battlefield: ["Plains"]), new Seat());

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, inspector))));

        t.Problems.Should().BeEmpty();
        Tokens(t.Alice, "Clue").Should().Be(1, "investigate creates a Clue token (CR 701.16a)");
        Tokens(t.Bob, "Clue").Should().Be(0);
    }

    // ── Strike It Rich ──────────────────────────────────────────────────

    [Fact]
    [Validates("Strike It Rich", 2)]
    public async Task StrikeItRich_FlashesBackForTwoAndARed_ThenIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Graveyard: ["Strike It Rich"], Battlefield: ["Mountain", "Wastes", "Wastes"]), new Seat());
        var spell = t.In(t.Alice, ZoneType.Graveyard, "Strike It Rich");

        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var flashback = p.LegalActions?.CastOptions?.SingleOrDefault(o => o.CardInstanceId == spell.InstanceId);
            if (flashback is null) return null;
            cast = true;
            return new CastSpellCommand(spell.InstanceId, [], null, null, flashback.Id);
        });

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue("flashback is offered from the graveyard (CR 702.34a)");
        Tokens(t.Alice, "Treasure").Should().Be(1);
        spell.Zone.Should().Be(ZoneType.Exile, "a flashed back spell is exiled as it leaves the stack (CR 702.34a)");
        Untapped(t.Alice).Should().Be(0, "{2}{R} was paid");
    }

    [Fact]
    public async Task StrikeItRich_IsNotFlashedBack_WithoutTheFlashbackCost()
    {
        var t = LiveTable.Create(
            new Seat(Graveyard: ["Strike It Rich"], Battlefield: ["Mountain", "Wastes"]), new Seat());
        var spell = t.In(t.Alice, ZoneType.Graveyard, "Strike It Rich");
        var offered = true;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) offered = Offered(p, spell);
            return null;
        });

        t.Problems.Should().BeEmpty();
        offered.Should().BeFalse("two mana does not pay {2}{R}");
    }

    // ── Spyglass Siren, Generous Ent ────────────────────────────────────

    [Fact]
    [Validates("Spyglass Siren", 1)]
    public async Task SpyglassSiren_HasFlying() =>
        await CanBeBlockedOnlyByFliersAndReach("Spyglass Siren");

    [Fact]
    [Validates("Generous Ent", 1)]
    public async Task GenerousEnt_HasReach()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Wind Drake"]), new Seat(Battlefield: ["Generous Ent"]));
        var drake = t.In(t.Alice, ZoneType.Battlefield, "Wind Drake");
        t.Attack.Add(drake.InstanceId);
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Generous Ent").InstanceId, drake.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20, "reach blocks a creature with flying (CR 702.17b)");
        drake.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Generous Ent", 3)]
    public async Task GenerousEnt_Forestcycles_ForAnyForestCard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Generous Ent"], Battlefield: ["Wastes"], Library: ["Plains", "Stomping Ground"]),
            new Seat());
        var ent = (Card)t.In(t.Alice, ZoneType.Hand, "Generous Ent");

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(
            ent.InstanceId, ent.Abilities.OfType<ActivatedAbility>().Single().Id)));

        t.Problems.Should().BeEmpty();
        ent.Zone.Should().Be(ZoneType.Graveyard, "cycling discards it as a cost (CR 702.29a)");
        t.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal(["Stomping Ground"],
            "forestcycling finds a Forest card, not only a basic one, and draws nothing else (CR 702.29e)");
        Untapped(t.Alice).Should().Be(0, "{1} was paid");
    }

    // ── Get Lost ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Grizzly Bears")]
    [InlineData("Glorious Anthem")]
    [InlineData("Chandra, Torch of Defiance")]
    [InlineData("Darksteel Myr")]
    [Validates("Get Lost", 1)]
    public async Task GetLost_Destroys_AndItsControllerGetsTwoMaps(string victim)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Get Lost"], Battlefield: ["Plains", "Wastes"]),
            new Seat(Battlefield: [victim]));
        var target = t.In(t.Bob, ZoneType.Battlefield, victim);
        t.PreferTargets.Add(target.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Get Lost"))));

        t.Problems.Should().BeEmpty();
        target.Zone.Should().Be(victim == "Darksteel Myr" ? ZoneType.Battlefield : ZoneType.Graveyard,
            "indestructible is not destroyed (CR 702.12b)");
        Tokens(t.Bob, "Map").Should().Be(2, "its controller creates two Map tokens, destroyed or not");
        Tokens(t.Alice, "Map").Should().Be(0);
    }

    [Fact]
    public async Task GetLost_HasNoTarget_AmongLandsAndArtifacts()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Get Lost"], Battlefield: ["Plains", "Wastes"]),
            new Seat(Battlefield: ["Mind Stone", "Forest"]));
        var offered = true;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) offered = Offered(p, t.In(t.Alice, ZoneType.Hand, "Get Lost"));
            return null;
        });

        offered.Should().BeFalse("its target is a creature, enchantment, or planeswalker (CR 601.2c)");
    }

    // ── discard, draw two, create Treasures ─────────────────────────────

    [Fact]
    [Validates("Seize the Spoils", 1)]
    [Validates("Seize the Spoils", 2)]
    public async Task SeizeTheSpoils_DiscardsACard_DrawsTwoAndCreatesATreasure()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Seize the Spoils", "Plains"], Battlefield: ["Mountain", "Wastes", "Wastes"]), new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, "Seize the Spoils");
        var discarded = t.In(t.Alice, ZoneType.Hand, "Plains");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));

        t.Problems.Should().BeEmpty();
        discarded.Zone.Should().Be(ZoneType.Graveyard, "discarding a card is an additional cost (CR 601.2f)");
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(2);
        Tokens(t.Alice, "Treasure").Should().Be(1);
        spell.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task SeizeTheSpoils_WithNoCardToDiscard_CannotBeCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Seize the Spoils"], Battlefield: ["Mountain", "Wastes", "Wastes"]), new Seat());
        var offered = true;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) offered = Offered(p, t.In(t.Alice, ZoneType.Hand, "Seize the Spoils"));
            return null;
        });

        offered.Should().BeFalse("its additional cost cannot be paid (CR 601.2h)");
    }

    // ── Deadly Dispute ──────────────────────────────────────────────────

    [Theory]
    [InlineData("Grizzly Bears")]
    [InlineData("Mind Stone")]
    [Validates("Deadly Dispute", 1)]
    [Validates("Deadly Dispute", 2)]
    public async Task DeadlyDispute_SacrificesAnArtifactOrCreature_DrawsTwoAndCreatesATreasure(string fodder)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Deadly Dispute"], Battlefield: ["Swamp", "Wastes", fodder]), new Seat());
        var sacrificed = t.In(t.Alice, ZoneType.Battlefield, fodder);
        t.PreferTargets.Add(sacrificed.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Deadly Dispute"))));

        t.Problems.Should().BeEmpty();
        sacrificed.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(2);
        Tokens(t.Alice, "Treasure").Should().Be(1);
    }

    [Fact]
    public async Task DeadlyDispute_WithOnlyLands_CannotBeCast()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Deadly Dispute"], Battlefield: ["Swamp", "Wastes"]), new Seat());
        var offered = true;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) offered = Offered(p, t.In(t.Alice, ZoneType.Hand, "Deadly Dispute"));
            return null;
        });

        offered.Should().BeFalse("a land is neither an artifact nor a creature");
    }

    // ── removal and card draw with a token ──────────────────────────────

    [Theory]
    [InlineData("Grizzly Bears", true)]
    [InlineData("Hill Giant", false)]
    [Validates("Savor", 1)]
    public async Task Savor_ShrinksTheTargetUntilEndOfTurn_AndCreatesAFood(string victim, bool dies)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Savor"], Battlefield: ["Swamp", "Wastes"]), new Seat(Battlefield: [victim]));
        var target = (Creature)t.In(t.Bob, ZoneType.Battlefield, victim);
        t.PreferTargets.Add(target.InstanceId);
        var during = (0, 0);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Savor")),
            () =>
            {
                during = (target.Power, target.Toughness);
                return null;
            }), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        Tokens(t.Alice, "Food").Should().Be(1);
        if (dies)
        {
            target.Zone.Should().Be(ZoneType.Graveyard, "toughness 0 (CR 704.5f)");
        }
        else
        {
            during.Should().Be((1, 1), "-2/-2");
            (target.Power, target.Toughness).Should().Be((3, 3), "until end of turn (CR 514.2)");
        }
    }

    [Fact]
    [Validates("Bake into a Pie", 1)]
    public async Task BakeIntoAPie_DestroysTheCreature_AndItsCasterGetsTheFood()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bake into a Pie"], Battlefield: ["Swamp", "Swamp", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var target = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(target.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Bake into a Pie"))));

        t.Problems.Should().BeEmpty();
        target.Zone.Should().Be(ZoneType.Graveyard);
        Tokens(t.Alice, "Food").Should().Be(1);
        Tokens(t.Bob, "Food").Should().Be(0);
    }

    [Fact]
    [Validates("Deduce", 1)]
    public async Task Deduce_DrawsACard_AndInvestigates()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Deduce"], Battlefield: ["Island", "Wastes"]), new Seat());

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Deduce"))));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(1);
        Tokens(t.Alice, "Clue").Should().Be(1);
    }

    [Fact]
    [Validates("Hard Evidence", 1)]
    [Validates("Hard Evidence", 2)]
    public async Task HardEvidence_CreatesACrab_AndInvestigates()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Hard Evidence"], Battlefield: ["Island"]), new Seat());
        CardSnapshotDto? crab = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Hard Evidence")),
            () =>
            {
                crab = t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
                    .Single(c => c.Name == "Crab");
                return null;
            }));

        t.Problems.Should().BeEmpty();
        (crab!.Power, crab.Toughness).Should().Be((0, 3));
        crab.Colors.Should().Equal("Blue");
        crab.Types.Should().Equal("Creature");
        crab.Subtypes.Should().Equal("Crab");
        Tokens(t.Alice, "Crab").Should().Be(1);
        Tokens(t.Alice, "Clue").Should().Be(1);
    }

    // ── Gilded Goose ────────────────────────────────────────────────────

    [Fact]
    [Validates("Gilded Goose", 1)]
    public async Task GildedGoose_HasFlying() =>
        await CanBeBlockedOnlyByFliersAndReach("Gilded Goose");

    [Fact]
    [Validates("Gilded Goose", 3)]
    public async Task GildedGoose_PaysOneAndAGreenAndTaps_ForAFood()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Gilded Goose", "Forest", "Wastes"]), new Seat());
        var goose = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Gilded Goose");

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(
            goose.InstanceId, goose.Abilities.OfType<ActivatedAbility>().Single().Id)));

        t.Problems.Should().BeEmpty();
        Tokens(t.Alice, "Food").Should().Be(1);
        Untapped(t.Alice).Should().Be(0, "{1}{G}, {T}");
        goose.IsTapped.Should().BeTrue();
    }

    [Fact]
    [Validates("Gilded Goose", 4)]
    public async Task GildedGoose_SacrificesAFood_ForOneManaOfAnyColor()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Plains"], Battlefield: ["Gilded Goose"]), new Seat());
        var goose = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Gilded Goose");
        var pool = "";

        await t.RunAsync(t.InMain(
            () =>
            {
                TokenFactory.CreatePredefined(PredefinedToken.Food, t.Alice, zones: t.Facade.Zones);
                return new PlayLandCommand(t.In(t.Alice, ZoneType.Hand, "Plains").InstanceId);
            },
            () => new ActivateManaAbilityCommand(goose.InstanceId, "B"),
            () =>
            {
                pool = t.Alice.ManaPool.ToString();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        pool.Should().Contain("B");
        goose.IsTapped.Should().BeTrue();
        Tokens(t.Alice, "Food").Should().Be(0, "the Food was sacrificed");
    }

    /// <summary>CR 701.21a — which permanent or card pays is the player's
    /// choice.</summary>
    [Fact]
    public async Task WhatPaysACost_IsTheOneTheirControllerChooses()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Seize the Spoils", "Deadly Dispute", "Plains", "Island"],
                Battlefield: ["Gilded Goose", "Memnite", "Ornithopter", "Mountain", "Swamp", "Swamp", "Swamp", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        var island = t.In(t.Alice, ZoneType.Hand, "Island");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var foods = new List<Permanent>();
        t.PreferTargets.Add(island.InstanceId);
        t.PreferTargets.Add(thopter.InstanceId);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Seize the Spoils")),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Deadly Dispute")),
            () =>
            {
                foods.AddRange(TokenFactory.CreatePredefined(PredefinedToken.Food, t.Alice, 2, t.Facade.Zones));
                t.PreferTargets.Add(foods[1].InstanceId);
                return new PlayLandCommand(t.In(t.Alice, ZoneType.Hand, "Plains").InstanceId);
            },
            () => new ActivateManaAbilityCommand(t.In(t.Alice, ZoneType.Battlefield, "Gilded Goose").InstanceId, "G")));

        t.Problems.Should().BeEmpty();
        island.Zone.Should().Be(ZoneType.Graveyard, "the card chosen was discarded");
        thopter.Zone.Should().Be(ZoneType.Graveyard, "the permanent chosen was sacrificed");
        t.In(t.Alice, ZoneType.Battlefield, "Memnite").Should().NotBeNull();
        foods[1].Zone.Should().NotBe(ZoneType.Battlefield, "the Food chosen was sacrificed");
        foods[0].Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── Reckless Lackey ─────────────────────────────────────────────────

    [Fact]
    [Validates("Reckless Lackey", 1)]
    public async Task RecklessLackey_AttacksTheTurnItEnters_AndStrikesFirst()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reckless Lackey"], Battlefield: ["Mountain"]), new Seat(Battlefield: ["Memnite"]));
        var lackey = t.In(t.Alice, ZoneType.Hand, "Reckless Lackey");
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        t.Attack.Add(lackey.InstanceId);
        t.Blocks.Add((memnite.InstanceId, lackey.InstanceId));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(lackey)));

        t.Problems.Should().BeEmpty();
        memnite.Zone.Should().Be(ZoneType.Graveyard, "haste let the Lackey attack (CR 702.10b)");
        lackey.Zone.Should().Be(ZoneType.Battlefield);
        ((Creature)lackey).Damage.Should().Be(0, "first strike kills the Memnite before it deals damage (CR 702.7b)");
    }

    [Fact]
    [Validates("Reckless Lackey", 2)]
    public async Task RecklessLackey_Sacrificed_DrawsACardAndCreatesATreasure()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Reckless Lackey", "Mountain", "Wastes", "Wastes"]), new Seat());
        var lackey = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Reckless Lackey");

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(
            lackey.InstanceId, lackey.Abilities.OfType<ActivatedAbility>().Single().Id)));

        t.Problems.Should().BeEmpty();
        lackey.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(1);
        Tokens(t.Alice, "Treasure").Should().Be(1);
        Untapped(t.Alice).Should().Be(0, "{2}{R}");
    }

    // ── Mayhem Devil ────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MayhemDevil_DealsOneDamageToAnyTarget_WhoeverSacrifices(bool aCreature)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Plains"], Battlefield: ["Mayhem Devil", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Memnite", "Wastes", "Wastes"]));
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        t.PreferTargets.Add(aCreature ? memnite.InstanceId : t.Bob.Id);
        var asked = false;

        await t.RunAsync(
            t.InMain(
                () =>
                {
                    TokenFactory.CreatePredefined(PredefinedToken.Food, t.Alice, zones: t.Facade.Zones);
                    TokenFactory.CreatePredefined(PredefinedToken.Clue, t.Bob, zones: t.Facade.Zones);
                    return new PlayLandCommand(t.In(t.Alice, ZoneType.Hand, "Plains").InstanceId);
                }),
            bob: p =>
            {
                if (asked || !t.AliceTurn || !t.IsMain) return null;
                var clue = t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == "Clue");
                if (clue is null) return null;
                var ability = clue.Abilities.OfType<ActivatedAbility>().Single();
                if (p.LegalActions?.ActivatableAbilities?.Any(a => a.PermanentInstanceId == clue.InstanceId) != true) return null;
                asked = true;
                return new ActivateAbilityCommand(clue.InstanceId, ability.Id);
            });

        t.Problems.Should().BeEmpty();
        asked.Should().BeTrue("Bob sacrificed their Clue");
        if (aCreature) memnite.Zone.Should().Be(ZoneType.Graveyard, "1 damage kills the 1/1");
        else t.Bob.LifeTotal.Should().Be(19);
        t.Alice.LifeTotal.Should().Be(20);
    }

    // ── Voldaren Epicure, Sentinel of the Nameless City ─────────────────

    [Fact]
    [Validates("Voldaren Epicure", 1)]
    public async Task VoldarenEpicure_Entering_DamagesTheOpponentAndCreatesABlood()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Voldaren Epicure"], Battlefield: ["Mountain"]), new Seat());

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Voldaren Epicure"))));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(19);
        t.Alice.LifeTotal.Should().Be(20, "only opponents are dealt damage");
        Tokens(t.Alice, "Blood").Should().Be(1);
    }

    [Fact]
    [Validates("Sentinel of the Nameless City", 1)]
    [Validates("Sentinel of the Nameless City", 2)]
    public async Task SentinelOfTheNamelessCity_MakesAMapEnteringAndAttacking_AndAttacksWithoutTapping()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Sentinel of the Nameless City"], Battlefield: ["Forest", "Wastes", "Wastes"]), new Seat());
        var sentinel = (Permanent)t.In(t.Alice, ZoneType.Hand, "Sentinel of the Nameless City");
        var onEntering = 0;
        var cast = false;

        // Turn 1: it enters. Turn 3 (Alice's next): it attacks.
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast)
            {
                cast = true;
                return LiveTable.Cast(sentinel);
            }
            if (onEntering == 0)
            {
                onEntering = Tokens(t.Alice, "Map");
                t.Attack.Add(sentinel.InstanceId);
            }
            return null;
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        onEntering.Should().Be(1, "it entered");
        t.Bob.LifeTotal.Should().Be(17, "it attacked");
        Tokens(t.Alice, "Map").Should().Be(2, "a Map for entering and one for attacking");
        sentinel.IsTapped.Should().BeFalse("vigilance: attacking does not tap it (CR 702.20b)");
    }

    // ── Gingerbread Cabin ───────────────────────────────────────────────

    [Theory]
    [InlineData(3, false, 1)]
    [InlineData(2, true, 0)]
    [Validates("Gingerbread Cabin", 1)]
    [Validates("Gingerbread Cabin", 2)]
    public async Task GingerbreadCabin_EntersUntappedWithThreeOtherForests_AndThenMakesAFood(
        int forests, bool tapped, int food)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Gingerbread Cabin"], Battlefield: [.. Enumerable.Repeat("Forest", forests)]), new Seat());
        var cabin = (Permanent)t.In(t.Alice, ZoneType.Hand, "Gingerbread Cabin");

        await t.RunAsync(t.InMain(() => new PlayLandCommand(cabin.InstanceId)));

        t.Problems.Should().BeEmpty();
        cabin.Zone.Should().Be(ZoneType.Battlefield);
        cabin.IsTapped.Should().Be(tapped);
        Tokens(t.Alice, "Food").Should().Be(food);
    }

    // ── the harness ─────────────────────────────────────────────────────

    internal static async Task CanBeBlockedOnlyByFliersAndReach(string flier)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [flier]), new Seat(Battlefield: ["Grizzly Bears", "Giant Spider"]));
        var attacker = t.In(t.Alice, ZoneType.Battlefield, flier);
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        var spider = t.In(t.Bob, ZoneType.Battlefield, "Giant Spider").InstanceId;
        t.Attack.Add(attacker.InstanceId);
        List<Guid> blockers = [];
        t.Observe = p =>
        {
            if (p.BlockOptions is { } options)
                blockers = options.Where(o => o.AttackerIds.Contains(attacker.InstanceId)).Select(o => o.BlockerId).ToList();
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        blockers.Should().Equal([spider], "only a creature with flying or reach can block it (CR 702.9b)");
        blockers.Should().NotContain(bears);
    }

    private static bool Offered(PromptDto prompt, ICard card) =>
        prompt.LegalActions?.CastableCardIds?.Contains(card.InstanceId) == true;

    private static int Tokens(Player player, string name) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsToken && p.Name == name);

    private static int Untapped(Player player) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Count(p => p.HasType(CardType.Land) && !p.IsTapped);
}
