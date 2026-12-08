using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — the Eldrazi Tron deck's noncreature artifacts and its planeswalker proved in real games with
/// deck-built cards: Chalice of the Void, Relic of Progenitus, Talisman of Resilience and Karn, the Great
/// Creator (Expedition Map's lines are proved in <c>ExpeditionMapInAGameTests</c>).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronArtifactsInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    private static ActivateAbilityCommand Ability(ICard card, int index)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ElementAt(index);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static bool Offered(PromptDto p, ICard card, int index)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ElementAt(index);
        return p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id) == true;
    }

    private static int Charge(ICard c) => ((Permanent)c).Counters.Count(CounterType.Charge);

    // ── Chalice of the Void ─────────────────────────────────────────────

    [Theory]
    [Validates("Chalice of the Void", 1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Chalice_CastForX_EntersWithXChargeCounters(int x)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Chalice of the Void"], Battlefield: Wastes(4)), new Seat());
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, x)));
        t.Problems.Should().BeEmpty();
        chalice.Zone.Should().Be(ZoneType.Battlefield);
        Charge(chalice).Should().Be(x, "{X}{X}: it enters with X charge counters (CR 107.3, 122.1)");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(w => w.Name == "Wastes" && w.IsTapped).Should().Be(2 * x);
    }

    [Fact]
    [Validates("Chalice of the Void", 2)]
    public async Task ChaliceAtOne_CountersItsOwnersManaValueOneSpell_ButNotManaValueZeroOrFour_AndNotALandPlay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chalice of the Void", "Lightning Bolt", "Memnite", "Hill Giant", "Mountain"],
                Battlefield: [.. Wastes(2), "Mountain", "Mountain", .. Wastes(4)]),
            new Seat());
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var memnite = t.In(t.Alice, ZoneType.Hand, "Memnite");
        var giant = t.In(t.Alice, ZoneType.Hand, "Hill Giant");
        var land = t.Alice.Zones.Hand.GetCards().First(c => c.Name == "Mountain");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(chalice, 1),
            () => LiveTable.Cast(bolt),
            () => LiveTable.Cast(memnite),
            () => LiveTable.Cast(giant),
            () => new PlayLandCommand(land.InstanceId)));
        t.Problems.Should().BeEmpty();
        Charge(chalice).Should().Be(1);
        bolt.Zone.Should().Be(ZoneType.Graveyard, "mana value 1 equals the counters: countered, though its owner cast it (CR 701.6a)");
        t.Bob.LifeTotal.Should().Be(20, "the Bolt never resolved");
        memnite.Zone.Should().Be(ZoneType.Battlefield, "mana value 0 is not 1");
        giant.Zone.Should().Be(ZoneType.Battlefield, "mana value 4 is not 1");
        land.Zone.Should().Be(ZoneType.Battlefield, "playing a land is not casting a spell (CR 305.1)");
    }

    [Fact]
    [Validates("Chalice of the Void", 2)]
    public async Task ChaliceAtZero_CountersAManaValueZeroSpell_ButNotManaValueOne()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chalice of the Void", "Memnite", "Lightning Bolt"], Battlefield: [.. Wastes(2), "Mountain"]), new Seat());
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var memnite = t.In(t.Alice, ZoneType.Hand, "Memnite");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 0), () => LiveTable.Cast(memnite), () => LiveTable.Cast(bolt)));
        t.Problems.Should().BeEmpty();
        Charge(chalice).Should().Be(0);
        memnite.Zone.Should().Be(ZoneType.Graveyard, "mana value 0 equals zero counters");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(17, "mana value 1 is not 0: the Bolt resolved");
    }

    [Fact]
    [Validates("Chalice of the Void", 2)]
    public async Task ChaliceAtOne_CountersAnOpponentsManaValueOneSpell()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chalice of the Void"], Battlefield: Wastes(2)),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);
        var cast = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 1)), p =>
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(bolt);
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "Bob's Bolt was countered by Alice's Chalice");
    }

    [Fact]
    [Validates("Chalice of the Void", 1)]
    public async Task ChaliceAtOne_NoPlayerCanRespondToItWithoutItsCounter_OpponentsBoltInResponseIsCountered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chalice of the Void"], Battlefield: Wastes(2)),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);
        // Bob casts the Bolt at the first priority he gets once Chalice is on the
        // battlefield: by then it already has its counter (no trigger is waiting
        // to add it), so the Bolt is countered.
        int? counterWhenBobResponded = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 1)), p =>
        {
            if (chalice.Zone != ZoneType.Battlefield || bolt.Zone != ZoneType.Hand) return null;
            counterWhenBobResponded = Charge(chalice);
            return LiveTable.Cast(bolt);
        });
        t.Problems.Should().BeEmpty();
        counterWhenBobResponded.Should().Be(1, "CR 122.6, 614.1c: Chalice enters with its counter; no player ever sees it with none");
        Charge(chalice).Should().Be(1);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20, "CR 122.6, 614.1c: Chalice enters with its counter, so the Bolt cast in response is countered");
    }

    // ── Relic of Progenitus ─────────────────────────────────────────────

    [Fact]
    [Validates("Relic of Progenitus", 1)]
    public async Task Relic_Tap_TargetPlayerExilesACardFromTheirGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Relic of Progenitus"], Graveyard: ["Memnite"]),
            new Seat(Graveyard: ["Shock", "Grizzly Bears"]));
        var relic = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Relic of Progenitus");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(() => Ability(relic, 0)));
        t.Problems.Should().BeEmpty();
        relic.IsTapped.Should().BeTrue("{T} is the cost");
        t.Bob.Zones.Exile.Count.Should().Be(1, "the target player exiles one card");
        t.Bob.Zones.Graveyard.Count.Should().Be(1);
        t.Alice.Zones.Graveyard.Count.Should().Be(1, "only the target's graveyard is touched");
        relic.Zone.Should().Be(ZoneType.Battlefield, "the first ability does not sacrifice it");
    }

    [Fact]
    [Validates("Relic of Progenitus", 2)]
    public async Task Relic_OneAndExile_ExilesAllGraveyards_AndDrawsACard_OnlyWhenOneCanBePaid()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Relic of Progenitus", "Wastes"], Graveyard: ["Memnite", "Shock"]),
            new Seat(Graveyard: ["Grizzly Bears", "Mountain"]));
        var relic = t.In(t.Alice, ZoneType.Battlefield, "Relic of Progenitus");
        var handBefore = -1;
        await t.RunAsync(t.InMain(() => { handBefore = t.Alice.Zones.Hand.Count; return Ability(relic, 1); }));
        t.Problems.Should().BeEmpty();
        relic.Zone.Should().Be(ZoneType.Exile, "exiled as a cost");
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Bob.Zones.Graveyard.Count.Should().Be(0, "all graveyards are exiled");
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1, "draw a card");

        var broke = LiveTable.Create(new Seat(Battlefield: ["Relic of Progenitus"], Graveyard: ["Memnite"]), new Seat());
        var r2 = broke.In(broke.Alice, ZoneType.Battlefield, "Relic of Progenitus");
        bool? offered = null;
        await broke.RunAsync(broke.InMain(() => { offered = Offered(broke.Prompts.Last(), r2, 1); return null; }));
        offered.Should().BeFalse("with nothing to pay {1}");
        r2.Zone.Should().Be(ZoneType.Battlefield);
        broke.Alice.Zones.Graveyard.Count.Should().Be(1);
    }

    // ── Talisman of Resilience ──────────────────────────────────────────

    [Fact]
    [Validates("Talisman of Resilience", 1)]
    public async Task Talisman_TapsForColorless_WithNoDamage()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Talisman of Resilience"]), new Seat());
        var talisman = t.In(t.Alice, ZoneType.Battlefield, "Talisman of Resilience");
        var colorless = -1;
        await t.RunAsync(t.InMain(() => new ActivateManaAbilityCommand(talisman.InstanceId, "C"), () => { colorless = t.Alice.ManaPool.Colorless; return null; }));
        t.Problems.Should().BeEmpty();
        colorless.Should().Be(1);
        t.Alice.LifeTotal.Should().Be(20, "the {C} ability deals no damage");
    }

    [Theory]
    [Validates("Talisman of Resilience", 2)]
    [InlineData("B")]
    [InlineData("G")]
    public async Task Talisman_TapsForBlackOrGreen_AndDealsOneDamageToItsController(string color)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Talisman of Resilience"]), new Seat());
        var talisman = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Talisman of Resilience");
        var pool = (b: -1, g: -1);
        await t.RunAsync(t.InMain(() => new ActivateManaAbilityCommand(talisman.InstanceId, color), () => { pool = (t.Alice.ManaPool.Black, t.Alice.ManaPool.Green); return null; }));
        t.Problems.Should().BeEmpty();
        talisman.IsTapped.Should().BeTrue();
        pool.Should().Be(color == "B" ? (1, 0) : (0, 1));
        t.Alice.LifeTotal.Should().Be(19, "this artifact deals 1 damage to you");
    }
}
