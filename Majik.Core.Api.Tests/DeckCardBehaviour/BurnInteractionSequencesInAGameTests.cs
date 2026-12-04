using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3827: the Burn deck's known interactions, each proved as a sequence of
/// real actions in ONE game with the deck-built cards, through the facade, the
/// seats answered as a client answers: the state is asserted after each step,
/// not only at the end. The printed lines are proved one by one elsewhere;
/// these tests are about how the cards act on each other.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BurnInteractionSequencesInAGameTests
{
    // ── Shapes ──────────────────────────────────────────────────────────

    /// <summary>A seat's script: each step runs once, in order, at the first priority
    /// prompt where its condition holds; a step that returns no command waits.</summary>
    private sealed class Script
    {
        private readonly List<(Func<PromptDto, bool> When, Func<PromptDto, GameCommand?> Do)> _steps = new();
        private int _next;

        public int Done => _next;

        public Script Then(Func<PromptDto, bool> when, Func<PromptDto, GameCommand?> act)
        {
            _steps.Add((when, act));
            return this;
        }

        public GameCommand? Run(PromptDto p)
        {
            if (_next >= _steps.Count || !_steps[_next].When(p)) return null;
            var command = _steps[_next].Do(p);
            if (command is not null) _next++;
            return command;
        }
    }

    private static bool AliceMain(LiveTable t) => t.AliceTurn && t.IsMain && t.StackCount == 0;
    private static bool BobMain(LiveTable t) => !t.AliceTurn && t.IsMain && t.StackCount == 0;

    private static CastSpellCommand? CastVia(PromptDto p, ICard card, string kind, string? label = null)
    {
        var o = p.LegalActions?.CastOptions?.FirstOrDefault(x =>
            x.CardInstanceId == card.InstanceId && x.Kind == kind && (label is null || x.Label == label));
        return o is null ? null : new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, o.Id);
    }

    private static bool Offers(PromptDto p, ICard card, string kind) =>
        p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId && o.Kind == kind) == true;

    private static CastSpellCommand CastMode(ICard card, int mode) =>
        new(card.InstanceId, Array.Empty<Guid>(), null, mode);

    private static ActivateAbilityCommand? Activate(PromptDto p, ICard permanent)
    {
        var a = p.LegalActions?.ActivatableAbilities
            .FirstOrDefault(x => x.PermanentInstanceId == permanent.InstanceId && x.Kind == "Activated");
        return a is null ? null : new ActivateAbilityCommand(permanent.InstanceId, a.AbilityId);
    }

    private static bool Offered(PromptDto p, ICard permanent) =>
        p.LegalActions?.ActivatableAbilities.Any(x => x.PermanentInstanceId == permanent.InstanceId && x.Kind == "Activated") == true;

    /// <summary>Pay the next mana prompts with exactly these sources.</summary>
    private static void Pay(LiveTable t, List<string>? totals, params ICard[] sources) =>
        t.ManaAnswer = p =>
        {
            totals?.Add(p.ManaPayment!.TotalCost);
            return sources.Length == 0 ? null : new ChooseManaCommand(sources.Select(s => s.InstanceId).ToList());
        };

    private static int Tapped(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);

    private static string[] Mountains(int n) => Enumerable.Repeat("Mountain", n).ToArray();

    // ── 1. Spectacle (CR 702.118) ───────────────────────────────────────

    [Fact]
    public async Task Spectacle_SkewerIsNotOfferedBeforeAnOpponentLostLife_ThenIsOfferedForRAfterABolt()
    {
        // CR 702.118a: spectacle is available only if an opponent lost life this turn.
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: Mountains(2)), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        var totals = new List<string>();
        Pay(t, totals);
        bool? before = null, after = null;
        string? spectacleCost = null;
        int bobAfterBolt = 0;

        var alice = new Script()
            .Then(_ => AliceMain(t), p => { before = Offers(p, skewer, "Spectacle"); return LiveTable.Cast(bolt); })
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                bobAfterBolt = t.Bob.LifeTotal;
                after = Offers(p, skewer, "Spectacle");
                spectacleCost = p.LegalActions!.CastOptions!.FirstOrDefault(o => o.Kind == "Spectacle")?.ManaCost;
                return CastVia(p, skewer, "Spectacle");
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        before.Should().BeFalse("no opponent has lost life yet this turn (CR 702.118a)");
        bobAfterBolt.Should().Be(17);
        after.Should().BeTrue("Bob lost 3 life to the Bolt");
        spectacleCost.Should().Be("{R}");
        totals.Should().Equal("{R}", "{R}");
        skewer.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(14, "Bolt 3, then Skewer 3");
        Tapped(t.Alice).Should().Be(2);
    }

    [Fact]
    public async Task Spectacle_UnderThalia_TheCostIncreaseApplies_ToTheSpectacleCost()
    {
        // #3779, CR 601.2f: Thalia's {1} is added to the spectacle cost, so {R} becomes {1}{R}.
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: Mountains(4)),
            new Seat(Battlefield: ["Thalia, Guardian of Thraben"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        var totals = new List<string>();
        Pay(t, totals);
        int tappedAfterBolt = -1;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => LiveTable.Cast(bolt))
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                tappedAfterBolt = Tapped(t.Alice);
                return CastVia(p, skewer, "Spectacle");
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        tappedAfterBolt.Should().Be(2, "the Bolt costs {1}{R} under Thalia");
        totals.Should().Equal("{1}{R}", "{1}{R}");
        skewer.Zone.Should().Be(ZoneType.Graveyard);
        Tapped(t.Alice).Should().Be(4, "the spectacle cast cost {1}{R} too");
        t.Bob.LifeTotal.Should().Be(14);
    }

    [Fact]
    public async Task Spectacle_UnderThalia_IsNotOfferedWithOnlyOneLandLeft()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: Mountains(3)),
            new Seat(Battlefield: ["Thalia, Guardian of Thraben"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        bool? offered = null;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => LiveTable.Cast(bolt))
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                offered = Offers(p, skewer, "Spectacle");
                return new PassPriorityCommand();
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(17, "an opponent lost life, so spectacle is available in principle");
        offered.Should().BeFalse("the spectacle cost is {1}{R} under Thalia, and only one Mountain is untapped");
    }

    [Fact]
    public async Task Spectacle_UnderTrinisphere_TheMinimumAppliesToIt()
    {
        // CR 601.2f: a spell whose total cost is less than {3} costs {3}; the spectacle {R} is raised too.
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: Mountains(6)),
            new Seat(Battlefield: ["Trinisphere"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        var totals = new List<string>();
        Pay(t, totals);

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => LiveTable.Cast(bolt))
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p => CastVia(p, skewer, "Spectacle"));
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        totals.Should().HaveCount(2);
        totals.Should().OnlyContain(c => c.Contains('R') && c.Contains('2') || c == "{3}", "each cast costs three mana under Trinisphere");
        skewer.Zone.Should().Be(ZoneType.Graveyard);
        Tapped(t.Alice).Should().Be(6, "three Mountains for each spell");
        t.Bob.LifeTotal.Should().Be(14);
    }

    [Fact]
    public async Task Spectacle_UnderTrinisphere_IsNotOfferedWithFewerThanThreeLandsLeft()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: Mountains(5)),
            new Seat(Battlefield: ["Trinisphere"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        bool? offered = null;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => LiveTable.Cast(bolt))
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                offered = Offers(p, skewer, "Spectacle");
                return new PassPriorityCommand();
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        Tapped(t.Alice).Should().Be(3, "the Bolt cost three under Trinisphere");
        offered.Should().BeFalse("two Mountains cannot pay the three-mana minimum");
    }

    // ── 2. Eidolon, Roiling Vortex, Skullcrack ──────────────────────────

    [Fact]
    public async Task Eidolon_BothPlayersCastASmallSpell_BothTakeTwo()
    {
        // CR 603.2: "Whenever a player casts a spell with mana value 3 or less" — either player.
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Eidolon of the Great Revel"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var aliceBolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var bobBolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        (int Alice, int Bob) afterAlice = default;

        var alice = new Script().Then(_ => AliceMain(t), _ => LiveTable.Cast(aliceBolt));
        var bob = new Script()
            .Then(_ => BobMain(t), _ => { afterAlice = (t.Alice.LifeTotal, t.Bob.LifeTotal); return LiveTable.Cast(bobBolt); });
        await t.RunAsync(alice.Run, bob.Run, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        afterAlice.Should().Be((18, 17), "Alice's Bolt: Eidolon hit her for 2 and the Bolt hit Bob for 3");
        t.Alice.LifeTotal.Should().Be(15, "Bob's Bolt dealt 3 to her");
        t.Bob.LifeTotal.Should().Be(15, "Bob's own spell triggered Eidolon: 2 to him");
    }

    [Fact]
    public async Task RoilingVortex_DamagesEachPlayerInTheirUpkeep()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Roiling Vortex"]), new Seat());
        int alice = 0, bobBeforeHisUpkeep = 0, aliceDuringBobTurn = 0, bob = 0;

        var a = new Script().Then(_ => AliceMain(t), _ => { alice = t.Alice.LifeTotal; bobBeforeHisUpkeep = t.Bob.LifeTotal; return new PassPriorityCommand(); });
        var b = new Script().Then(_ => BobMain(t), _ => { bob = t.Bob.LifeTotal; aliceDuringBobTurn = t.Alice.LifeTotal; return new PassPriorityCommand(); });
        await t.RunAsync(a.Run, b.Run, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        alice.Should().Be(19, "1 damage to Alice at the beginning of her upkeep");
        bobBeforeHisUpkeep.Should().Be(20, "the damage goes to the player whose upkeep it is");
        bob.Should().Be(19, "1 damage to Bob at the beginning of his upkeep");
        aliceDuringBobTurn.Should().Be(19);
    }

    [Fact]
    public async Task RoilingVortex_ASpellCastForNoMana_DealsFiveToItsCaster_AndAPaidSpellDoesNot()
    {
        // Solitude evoked by exiling a white card spends no mana: "if no mana was spent to cast that spell".
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Solitude", "Path to Exile"], Battlefield: ["Roiling Vortex", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var solitude = t.In(t.Alice, ZoneType.Hand, "Solitude");
        var path = t.In(t.Alice, ZoneType.Hand, "Path to Exile");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.AddRange([t.Bob.Id, bears.InstanceId]);
        int upkeep = 0, afterPaid = 0;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => { upkeep = t.Alice.LifeTotal; return LiveTable.Cast(bolt); })
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                afterPaid = t.Alice.LifeTotal;
                return CastVia(p, solitude, "Evoke");
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        upkeep.Should().Be(19, "the Vortex hit Alice in her upkeep");
        afterPaid.Should().Be(19, "a Bolt paid with {R} spent mana: no punishment");
        solitude.Zone.Should().Be(ZoneType.Graveyard, "evoked, it is sacrificed (CR 702.74a)");
        path.Zone.Should().Be(ZoneType.Exile, "the evoke cost exiled a white card");
        bears.Zone.Should().Be(ZoneType.Exile, "Solitude's trigger exiled it");
        t.Alice.LifeTotal.Should().Be(14, "the evoked Solitude spent no mana: the Vortex dealt 5 to its caster");
    }

    [Fact]
    public async Task RoilingVortex_ItsControllerStopsTheOpponentsLifegain_ForTheTurn()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Roiling Vortex", "Mountain"]),
            new Seat(Hand: ["Lightning Helix"], Battlefield: ["Mountain", "Plains"]));
        var vortex = t.In(t.Alice, ZoneType.Battlefield, "Roiling Vortex");
        var helix = t.In(t.Bob, ZoneType.Hand, "Lightning Helix");
        int aliceBefore = 0;
        var activated = false;

        // Alice activates {R}: "Your opponents can't gain life this turn", then passes.
        var aliceScript = new Script().Then(p => AliceMain(t), p =>
        {
            var c = Activate(p, vortex);
            if (c is not null) { aliceBefore = t.Alice.LifeTotal; activated = true; }
            return c;
        });
        var bob = new Script().Then(_ => activated && t.AliceTurn && t.IsMain && t.StackCount == 0, _ => LiveTable.Cast(helix));
        await t.RunAsync(aliceScript.Run, bob.Run);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        helix.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(aliceBefore - 3, "the Helix still dealt 3 damage to Alice");
        t.Bob.LifeTotal.Should().Be(20, "its lifegain is stopped: Bob does not gain 3");
    }

    [Fact]
    public async Task Skullcrack_StopsLifegain_AndDamagePrevention_ForTheTurn()
    {
        // Alice: Skullcrack on Bob, then Lightning Helix on Bob. Bob answers the Helix with Deflecting Palm.
        var t = LiveTable.Create(
            new Seat(Hand: ["Skullcrack", "Lightning Helix"], Battlefield: [.. Mountains(3), "Plains", "Plains"]),
            new Seat(Hand: ["Deflecting Palm"], Battlefield: ["Mountain", "Plains"]));
        var crack = t.In(t.Alice, ZoneType.Hand, "Skullcrack");
        var helix = t.In(t.Alice, ZoneType.Hand, "Lightning Helix");
        var palm = t.In(t.Bob, ZoneType.Hand, "Deflecting Palm");
        t.PreferTargets.Add(t.Bob.Id);
        int bobAfterCrack = 0;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => LiveTable.Cast(crack))
            .Then(_ => AliceMain(t) && crack.Zone == ZoneType.Graveyard, _ =>
            {
                bobAfterCrack = t.Bob.LifeTotal;
                t.PreferTargets.Add(helix.InstanceId);
                return LiveTable.Cast(helix);
            });
        var bob = new Script().Then(_ => helix.Zone == ZoneType.Stack && !t.AliceTurn == false && t.StackCount == 1, _ => LiveTable.Cast(palm));
        await t.RunAsync(alice.Run, bob.Run);

        t.Problems.Should().BeEmpty();
        bobAfterCrack.Should().Be(17, "Skullcrack deals 3 to Bob");
        palm.Zone.Should().Be(ZoneType.Graveyard, "Bob answered the Helix with Deflecting Palm");
        helix.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(14, "damage can't be prevented this turn: the Palm prevented nothing (and reflected nothing)");
        t.Alice.LifeTotal.Should().Be(20, "players can't gain life this turn: the Helix's 3 life is not gained");
    }

    // ── 3. Searing Blaze, Boros Charm, Barbarian Ring, Sunbaked Canyon ──

    [Fact]
    public async Task SearingBlaze_WithoutLandfallOneDamage_ThenAfterAPlayedLandThree()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Searing Blaze", "Searing Blaze", "Mountain"], Battlefield: Mountains(4)),
            new Seat(Battlefield: ["Hill Giant", "Centaur Courser"]));
        var blazes = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Searing Blaze").ToList();
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var courser = t.In(t.Bob, ZoneType.Battlefield, "Centaur Courser");
        var land = t.In(t.Alice, ZoneType.Hand, "Mountain");
        int bobAfterFirst = 0, giantDamage = -1;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ =>
            {
                t.TargetOrder.Enqueue(t.Bob.Id); t.TargetOrder.Enqueue(giant.InstanceId);
                return LiveTable.Cast(blazes[0]);
            })
            .Then(_ => AliceMain(t) && blazes[0].Zone == ZoneType.Graveyard, _ =>
            {
                bobAfterFirst = t.Bob.LifeTotal;
                giantDamage = ((Creature)giant).Damage;
                return new PlayLandCommand(land.InstanceId);
            })
            .Then(_ => AliceMain(t) && land.Zone == ZoneType.Battlefield, _ =>
            {
                t.TargetOrder.Enqueue(t.Bob.Id); t.TargetOrder.Enqueue(courser.InstanceId);
                return LiveTable.Cast(blazes[1]);
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        bobAfterFirst.Should().Be(19, "no land entered this turn: 1 damage to the player");
        giantDamage.Should().Be(1, "and 1 damage to the creature");
        blazes[1].Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(16, "after a land entered: 3 damage to the player");
        courser.Zone.Should().Be(ZoneType.Graveyard, "3 damage to a 3/3 creature");
        giant.Zone.Should().Be(ZoneType.Battlefield, "the first Blaze's 1 damage did not kill it");
    }

    [Fact]
    public async Task BorosCharm_FourDamage_ThenIndestructibleSurvivesABolt_ThenDoubleStrikeAttacks()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Boros Charm", "Boros Charm", "Boros Charm"], Battlefield: [.. Mountains(3), "Plains", "Plains", "Plains", "Hill Giant"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var charms = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Boros Charm").ToList();
        var giant = t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.Attack.Add(giant.InstanceId);
        int bobAfterMode0 = 0, bobBeforeAttack = 0;
        var boltInFlight = false;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => { t.ModeAnswer = 0; return CastMode(charms[0], 0); })
            .Then(_ => AliceMain(t) && charms[0].Zone == ZoneType.Graveyard, _ =>
            {
                bobAfterMode0 = t.Bob.LifeTotal;
                t.ModeAnswer = 1;
                return CastMode(charms[1], 1);
            })
            .Then(_ => AliceMain(t) && charms[1].Zone == ZoneType.Graveyard && bolt.Zone == ZoneType.Graveyard, _ =>
            {
                bobBeforeAttack = t.Bob.LifeTotal;
                t.ModeAnswer = 2;
                t.PreferTargets.Add(giant.InstanceId);
                return CastMode(charms[2], 2);
            });
        // Bob Bolts the Giant once Alice has made her permanents indestructible.
        var bob = new Script().Then(_ => t.AliceTurn && t.IsMain && t.StackCount == 0 && charms[1].Zone == ZoneType.Graveyard, _ =>
        {
            boltInFlight = true;
            t.TargetOrder.Enqueue(giant.InstanceId);
            return LiveTable.Cast(bolt);
        });
        await t.RunAsync(alice.Run, bob.Run);

        t.Problems.Should().BeEmpty();
        bobAfterMode0.Should().Be(16, "mode 1: 4 damage to target player");
        boltInFlight.Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        giant.Zone.Should().Be(ZoneType.Battlefield, "mode 2: indestructible until end of turn: 3 damage does not destroy the 3/3 (CR 702.12b)");
        bobBeforeAttack.Should().Be(16);
        charms[2].Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(10, "mode 3: double strike: the Giant dealt 3 first-strike and 3 regular damage");
    }

    [Fact]
    public async Task BarbarianRing_TapsForRedHurtingItsController_ThenWithSevenInTheGraveyardSacrificesForTwo()
    {
        // #3805: the threshold counts cards in the graveyard when the ability is activated.
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Barbarian Ring", "Barbarian Ring", "Mountain"],
                Graveyard: Enumerable.Repeat("Wastes", 6).ToArray()),
            new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var rings = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Barbarian Ring").ToList();
        bool? belowThreshold = null, atThreshold = null;
        int aliceAfterBolt = 0, graveyardAtActivation = 0;
        t.PreferTargets.Add(t.Bob.Id);

        var alice = new Script()
            .Then(_ => AliceMain(t), p =>
            {
                belowThreshold = Offered(p, rings[1]);
                Pay(t, null, rings[0]);
                return LiveTable.Cast(bolt);
            })
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                t.ManaAnswer = null;
                aliceAfterBolt = t.Alice.LifeTotal;
                graveyardAtActivation = t.Alice.Zones.Graveyard.Count;
                atThreshold = Offered(p, rings[1]);
                return Activate(p, rings[1]);
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        belowThreshold.Should().BeFalse("six cards in the graveyard are below the threshold");
        aliceAfterBolt.Should().Be(19, "tapping the Ring for {R} dealt 1 damage to Alice");
        rings[0].Zone.Should().Be(ZoneType.Battlefield);
        graveyardAtActivation.Should().Be(7, "the Bolt is the seventh card");
        atThreshold.Should().BeTrue();
        rings[1].Zone.Should().Be(ZoneType.Graveyard, "the threshold ability sacrifices it");
        t.Bob.LifeTotal.Should().Be(15, "3 from the Bolt and 2 from the Ring");
    }

    [Fact]
    public async Task SunbakedCanyon_TapsForRedPayingOneLife_ThenAnotherSacrificesToDraw()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Sunbaked Canyon", "Sunbaked Canyon", "Wastes"]),
            new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var canyons = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Sunbaked Canyon").ToList();
        t.PreferTargets.Add(t.Bob.Id);
        int aliceAfterBolt = 0, handBefore = 0;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => { Pay(t, null, canyons[0]); return LiveTable.Cast(bolt); })
            .Then(p => AliceMain(t) && bolt.Zone == ZoneType.Graveyard, p =>
            {
                t.ManaAnswer = null;
                aliceAfterBolt = t.Alice.LifeTotal;
                handBefore = t.Alice.Zones.Hand.Count;
                return Activate(p, canyons[1]);
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        aliceAfterBolt.Should().Be(19, "{T}, Pay 1 life: Add {R}");
        ((Permanent)canyons[0]).IsTapped.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(17);
        canyons[1].Zone.Should().Be(ZoneType.Graveyard, "{1}, {T}, Sacrifice: the second Canyon paid {1} with the Wastes");
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1, "Alice drew a card");
        t.Alice.LifeTotal.Should().Be(19, "the sacrifice ability costs no life");
    }

    // ── 4. Swiftspear, Goblin Guide ─────────────────────────────────────

    [Fact]
    public async Task MonasterySwiftspear_ProwessTriggersForEachSpell_AndEndsWithTheTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Lightning Bolt", "Lightning Helix"], Battlefield: [.. Mountains(3), "Plains", "Monastery Swiftspear"]),
            new Seat());
        var spear = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Monastery Swiftspear");
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Lightning Bolt").ToList();
        var helix = t.In(t.Alice, ZoneType.Hand, "Lightning Helix");
        t.Attack.Add(spear.InstanceId);
        var sizes = new List<(int P, int T)> { };
        (int P, int T) next = default;
        (int P, int T) onBobTurn = default;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => { sizes.Add((spear.Power, spear.Toughness)); return LiveTable.Cast(bolts[0]); })
            .Then(_ => AliceMain(t) && bolts[0].Zone == ZoneType.Graveyard, _ => { sizes.Add((spear.Power, spear.Toughness)); return LiveTable.Cast(bolts[1]); })
            .Then(_ => AliceMain(t) && bolts[1].Zone == ZoneType.Graveyard, _ => { sizes.Add((spear.Power, spear.Toughness)); return LiveTable.Cast(helix); })
            .Then(_ => AliceMain(t) && helix.Zone == ZoneType.Graveyard, _ => { sizes.Add((spear.Power, spear.Toughness)); return new PassPriorityCommand(); });
        var bob = new Script().Then(_ => BobMain(t), _ => { onBobTurn = (spear.Power, spear.Toughness); return new PassPriorityCommand(); });
        await t.RunAsync(alice.Run, bob.Run, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        sizes.Should().Equal([(1, 2), (2, 3), (3, 4), (4, 5)], "+1/+1 for each noncreature spell cast (CR 702.108a)");
        t.Bob.LifeTotal.Should().Be(7, "three spells deal 3 each, then the 4/5 Swiftspear attacks for 4");
        onBobTurn.Should().Be((1, 2), "the bonus lasts until end of turn");
        next.Should().Be(default((int, int)));
    }

    private static async Task<(LiveTable T, int HandBefore)> GuideAttacks(string[]? bobLibrary, int bobWastes)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Goblin Guide"], Battlefield: ["Mountain"]),
            new Seat(Library: bobLibrary, Wastes: bobWastes));
        var guide = t.In(t.Alice, ZoneType.Hand, "Goblin Guide");
        t.Attack.Add(guide.InstanceId);
        var handBefore = -1;
        var alice = new Script().Then(_ => AliceMain(t), _ => { handBefore = t.Bob.Zones.Hand.Count; return LiveTable.Cast(guide); });
        await t.RunAsync(alice.Run);
        return (t, handBefore);
    }

    [Fact]
    public async Task GoblinGuide_AttackRevealsALand_AndThatLandGoesToTheDefendersHand()
    {
        var (t, handBefore) = await GuideAttacks(null, 20);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18, "the hasty Guide attacked and was not blocked");
        t.Bob.Zones.Hand.Count.Should().Be(handBefore + 1, "the revealed land card was put into Bob's hand (his library is all lands)");
    }

    [Fact]
    public async Task GoblinGuide_AttackRevealsANonland_AndItStaysOnTheLibrary()
    {
        var (t, handBefore) = await GuideAttacks(Enumerable.Repeat("Grizzly Bears", 30).ToArray(), 0);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18);
        t.Bob.Zones.Hand.Count.Should().Be(handBefore, "a nonland card revealed stays on top of the library");
    }

    // ── 5. Sideboard ────────────────────────────────────────────────────

    [Fact]
    public async Task DeflectingPalm_ChoosingACombatSource_PreventsItsDamage_AndReflectsIt_OnlyTheOtherAttackerHurts()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Deflecting Palm"], Battlefield: ["Mountain", "Plains"]),
            new Seat(Battlefield: ["Hill Giant", "Grizzly Bears"]));
        var palm = t.In(t.Alice, ZoneType.Hand, "Deflecting Palm");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.BobAttacks.Add((giant.InstanceId, () => t.Alice.Id));
        t.BobAttacks.Add((bears.InstanceId, () => t.Alice.Id));
        t.PreferTargets.Add(giant.InstanceId);

        var alice = new Script().Then(
            _ => !t.AliceTurn && t.StackCount == 0 && t.Facade.CurrentPhase is StepStateType.DeclareAttackers or StepStateType.DeclareBlockers,
            _ => LiveTable.Cast(palm));
        await t.RunAsync(alice.Run, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        palm.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(18, "the Giant's 3 is prevented; the Bears' 2 is not");
        t.Bob.LifeTotal.Should().Be(17, "Deflecting Palm dealt the prevented 3 to the Giant's controller");
    }

    [Fact]
    public async Task KorFirewalker_AttacksAndNoRedCreatureMayBlockIt()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kor Firewalker"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var walker = t.In(t.Alice, ZoneType.Battlefield, "Kor Firewalker");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.Attack.Add(walker.InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        var blockPrompts = t.Prompts.Where(p => p.PlayerId == t.Bob.Id && p.BlockOptions is not null).ToList();
        blockPrompts.SelectMany(p => p.BlockOptions!).Where(o => o.BlockerId == giant.InstanceId)
            .Should().OnlyContain(o => !o.AttackerIds.Contains(walker.InstanceId), "protection from red: red creatures cannot block it (CR 702.16f)");
        t.Bob.LifeTotal.Should().Be(18, "unblocked, the 2/2 dealt 2");
    }

    [Fact]
    public async Task KorFirewalker_ARedSpellCannotTargetIt_GainsOneWhenCast_AndTheRedAttackerDealsItNoDamage()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kor Firewalker"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Hill Giant"]));
        var walker = t.In(t.Alice, ZoneType.Battlefield, "Kor Firewalker");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.BobAttacks.Add((giant.InstanceId, () => t.Alice.Id));
        t.Blocks.Add((walker.InstanceId, giant.InstanceId));
        int aliceAfterBolt = 0;

        var bob = new Script().Then(_ => BobMain(t), _ => LiveTable.Cast(bolt))
            .Then(_ => BobMain(t) && bolt.Zone == ZoneType.Graveyard, _ => { aliceAfterBolt = t.Alice.LifeTotal; return new PassPriorityCommand(); });
        await t.RunAsync(_ => null, bob.Run, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        var targetPrompts = t.Prompts.Where(p => p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).ToList();
        targetPrompts.Should().NotBeEmpty();
        targetPrompts.SelectMany(p => p.Candidates ?? []).Should().NotContain(c => c.InstanceId == walker.InstanceId, "it can't be the target of a red spell");
        aliceAfterBolt.Should().Be(18, "Bolt dealt 3 to Alice; the Firewalker's trigger gained 1");
        walker.Zone.Should().Be(ZoneType.Battlefield, "the red Giant's combat damage to it was prevented");
        t.Alice.LifeTotal.Should().Be(18, "the Giant was blocked");
        ((Creature)giant).Damage.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task PathToExile_ExilesTheCreature_AndItsControllerSearchesForABasicLandTapped()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Path to Exile"], Battlefield: ["Plains"]),
            new Seat(Battlefield: ["Grizzly Bears"], Library: ["Barbarian Ring", "Forest"]));
        var path = t.In(t.Alice, ZoneType.Hand, "Path to Exile");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);

        var alice = new Script().Then(_ => AliceMain(t), _ => LiveTable.Cast(path));
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Exile);
        var search = t.Prompts.Where(p => p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand))).ToList();
        search.Should().NotBeEmpty("Bob, the creature's controller, searches (not Alice)");
        search.SelectMany(p => p.Candidates ?? p.LibraryView ?? []).Should().NotContain(c => c.Name == "Barbarian Ring", "only basic land cards are found");
        var lands = t.Bob.Zones.Battlefield.GetCards().OfType<Land>().ToList();
        lands.Should().ContainSingle("one basic land was put onto the battlefield");
        lands[0].HasSupertype(CardSupertype.Basic).Should().BeTrue();
        lands[0].IsTapped.Should().BeTrue("put onto the battlefield tapped");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().ContainSingle("Alice did not search");
    }

    [Fact]
    public async Task RestInPeace_ExilesBothGraveyards_ThenAKilledUndyingCreatureIsExiled_AndDoesNotReturn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Rest in Peace", "Lightning Bolt"], Battlefield: ["Plains", "Plains", "Mountain"], Graveyard: ["Mind Stone"]),
            new Seat(Battlefield: ["Young Wolf"], Graveyard: ["Grizzly Bears"]));
        var rip = t.In(t.Alice, ZoneType.Hand, "Rest in Peace");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var stone = t.In(t.Alice, ZoneType.Graveyard, "Mind Stone");
        var bearsInYard = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        var wolf = t.In(t.Bob, ZoneType.Battlefield, "Young Wolf");
        var plains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Plains").ToList();
        t.PreferTargets.Add(wolf.InstanceId);
        (int Alice, int Bob) yardsAfterEnter = default;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => { Pay(t, null, plains.ToArray()); return LiveTable.Cast(rip); })
            .Then(_ => AliceMain(t) && rip.Zone == ZoneType.Battlefield, _ =>
            {
                t.ManaAnswer = null;
                yardsAfterEnter = (t.Alice.Zones.Graveyard.Count, t.Bob.Zones.Graveyard.Count);
                return LiveTable.Cast(bolt);
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        yardsAfterEnter.Should().Be((0, 0), "when it enters, exile all graveyards");
        stone.Zone.Should().Be(ZoneType.Exile);
        bearsInYard.Zone.Should().Be(ZoneType.Exile);
        wolf.Zone.Should().Be(ZoneType.Exile, "the Bolt killed the Wolf, but a card that would go to a graveyard is exiled instead");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Young Wolf", "undying needs it to die: it never did, so it does not return");
        bolt.Zone.Should().Be(ZoneType.Exile, "the resolved Bolt is exiled as well");
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
    }

    [Fact]
    public async Task SmashToSmithereens_DestroysTheArtifact_AndDealsThreeToItsController()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Smash to Smithereens"], Battlefield: Mountains(2)),
            new Seat(Battlefield: ["Mind Stone", "Grizzly Bears"]));
        var smash = t.In(t.Alice, ZoneType.Hand, "Smash to Smithereens");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        t.PreferTargets.Add(stone.InstanceId);
        int bobBefore = 0;

        var alice = new Script().Then(_ => AliceMain(t), _ => { bobBefore = t.Bob.LifeTotal; return LiveTable.Cast(smash); });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        bobBefore.Should().Be(20);
        stone.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(17, "3 damage to that artifact's controller");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
    }

    [Fact]
    public async Task WearTear_Fused_DestroysTheArtifactAndTheEnchantment_ForTheTotalCost()
    {
        // CR 702.102: fuse, both halves from the hand for the combined cost {1}{R}{W}.
        var t = LiveTable.Create(
            new Seat(Hand: ["Wear"], Battlefield: ["Mountain", "Mountain", "Plains"]),
            new Seat(Battlefield: ["Mind Stone", "Blood Moon"]));
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        var moon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        t.PreferTargets.AddRange([stone.InstanceId, moon.InstanceId]);
        var totals = new List<string>();
        Pay(t, totals);
        string? fuseCost = null;
        var halves = new List<string>();

        var alice = new Script().Then(_ => AliceMain(t), p =>
        {
            halves.AddRange(p.LegalActions!.CastOptions!.Where(o => o.CardInstanceId == card.InstanceId).Select(o => $"{o.Kind}|{o.ManaCost}"));
            fuseCost = p.LegalActions.CastOptions!.FirstOrDefault(o => o.Kind == "Fuse")?.ManaCost;
            return CastVia(p, card, "Fuse");
        });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        halves.Should().Contain("SplitHalf|{1}{R}").And.Contain("SplitHalf|{W}", "each half is also offered on its own");
        fuseCost.Should().NotBeNull("with {1}{R}{W} available the fused cast is offered");
        totals.Should().ContainSingle().Which.Should().Contain("R").And.Contain("W");
        Tapped(t.Alice).Should().Be(3, "the total cost is three mana");
        stone.Zone.Should().Be(ZoneType.Graveyard, "Wear: destroy target artifact");
        moon.Zone.Should().Be(ZoneType.Graveyard, "Tear: destroy target enchantment");
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task BrotherhoodsEnd_ThreeToEachCreatureAndPlaneswalker_ThenDestroysTheSmallArtifacts()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brotherhood's End", "Brotherhood's End"], Battlefield: [.. Mountains(6), "Grizzly Bears", "Mind Stone"]),
            new Seat(Battlefield: ["Hill Giant", "Wurmcoil Engine", "Karn, the Great Creator", "Mind Stone"]));
        var ends = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Brotherhood's End").ToList();
        var aliceBears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var aliceStone = t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var engine = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Wurmcoil Engine");
        var karn = (Planeswalker)t.In(t.Bob, ZoneType.Battlefield, "Karn, the Great Creator");
        var bobStone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        (ZoneType Bears, ZoneType Giant, int Loyalty, int Damage, ZoneType Stone) afterMode0 = default;

        var alice = new Script()
            .Then(_ => AliceMain(t), _ => { t.ModeAnswer = 0; return CastMode(ends[0], 0); })
            .Then(_ => AliceMain(t) && ends[0].Zone == ZoneType.Graveyard, _ =>
            {
                afterMode0 = (aliceBears.Zone, giant.Zone, karn.Loyalty, engine.Damage, bobStone.Zone);
                t.ModeAnswer = 1;
                return CastMode(ends[1], 1);
            });
        await t.RunAsync(alice.Run);

        t.Problems.Should().BeEmpty();
        afterMode0.Should().Be((ZoneType.Graveyard, ZoneType.Graveyard, 2, 3, ZoneType.Battlefield),
            "mode 1 hits every creature (Alice's too) and planeswalker for 3 and destroys no artifact");
        ends[1].Zone.Should().Be(ZoneType.Graveyard);
        aliceStone.Zone.Should().Be(ZoneType.Graveyard, "mode 2 destroys every artifact with mana value 3 or less, whoever controls it");
        bobStone.Zone.Should().Be(ZoneType.Graveyard);
        engine.Zone.Should().Be(ZoneType.Battlefield, "Wurmcoil Engine has mana value 6");
        karn.Zone.Should().Be(ZoneType.Battlefield);
    }
}
