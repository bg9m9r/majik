using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4005 — board wipes in a real game, cast through the dispatcher, with the
/// same creatures on both sides. An "all" / "each" effect selects from the
/// whole battlefield (CR 109.2, 110.1), whoever controls each permanent, and
/// selects only what its text names. One proof per verb (destroy, return,
/// damage, -N/-N, exile), plus the sideboard sweepers of the target decks:
/// Burn's Brotherhood's End and Yawgmoth's Toxic Deluge.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BoardWipesInAGameTests
{
    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Swamp", "Swamp", "Swamp",
        "Mountain", "Mountain", "Mountain", "Forest", "Forest", "Forest", "Island", "Island",
    ];

    /// <summary>Casts <paramref name="spell"/> from Alice's hand with the
    /// same <paramref name="board"/> on both sides; <paramref name="before"/>
    /// runs first (a regeneration shield, say). Returns each side's
    /// permanents by name, captured before the cast, and where each was and
    /// what damage it had once the spell resolved (before cleanup).</summary>
    private static async Task<(LiveTable T, Seen Alice, Seen Bob)> CastWithBoth(
        string spell, string[] board, int? x = null, Action<LiveTable>? before = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [spell], Battlefield: [.. Lands, .. board]),
            new Seat(Battlefield: [.. Lands, .. board]));
        ILookup<string, ICard> Side(Player p) => p.Zones.Battlefield.GetCards()
            .Where(c => board.Contains(c.Name)).ToLookup(c => c.Name);
        var alice = Side(t.Alice);
        var bob = Side(t.Bob);
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        if (x is { } announced) t.XAnswer = announced;
        before?.Invoke(t);
        var watched = alice.SelectMany(g => g).Concat(bob.SelectMany(g => g)).ToList();
        Dictionary<ICard, (ZoneType Zone, int Damage, int Toughness)>? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(card, x),
            () => { after = watched.ToDictionary(c => c, c => (c.Zone, (c as Creature)?.Damage ?? 0, (c as Creature)?.Toughness ?? 0)); return null; }));

        t.Problems.Should().BeEmpty();
        card.Zone.Should().NotBe(ZoneType.Hand, $"{spell} was cast");
        after.Should().NotBeNull($"{spell} resolved and the main phase went on");
        return (t, new Seen(alice, after!), new Seen(bob, after!));
    }

    private sealed record Seen(ILookup<string, ICard> Cards, Dictionary<ICard, (ZoneType Zone, int Damage, int Toughness)> After)
    {
        public IEnumerable<ZoneType> ZonesOf(string name) => Cards[name].Select(c => After[c].Zone);
        public IEnumerable<int> DamageOn(string name) => Cards[name].Select(c => After[c].Damage);
        public string Show(string name) => string.Join(", ", Cards[name].Select(c => $"{After[c].Zone} damage {After[c].Damage} toughness {After[c].Toughness}"));
    }

    private static void BothSides(Seen alice, Seen bob, string name, ZoneType zone, string because)
    {
        alice.ZonesOf(name).Should().NotBeEmpty().And.OnlyContain(z => z == zone, $"the caster's {name}: {because} (seen: {alice.Show(name)})");
        bob.ZonesOf(name).Should().NotBeEmpty().And.OnlyContain(z => z == zone, $"the opponent's {name}: {because} (seen: {bob.Show(name)})");
    }

    [Fact(Skip = "Not playable while PartialTemplateBinds lists Wrath of God as dropping \"They can't be regenerated.\" (#3939, #4156)")]
    public async Task DestroyAll_WrathOfGod_DestroysEveryonesCreatures_ButNotIndestructible_AndNotRegenerated()
    {
        var (_, alice, bob) = await CastWithBoth("Wrath of God",
            ["Grizzly Bears", "River Boa", "Hazoret the Fervent"],
            before: t => ((Permanent)t.In(t.Bob, ZoneType.Battlefield, "River Boa")).AddRegenerationShield());

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "destroy all creatures (CR 701.7)");
        BothSides(alice, bob, "River Boa", ZoneType.Graveyard, "they can't be regenerated (CR 701.15)");
        BothSides(alice, bob, "Hazoret the Fervent", ZoneType.Battlefield, "indestructible (CR 702.12b)");
    }

    [Fact]
    public async Task DestroyAll_DayOfJudgment_HonoursARegenerationShield_OnTheOpponentsSide()
    {
        var (_, alice, bob) = await CastWithBoth("Day of Judgment",
            ["Grizzly Bears", "River Boa"],
            before: t => ((Permanent)t.In(t.Bob, ZoneType.Battlefield, "River Boa")).AddRegenerationShield());

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "destroy all creatures");
        alice.ZonesOf("River Boa").Should().Equal([ZoneType.Graveyard], "the caster's Boa had no shield");
        bob.ZonesOf("River Boa").Should().Equal([ZoneType.Battlefield], "a regeneration shield replaces the destruction (CR 701.15b)");
        var shielded = (Permanent)bob.Cards["River Boa"].Single();
        shielded.IsTapped.Should().BeTrue("regeneration taps it (CR 701.15b)");
    }

    [Fact(Skip = "Not playable until #4237: its template drops the cleave cost (#4156)")]
    public async Task DestroyAll_PathOfPeril_TakesOnlyManaValueTwoOrLess_OnBothSides()
    {
        var (_, alice, bob) = await CastWithBoth("Path of Peril", ["Grizzly Bears", "Hill Giant"]);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "mana value 2");
        BothSides(alice, bob, "Hill Giant", ZoneType.Battlefield, "mana value 4 is not named");
    }

    [Fact]
    public async Task ReturnAll_Hibernation_ReturnsEveryGreenCreature_AndNothingElse()
    {
        var (_, alice, bob) = await CastWithBoth("Hibernation", ["Grizzly Bears", "Hill Giant", "Forest"]);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Hand, "green creatures return to their owners' hands");
        BothSides(alice, bob, "Hill Giant", ZoneType.Battlefield, "a red creature is not named");
        BothSides(alice, bob, "Forest", ZoneType.Battlefield, "a land is not a creature");
    }

    [Fact]
    public async Task DamageEach_Pyroclasm_DamagesEveryonesCreatures()
    {
        var (_, alice, bob) = await CastWithBoth("Pyroclasm", ["Grizzly Bears", "Hill Giant"]);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "2 damage to a 2/2");
        BothSides(alice, bob, "Hill Giant", ZoneType.Battlefield, "2 damage to a 3/3");
        alice.DamageOn("Hill Giant").Concat(bob.DamageOn("Hill Giant"))
            .Should().OnlyContain(d => d == 2, "each creature was dealt 2");
    }

    [Fact]
    public async Task DamageEach_Earthquake_SparesFlyersOnBothSides()
    {
        var (_, alice, bob) = await CastWithBoth("Earthquake", ["Grizzly Bears", "Ornithopter"], x: 2);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "each creature without flying");
        BothSides(alice, bob, "Ornithopter", ZoneType.Battlefield, "a creature with flying is not named");
    }

    [Fact]
    public async Task Burn_BrotherhoodsEnd_DealsThreeToEveryonesCreatures()
    {
        var (_, alice, bob) = await CastWithBoth("Brotherhood's End", ["Grizzly Bears", "Hill Giant", "Hazoret the Fervent"]);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "3 damage to a 2/2");
        BothSides(alice, bob, "Hill Giant", ZoneType.Graveyard, "3 damage to a 3/3");
        BothSides(alice, bob, "Hazoret the Fervent", ZoneType.Battlefield, "indestructible, 3 damage to a 5/4");
    }

    [Fact]
    public async Task MinusEach_Languish_ShrinksEveryonesCreatures()
    {
        var (_, alice, bob) = await CastWithBoth("Languish", ["Grizzly Bears", "Hill Giant", "Ornithopter"]);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "-4/-4 on a 2/2");
        BothSides(alice, bob, "Hill Giant", ZoneType.Graveyard, "-4/-4 on a 3/3");
        BothSides(alice, bob, "Ornithopter", ZoneType.Graveyard, "-4/-4 on a 0/2");
    }

    [Fact]
    public async Task Yawgmoth_ToxicDeluge_ShrinksEveryonesCreatures()
    {
        var (t, alice, bob) = await CastWithBoth("Toxic Deluge", ["Grizzly Bears", "Hill Giant"], x: 2);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Graveyard, "-2/-2 on a 2/2");
        BothSides(alice, bob, "Hill Giant", ZoneType.Battlefield, "-2/-2 on a 3/3");
        t.Alice.LifeTotal.Should().Be(18, "X = 2 is paid in life");
    }

    [Fact]
    public async Task Exile_AngerOfTheGods_ExilesEveryonesCreaturesItKills()
    {
        var (_, alice, bob) = await CastWithBoth("Anger of the Gods", ["Grizzly Bears", "Hazoret the Fervent"]);

        BothSides(alice, bob, "Grizzly Bears", ZoneType.Exile, "a creature dealt damage this way that would die is exiled");
        BothSides(alice, bob, "Hazoret the Fervent", ZoneType.Battlefield, "indestructible, 3 damage to a 5/4");
    }

    [Fact]
    public async Task DestroyAll_ForceOfDespair_TakesOnlyCreaturesThatEnteredThisTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears", "Force of Despair"], Battlefield: [.. Lands, "Hill Giant"]),
            new Seat(Battlefield: [.. Lands, "Hill Giant"]));
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var force = t.In(t.Alice, ZoneType.Hand, "Force of Despair");
        var giants = new[] { t.In(t.Alice, ZoneType.Battlefield, "Hill Giant"), t.In(t.Bob, ZoneType.Battlefield, "Hill Giant") };
        (ZoneType Bears, ZoneType[] Giants)? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(bears),
            () => LiveTable.Cast(force),
            () => { after = (bears.Zone, giants.Select(g => g.Zone).ToArray()); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("both spells resolved and the main phase went on");
        after!.Value.Bears.Should().Be(ZoneType.Graveyard, "the Bears entered the battlefield this turn");
        after.Value.Giants.Should().OnlyContain(z => z == ZoneType.Battlefield,
            "creatures already on the battlefield, on either side, did not enter this turn");
    }

    [Fact]
    public async Task DamageEach_Earthquake_DealsXToEachPlayerToo()
    {
        var (t, _, _) = await CastWithBoth("Earthquake", ["Ornithopter"], x: 2);

        t.Alice.LifeTotal.Should().Be(18, "Earthquake deals X damage to each player, its caster too");
        t.Bob.LifeTotal.Should().Be(18, "Earthquake deals X damage to each player");
    }

    [Fact]
    [Validates("Brotherhood's End", 1)]
    [Validates("Brotherhood's End", 2)]
    public async Task Burn_BrotherhoodsEnd_FirstMode_DealsThreeToEachCreatureAndPlaneswalker_AndDestroysNoArtifact()
    {
        var board = new[] { "Karn, the Great Creator", "Jace, the Mind Sculptor", "Mind Stone", "Hill Giant", "Wurmcoil Engine" };
        var t = LiveTable.Create(
            new Seat(Hand: ["Brotherhood's End"], Battlefield: [.. Lands, .. board]),
            new Seat(Battlefield: [.. Lands, .. board]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Brotherhood's End");
        var watched = new[] { t.Alice, t.Bob }.SelectMany(p => board.Select(n => t.In(p, ZoneType.Battlefield, n))).ToList();
        t.ModeAnswer = 0;
        Dictionary<ICard, (ZoneType Zone, int Loyalty)>? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(spell),
            () => { after = watched.ToDictionary(c => c, c => (c.Zone, (c as Planeswalker)?.Loyalty ?? -1)); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("Brotherhood's End resolved and the main phase went on");
        var karns = after!.Where(kv => kv.Key.Name == "Karn, the Great Creator").Select(kv => kv.Value).ToList();
        karns.Should().HaveCount(2).And.OnlyContain(v => v.Zone == ZoneType.Battlefield && v.Loyalty == 2,
            "3 damage to a planeswalker removes 3 loyalty counters (CR 120.3c): Karn 5 -> 2, on both sides");
        after.Where(kv => kv.Key.Name == "Jace, the Mind Sculptor").Select(kv => kv.Value.Zone)
            .Should().HaveCount(2).And.OnlyContain(z => z == ZoneType.Graveyard, "Jace 3 -> 0 loyalty is put into the graveyard (CR 704.5i)");
        after.Where(kv => kv.Key.Name == "Mind Stone").Select(kv => kv.Value.Zone)
            .Should().HaveCount(2).And.OnlyContain(z => z == ZoneType.Battlefield, "only the chosen mode happens: no artifact is destroyed");
        after.Where(kv => kv.Key.Name == "Hill Giant").Select(kv => kv.Value.Zone)
            .Should().HaveCount(2).And.OnlyContain(z => z == ZoneType.Graveyard, "3 damage to each creature: a 3/3 on each side dies (CR 704.5g)");
        after.Where(kv => kv.Key.Name == "Wurmcoil Engine").Select(kv => kv.Value.Zone)
            .Should().HaveCount(2).And.OnlyContain(z => z == ZoneType.Battlefield, "a 6/6 survives 3 damage");
    }

    [Fact]
    [Validates("Brotherhood's End", 1)]
    [Validates("Brotherhood's End", 3)]
    public async Task Burn_BrotherhoodsEnd_SecondMode_DestroysOnlyArtifactsWithManaValueThreeOrLess_OnBothSides()
    {
        var board = new[] { "Wurmcoil Engine", "Mind Stone", "Ornithopter", "Spellskite", "Grizzly Bears" };
        var t = LiveTable.Create(
            new Seat(Hand: ["Brotherhood's End"], Battlefield: [.. Lands, .. board]),
            new Seat(Battlefield: [.. Lands, .. board]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Brotherhood's End");
        var watched = new[] { t.Alice, t.Bob }.SelectMany(p => board.Select(n => t.In(p, ZoneType.Battlefield, n))).ToList();
        t.ModeAnswer = 1;
        Dictionary<ICard, (ZoneType Zone, int Damage)>? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(spell),
            () => { after = watched.ToDictionary(c => c, c => (c.Zone, (c as Creature)?.Damage ?? 0)); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("Brotherhood's End resolved and the main phase went on");
        IEnumerable<(ZoneType Zone, int Damage)> Of(string name) => after!.Where(kv => kv.Key.Name == name).Select(kv => kv.Value);
        Of("Wurmcoil Engine").Should().HaveCount(2).And.OnlyContain(v => v.Zone == ZoneType.Battlefield && v.Damage == 0,
            "mana value 6 is not 3 or less, on either side; and the damage mode was not chosen");
        foreach (var small in new[] { "Mind Stone", "Ornithopter", "Spellskite" })
            Of(small).Should().HaveCount(2).And.OnlyContain(v => v.Zone == ZoneType.Graveyard, $"{small} is an artifact with mana value 3 or less");
        Of("Grizzly Bears").Should().HaveCount(2).And.OnlyContain(v => v.Zone == ZoneType.Battlefield && v.Damage == 0,
            "not an artifact; and the damage mode was not chosen");
    }

    [Fact]
    public async Task DestroyAll_SplitUp_TappedMode_DestroysOnlyTappedCreatures_OnBothSides()
    {
        var board = new[] { "Grizzly Bears", "Hill Giant" };
        var t = LiveTable.Create(
            new Seat(Hand: ["Split Up"], Battlefield: [.. Lands, .. board]),
            new Seat(Battlefield: [.. Lands, .. board]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Split Up");
        var giants = new[] { t.In(t.Alice, ZoneType.Battlefield, "Hill Giant"), t.In(t.Bob, ZoneType.Battlefield, "Hill Giant") };
        var bears = new[] { t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears"), t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears") };
        t.ModeAnswer = 0;
        (ZoneType[] Giants, ZoneType[] Bears)? after = null;

        await t.RunAsync(t.InMain(
            () => { foreach (var g in giants) ((Permanent)g).Tap(); return null; },
            () => LiveTable.Cast(spell),
            () => { after = (giants.Select(c => c.Zone).ToArray(), bears.Select(c => c.Zone).ToArray()); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("Split Up resolved and the main phase went on");
        after!.Value.Giants.Should().OnlyContain(z => z == ZoneType.Graveyard, "destroy all tapped creatures, on both sides");
        after.Value.Bears.Should().OnlyContain(z => z == ZoneType.Battlefield, "an untapped creature is not named");
    }
}
