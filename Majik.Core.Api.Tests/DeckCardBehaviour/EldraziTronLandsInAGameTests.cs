using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — the Eldrazi Tron deck's lands, proved in real games with deck-built
/// cards: the three Urza's lands (Tron), Wastes, Eldrazi Temple, Cavern of
/// Souls and Sanctum of Ugin.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronLandsInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    /// <summary>Taps <paramref name="tap"/> for mana in Alice's first main phase and returns the
    /// colorless mana in her pool afterwards.</summary>
    private static async Task<int> ColorlessAfterTapping(string[] battlefield, string tap)
    {
        var t = LiveTable.Create(new Seat(Battlefield: battlefield), new Seat());
        var land = t.In(t.Alice, ZoneType.Battlefield, tap);
        var colorless = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(land.InstanceId, "C"),
            () => { colorless = t.Alice.ManaPool.Colorless; return null; }));
        t.Problems.Should().BeEmpty();
        ((Permanent)land).IsTapped.Should().BeTrue($"{tap} was tapped for mana");
        return colorless;
    }

    // ── Urza's Mine, Urza's Power Plant, Urza's Tower: Tron ─────────────

    [Theory]
    [Validates("Urza's Mine", 1)]
    [InlineData("Urza's Mine", "Urza's Power Plant,Urza's Tower", 2)]
    [InlineData("Urza's Mine", "Urza's Power Plant", 1)]
    [InlineData("Urza's Mine", "Urza's Tower", 1)]
    [InlineData("Urza's Mine", "Urza's Mine,Wastes", 1)]
    [InlineData("Urza's Mine", "", 1)]
    public async Task UrzasMine_MakesTwoWithBothOtherTronLands_OneOtherwise(string tap, string others, int expected)
        => (await ColorlessAfterTapping(Split(tap, others), tap)).Should().Be(expected, "CR 605.1a: the mana ability reads the lands in play when it is activated");

    [Theory]
    [Validates("Urza's Power Plant", 1)]
    [InlineData("Urza's Power Plant", "Urza's Mine,Urza's Tower", 2)]
    [InlineData("Urza's Power Plant", "Urza's Mine", 1)]
    [InlineData("Urza's Power Plant", "Urza's Tower", 1)]
    [InlineData("Urza's Power Plant", "Urza's Power Plant,Wastes", 1)]
    [InlineData("Urza's Power Plant", "", 1)]
    public async Task UrzasPowerPlant_MakesTwoWithBothOtherTronLands_OneOtherwise(string tap, string others, int expected)
        => (await ColorlessAfterTapping(Split(tap, others), tap)).Should().Be(expected);

    [Theory]
    [Validates("Urza's Tower", 1)]
    [InlineData("Urza's Tower", "Urza's Mine,Urza's Power Plant", 3)]
    [InlineData("Urza's Tower", "Urza's Mine", 1)]
    [InlineData("Urza's Tower", "Urza's Power Plant", 1)]
    [InlineData("Urza's Tower", "Urza's Tower,Wastes", 1)]
    [InlineData("Urza's Tower", "", 1)]
    public async Task UrzasTower_MakesThreeWithBothOtherTronLands_OneOtherwise(string tap, string others, int expected)
        => (await ColorlessAfterTapping(Split(tap, others), tap)).Should().Be(expected);

    private static string[] Split(string tap, string others) =>
        new[] { tap }.Concat(others.Split(',', StringSplitOptions.RemoveEmptyEntries)).ToArray();

    [Fact]
    [Validates("Urza's Mine", 1)]
    [Validates("Urza's Power Plant", 1)]
    [Validates("Urza's Tower", 1)]
    public async Task Tron_TheThreeLandsAlone_PaySevenMana_AndTwoOfThemDoNot()
    {
        // Devourer of Destiny costs {5}{C}{C}: seven mana from three lands.
        var tron = new[] { "Urza's Mine", "Urza's Power Plant", "Urza's Tower" };
        var t = LiveTable.Create(new Seat(Hand: ["Devourer of Destiny"], Battlefield: tron), new Seat(Battlefield: ["Hill Giant"]));
        var devourer = t.In(t.Alice, ZoneType.Hand, "Devourer of Destiny");
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId);
        bool? offered = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || offered is not null) return null;
            offered = p.LegalActions?.CastableCardIds.Contains(devourer.InstanceId);
            return LiveTable.Cast(devourer);
        });
        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("2 + 2 + 3 = 7 mana");
        devourer.Zone.Should().Be(ZoneType.Battlefield);

        var two = LiveTable.Create(new Seat(Hand: ["Devourer of Destiny"], Battlefield: ["Urza's Mine", "Urza's Power Plant", .. Wastes(2)]), new Seat());
        var d2 = two.In(two.Alice, ZoneType.Hand, "Devourer of Destiny");
        bool? offered2 = null;
        await two.RunAsync(p =>
        {
            if (!two.AliceTurn || !two.IsMain || two.StackCount > 0 || offered2 is not null) return null;
            offered2 = p.LegalActions?.CastableCardIds.Contains(d2.InstanceId);
            return null;
        });
        offered2.Should().BeFalse("without Urza's Tower the three lands make 1 + 1 + 1 + 1 = 4 mana, not 7");
        d2.Zone.Should().Be(ZoneType.Hand);
    }

    // ── Wastes ──────────────────────────────────────────────────────────

    [Fact]
    [Validates("Wastes", 1)]
    public async Task Wastes_TapsForOneColorless_AndNoColoredMana()
    {
        (await ColorlessAfterTapping(["Wastes"], "Wastes")).Should().Be(1);
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Wastes"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        bool? offered = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || offered is not null) return null;
            offered = p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId);
            return null;
        });
        offered.Should().BeFalse("{C} is colorless and pays no {R} (CR 106.1b)");
    }

    // ── Eldrazi Temple ──────────────────────────────────────────────────

    [Fact]
    [Validates("Eldrazi Temple", 1)]
    public async Task EldraziTemple_TapsForOneColorless_ThatPaysAnySpell()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Chalice of the Void"], Battlefield: ["Eldrazi Temple", "Wastes"]), new Seat());
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var temple = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Eldrazi Temple");
        // Chalice at X=1 costs {2}; paying it by naming only the Temple's {C} and the Wastes.
        t.XAnswer = 1;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 1)));
        t.Problems.Should().BeEmpty();
        chalice.Zone.Should().Be(ZoneType.Battlefield, "any spell may be paid with the Temple's {C} line plus a Wastes");
        temple.IsTapped.Should().BeTrue();
    }

    [Fact]
    [Validates("Eldrazi Temple", 2)]
    public async Task EldraziTemple_TwoColorless_PayAColorlessEldraziSpell()
    {
        // Matter Reshaper {2}{C}: the Temple's {C}{C} plus a Wastes.
        var t = LiveTable.Create(new Seat(Hand: ["Matter Reshaper"], Battlefield: ["Eldrazi Temple", "Wastes"]), new Seat());
        var reshaper = t.In(t.Alice, ZoneType.Hand, "Matter Reshaper");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(reshaper)));
        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name is "Eldrazi Temple" or "Wastes")
            .Should().OnlyContain(c => c.IsTapped, "the Temple's {C}{C} and the Wastes paid the {2}{C}");
    }

    [Fact]
    [Validates("Eldrazi Temple", 2)]
    public async Task EldraziTemple_TwoColorless_DoNotPayANonEldraziSpell_AndANamedTempleIsRefused()
    {
        // Mind Stone is {2}: Temple's {C}{C} would pay it if unrestricted; its {C} line plus nothing is one short.
        var t = LiveTable.Create(new Seat(Hand: ["Mind Stone"], Battlefield: ["Eldrazi Temple"]), new Seat());
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        var temple = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Eldrazi Temple");
        t.ManaAnswer = _ => new ChooseManaCommand([temple.InstanceId]);
        bool? offered = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || offered is not null) return null;
            offered = p.LegalActions?.CastableCardIds.Contains(stone.InstanceId);
            return null;
        });
        offered.Should().BeFalse("its {C}{C} is spent only on colorless Eldrazi spells and their abilities (CR 106.4); Mind Stone is neither");
        stone.Zone.Should().Be(ZoneType.Hand);
        temple.IsTapped.Should().BeFalse();

        var named = LiveTable.Create(new Seat(Hand: ["Mind Stone"], Battlefield: ["Eldrazi Temple"]), new Seat());
        var stone2 = named.In(named.Alice, ZoneType.Hand, "Mind Stone");
        var temple2 = (Permanent)named.In(named.Alice, ZoneType.Battlefield, "Eldrazi Temple");
        named.ManaAnswer = _ => new ChooseManaCommand([temple2.InstanceId]);
        await named.RunAsync(named.InMain(() => LiveTable.Cast(stone2)));
        stone2.Zone.Should().Be(ZoneType.Hand, "a named Temple is refused for Mind Stone");
        temple2.IsTapped.Should().BeFalse("a refused payment taps nothing");
    }

    [Fact]
    [Validates("Eldrazi Temple", 2)]
    public async Task EldraziTemple_TwoColorless_PayAnActivatedAbilityOfAColorlessEldrazi()
    {
        // Eldrazi Displacer ({2}{C}: blink another creature) is a colorless Eldrazi: its ability costs three, and the
        // Temple's {C}{C} plus a Wastes pay it; Temple + Wastes unrestricted would make only 1 + 1 = 2.
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Eldrazi Displacer", "Eldrazi Temple", "Wastes"]), new Seat(Battlefield: ["Memnite"]));
        var displacer = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Eldrazi Displacer");
        var abilityOf = (Permanent p) => p.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility).Id;
        bool? displacerOffered = null;
        await t.RunAsync(t.InMain(() =>
        {
            var legal = t.Prompts.Last().LegalActions!.ActivatableAbilities;
            displacerOffered = legal.Any(a => a.PermanentInstanceId == displacer.InstanceId && a.AbilityId == abilityOf(displacer));
            return null;
        }));
        displacerOffered.Should().BeTrue("the Temple's {C}{C} may be spent on a colorless Eldrazi's activated ability (CR 106.6)");
    }

    // ── Sanctum of Ugin ─────────────────────────────────────────────────

    [Fact]
    [Validates("Sanctum of Ugin", 1)]
    public async Task SanctumOfUgin_TapsForOneColorless()
        => (await ColorlessAfterTapping(["Sanctum of Ugin"], "Sanctum of Ugin")).Should().Be(1);

    [Theory]
    [Validates("Sanctum of Ugin", 2)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SanctumOfUgin_CastingAColorlessSpellOfManaValueTen_MaySacrificeItToFetchAColorlessCreature(bool yes)
    {
        // Ulamog, the Ceaseless Hunger is colorless, mana value 10. Reality Smasher (colorless creature) is the card
        // to find; Hill Giant is a colored creature card that must not be fetched.
        var t = LiveTable.Create(
            new Seat(Hand: ["Ulamog, the Ceaseless Hunger"], Battlefield: ["Sanctum of Ugin", .. Wastes(10)], Library: ["Reality Smasher", "Hill Giant"]),
            new Seat(Battlefield: ["Wastes", "Wastes"]));
        var sanctum = t.In(t.Alice, ZoneType.Battlefield, "Sanctum of Ugin");
        var smasher = t.In(t.Alice, ZoneType.Library, "Reality Smasher");
        var giant = t.In(t.Alice, ZoneType.Library, "Hill Giant");
        var devourer = t.In(t.Alice, ZoneType.Hand, "Ulamog, the Ceaseless Hunger");
        foreach (var w in t.Bob.Zones.Battlefield.GetCards()) t.PreferTargets.Add(w.InstanceId);
        t.YesNoAnswer = yes;
        var offeredToFetch = new List<string>();
        var script = t.InMain(() => LiveTable.Cast(devourer));
        await t.RunAsync(p =>
        {
            if (p.Candidates is { Count: > 0 } && p.PlayerId == t.Alice.Id) lock (offeredToFetch) offeredToFetch.AddRange(p.Candidates.Select(c => c.Name));
            return script(p);
        });
        t.Problems.Should().BeEmpty();
        devourer.Zone.Should().Be(ZoneType.Battlefield);
        sanctum.Zone.Should().Be(yes ? ZoneType.Graveyard : ZoneType.Battlefield, "the sacrifice is optional");
        smasher.Zone.Should().Be(yes ? ZoneType.Hand : ZoneType.Library, "a colorless creature card is put into the hand");
        giant.Zone.Should().Be(ZoneType.Library, "Hill Giant is not colorless");
    }

    [Fact]
    [Validates("Sanctum of Ugin", 2)]
    public async Task SanctumOfUgin_CastingAColorlessSpellOfManaValueSix_DoesNotTrigger()
    {
        // Wurmcoil Engine is colorless with mana value 6.
        var t = LiveTable.Create(
            new Seat(Hand: ["Wurmcoil Engine"], Battlefield: ["Sanctum of Ugin", .. Wastes(6)], Library: ["Reality Smasher"]), new Seat());
        var sanctum = t.In(t.Alice, ZoneType.Battlefield, "Sanctum of Ugin");
        var smasher = t.In(t.Alice, ZoneType.Library, "Reality Smasher");
        var wurmcoil = t.In(t.Alice, ZoneType.Hand, "Wurmcoil Engine");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(wurmcoil)));
        t.Problems.Should().BeEmpty();
        wurmcoil.Zone.Should().Be(ZoneType.Battlefield);
        sanctum.Zone.Should().Be(ZoneType.Battlefield, "mana value 6 is below 7");
        smasher.Zone.Should().Be(ZoneType.Library);
        t.Prompts.Where(p => p.YesNoView?.SourceCardName == "Sanctum of Ugin").Should().BeEmpty();
    }
}
