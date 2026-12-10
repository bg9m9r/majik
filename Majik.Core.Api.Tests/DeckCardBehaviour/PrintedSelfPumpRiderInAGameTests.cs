using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5154 — the printed self-pump with a rider: "… and gains [keyword] until end
/// of turn." (CR 613.1f, 613.4c), "… gets +X/+X until end of turn, where X is
/// …" (X is read once, as the ability resolves, CR 608.2h) and "Activate only
/// as a sorcery." (CR 602.5d). Also the other lines of the cards it completes.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PrintedSelfPumpRiderInAGameTests
{
    [Theory]
    [Validates("Beetleform Mage", 1)]
    [Validates("Dire Wolf Prowler", 1)]
    [Validates("Dreadwing", 1)]
    [Validates("Firehoof Cavalry", 1)]
    [Validates("Flame-Chain Mauler", 1)]
    [Validates("Krark-Clan Grunt", 1)]
    [Validates("Locthwain Gargoyle", 1)]
    [Validates("Megatog", 1)]
    [Validates("Miner's Bane", 1)]
    [Validates("Oran-Rief Invoker", 1)]
    [Validates("Relentless Hunter", 1)]
    [Validates("Seething Pathblazer", 1)]
    [Validates("Viscid Lemures", 1)]
    [InlineData("Beetleform Mage", "Forest,Island", null, 4, 4, "Flying")]
    [InlineData("Dire Wolf Prowler", "Forest,Forest", null, 4, 4, "Haste")]
    [InlineData("Dreadwing", "Island,Mountain,Mountain", null, 4, 1, "Flying")]
    [InlineData("Fault Riders", "Mountain", "Mountain", 4, 2, "First Strike")]
    [InlineData("Firehoof Cavalry", "Mountain,Mountain,Mountain,Mountain", null, 3, 1, "Trample")]
    [InlineData("Flame-Chain Mauler", "Mountain,Mountain", null, 3, 2, "Menace")]
    [InlineData("Flowstone Thopter", "Wastes", null, 5, 3, "Flying")]
    [InlineData("Glintwing Invoker", "Island,Island,Island,Island,Island,Island,Island,Island", null, 6, 6, "Flying")]
    [InlineData("Hopping Automaton", "", null, 1, 1, "Flying")]
    [InlineData("Hyalopterous Lemure", "", null, 3, 3, "Flying")]
    [InlineData("Kozilek's Shrieker", "Wastes", null, 4, 2, "Menace")]
    [InlineData("Krark-Clan Grunt", "Ornithopter", "Ornithopter", 3, 2, "First Strike")]
    [InlineData("Leaping Lizard", "Forest,Forest", null, 2, 2, "Flying")]
    [InlineData("Locthwain Gargoyle", "Wastes,Wastes,Wastes,Wastes", null, 2, 3, "Flying")]
    [InlineData("Megatog", "Ornithopter", "Ornithopter", 6, 7, "Trample")]
    [InlineData("Miner's Bane", "Mountain,Mountain,Mountain", null, 7, 3, "Trample")]
    [InlineData("Oran-Rief Invoker", "Wastes,Wastes,Wastes,Wastes,Wastes,Wastes,Wastes,Wastes", null, 7, 7, "Trample")]
    [InlineData("Relentless Hunter", "Mountain,Mountain,Forest", null, 4, 4, "Trample")]
    [InlineData("Seething Pathblazer", "Flame-Chain Mauler", "Flame-Chain Mauler", 4, 2, "First Strike")]
    [InlineData("Viscid Lemures", "", null, 3, 3, "Swampwalk")]
    [InlineData("Wrecking Gecko", "Forest,Forest,Forest,Forest,Forest,Forest,Forest,Forest", null, 9, 9, "Trample")]
    [InlineData("Clickslither", "Raging Goblin", "Raging Goblin", 5, 5, "Trample")]
    public async Task TheAbility_ChangesPowerAndToughness_AndGivesTheKeyword_UntilEndOfTurn(
        string name, string others, string? sacrificed, int power, int toughness, string keyword)
    {
        var board = others.Split(',', StringSplitOptions.RemoveEmptyEntries).Prepend(name).ToArray();
        var t = LiveTable.Create(new Seat(Battlefield: board), new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        var fodder = sacrificed is null ? null : t.In(t.Alice, ZoneType.Battlefield, sacrificed);
        if (fodder is not null) t.PreferTargets.Add(fodder.InstanceId);
        var before = (creature.Power, creature.Toughness, creature.HasEffectiveKeyword(keyword));
        var seen = (0, 0, false);

        await t.RunAsync(t.InMain(
            () => Activate(creature),
            () => { seen = (creature.Power, creature.Toughness, creature.HasEffectiveKeyword(keyword)); return null; }));

        t.Problems.Should().BeEmpty();
        before.Item3.Should().BeFalse("the keyword is the ability's, not the card's");
        seen.Should().Be((power, toughness, true));
        (creature.Power, creature.Toughness, creature.HasEffectiveKeyword(keyword)).Should().Be(before);
        if (fodder is not null) fodder.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Theory]
    [Validates("Beetleform Mage", 1)]
    [Validates("Dire Wolf Prowler", 1)]
    [Validates("Graverobber Spider", 2)]
    [InlineData("Beetleform Mage", "Forest,Island,Forest,Island")]
    [InlineData("Dire Wolf Prowler", "Forest,Forest,Forest,Forest")]
    [InlineData("Fault Riders", "Mountain,Mountain")]
    [InlineData("Graverobber Spider", "Swamp,Swamp,Swamp,Swamp,Swamp,Swamp,Swamp,Swamp")]
    public async Task AOnceEachTurnAbility_IsRefusedTheSecondTime(string name, string others)
    {
        var board = others.Split(',').Prepend(name).ToArray();
        var t = LiveTable.Create(new Seat(Battlefield: board), new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);

        await t.RunAsync(t.InMain(() => Activate(creature), () => Activate(creature)));

        t.Problems.Should().ContainSingle().Which.Should().StartWith("ActivateAbilityCommand rejected");
    }

    [Fact]
    [Validates("Inner Demons Gangsters", 1)]
    public async Task ASorcerySpeedAbility_DiscardsForItsPumpInTheMainPhase()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Grizzly Bears" }, Battlefield: new[] { "Inner Demons Gangsters" }), new Seat());
        var gangsters = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Inner Demons Gangsters");
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var seen = (0, 0, false);

        await t.RunAsync(t.InMain(
            () => Activate(gangsters),
            () => { seen = (gangsters.Power, gangsters.Toughness, gangsters.HasEffectiveKeyword("Menace")); return null; }));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be((4, 4, true));
    }

    [Fact]
    [Validates("Inner Demons Gangsters", 1)]
    public async Task ASorcerySpeedAbility_IsRefusedInCombat()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Grizzly Bears" }, Battlefield: new[] { "Inner Demons Gangsters" }), new Seat());
        var gangsters = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Inner Demons Gangsters");
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        t.Attack.Add(gangsters.InstanceId);

        await t.RunAsync(t.InStep(StepStateType.DeclareBlockers, () => Activate(gangsters)));

        t.Problems.Should().ContainSingle().Which.Should().StartWith("ActivateAbilityCommand rejected");
        bears.Zone.Should().Be(ZoneType.Hand);
        t.Bob.LifeTotal.Should().Be(17);
    }

    [Theory]
    [Validates("Armored Armadillo", 2)]
    [Validates("Chameleon Colossus", 3)]
    [Validates("Feral Animist", 1)]
    [Validates("Graverobber Spider", 2)]
    [Validates("Hellkite Igniter", 2)]
    [Validates("Kitsune Loreweaver", 1)]
    [Validates("Sokenzan Spellblade", 2)]
    [Validates("Yew Spirit", 1)]
    [InlineData("Armored Armadillo", "Plains,Plains,Plains,Plains", "", "", 4, 4)]
    [InlineData("Atogatog", "Atog", "", "", 6, 6)]
    [InlineData("Chameleon Colossus", "Forest,Forest,Forest,Forest", "", "", 8, 8)]
    [InlineData("Charix, the Raging Isle", "Island,Island,Island", "", "", 3, 14)]
    [InlineData("Feral Animist", "Wastes,Wastes,Wastes", "", "", 4, 1)]
    [InlineData("Graverobber Spider", "Swamp,Swamp,Swamp,Swamp", "", "Grizzly Bears,Hill Giant,Shock", 4, 6)]
    [InlineData("Hellkite Igniter", "Mountain,Mountain,Ornithopter,Ornithopter", "", "", 7, 5)]
    [InlineData("Kitsune Loreweaver", "Plains,Plains", "Shock,Shock,Shock", "", 2, 4)]
    [InlineData("Loxodon Lifechanter", "Plains,Plains,Plains,Plains,Plains,Plains", "", "", 24, 26)]
    [InlineData("Radha, Heart of Keld", "Mountain,Mountain,Mountain,Forest,Forest,Forest", "", "", 9, 9)]
    [InlineData("Sokenzan Spellblade", "Mountain,Mountain", "Shock,Shock,Shock", "", 5, 3)]
    [InlineData("Yew Spirit", "Forest,Forest,Forest,Forest", "", "", 6, 6)]
    public async Task APumpByX_ReadsXAsItResolves_UntilEndOfTurn(
        string name, string others, string hand, string graveyard, int power, int toughness)
    {
        static string[] Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var t = LiveTable.Create(
            new Seat(Hand: Names(hand), Battlefield: Names(others).Prepend(name).ToArray(), Graveyard: Names(graveyard)),
            new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        var before = (creature.Power, creature.Toughness);
        if (name == "Atogatog") t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Atog").InstanceId);
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(creature),
            () => { seen = (creature.Power, creature.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        seen.Should().Be((power, toughness));
        (creature.Power, creature.Toughness).Should().Be(before, "the effect ended with the turn");
    }

    /// <summary>CR 608.2h — a card that leaves the hand afterwards does not
    /// change X.</summary>
    [Fact]
    public async Task X_DoesNotChangeAfterTheAbilityHasResolved()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Shock", "Shock" },
            Battlefield: new[] { "Sokenzan Spellblade", "Mountain", "Mountain", "Mountain" }), new Seat());
        var spellblade = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Sokenzan Spellblade");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var seen = 0;

        await t.RunAsync(t.InMain(
            () => Activate(spellblade),
            () => LiveTable.Cast(shock),
            () => { seen = spellblade.Power; return null; }));

        t.Problems.Should().BeEmpty();
        shock.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be(4);
    }

    /// <summary>CR 608.2h — "the sacrificed creature's power" is the power it
    /// last had, pumped here by its own ability first.</summary>
    [Fact]
    public async Task TheSacrificedCreaturesPower_IsThePowerItLastHad()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Atogatog", "Atog", "Ornithopter" }), new Seat());
        var atogatog = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Atogatog");
        var atog = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Atog");
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Ornithopter").InstanceId);
        t.PreferTargets.Add(atog.InstanceId);
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(atog),
            () => Activate(atogatog),
            () => { seen = (atogatog.Power, atogatog.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        atog.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be((8, 8), "the Atog was a 3/4 when it was sacrificed");
    }

    /// <summary>CR 107.1b — a negative power gives an X of zero, not a
    /// penalty.</summary>
    [Theory]
    [InlineData("Hill Giant", 4)]
    [InlineData("Char-Rumbler", 1)]
    public async Task Dina_GetsTheSacrificedCreaturesPower(string sacrificed, int power)
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Dina, Soul Steeper", sacrificed, "Wastes" }), new Seat());
        var dina = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dina, Soul Steeper");
        var fodder = t.In(t.Alice, ZoneType.Battlefield, sacrificed);
        t.PreferTargets.Add(fodder.InstanceId);
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(dina),
            () => { seen = (dina.Power, dina.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        fodder.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be((power, 3));
    }

    [Fact]
    [Validates("Hellkite Igniter", 1)]
    public async Task HellkiteIgniter_AttacksTheTurnItIsCast()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Hellkite Igniter" },
            Battlefield: Enumerable.Repeat("Mountain", 7).ToArray()), new Seat());
        var igniter = t.In(t.Alice, ZoneType.Hand, "Hellkite Igniter");
        t.Attack.Add(igniter.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(igniter)));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(15);
    }

    [Fact]
    [Validates("Hellkite Igniter", 1)]
    public async Task HellkiteIgniter_Flies() =>
        await PredefinedTokenCardsInAGameTests.CanBeBlockedOnlyByFliersAndReach("Hellkite Igniter");

    [Fact]
    [Validates("Graverobber Spider", 1)]
    public async Task GraverobberSpider_ReachesAFlyer()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Wind Drake" }),
            new Seat(Battlefield: new[] { "Graverobber Spider" }));
        var drake = t.In(t.Alice, ZoneType.Battlefield, "Wind Drake");
        var spider = t.In(t.Bob, ZoneType.Battlefield, "Graverobber Spider");
        t.Attack.Add(drake.InstanceId);
        t.Blocks.Add((spider.InstanceId, drake.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        drake.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>CR 702.14c — the swampwalk it gains forbids the block only
    /// beside a Swamp.</summary>
    [Theory]
    [Validates("Viscid Lemures", 1)]
    [InlineData("Swamp", false)]
    [InlineData("Forest", true)]
    public async Task ViscidLemures_WithSwampwalk_CannotBeBlockedBesideASwamp(string land, bool blockable)
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Viscid Lemures" }),
            new Seat(Battlefield: new[] { "Hill Giant", land }));
        var lemures = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Viscid Lemures");
        t.Attack.Add(lemures.InstanceId);
        var offered = false;
        t.Observe = p => offered |= p.BlockOptions?.Any(o => o.AttackerIds.Contains(lemures.InstanceId)) == true;

        await t.RunAsync(t.InMain(() => Activate(lemures)));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(17, "the 3/3 attacked and nothing blocked it");
        offered.Should().Be(blockable);
    }

    private static ActivateAbilityCommand Activate(ICard card) =>
        new(card.InstanceId, card.Abilities.OfType<ActivatedAbility>().Single().Id);
}
