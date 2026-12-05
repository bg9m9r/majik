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
/// #4367 — the Eldrazi Tron sideboard's artifacts (the cards Karn's -2 fetches) proved in real games with
/// deck-built cards: Cursed Totem, Liquimetal Coating, Pithing Needle, Ratchet Bomb, Soul-Guide Lantern and
/// The Stone Brain.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronSideboardArtifactsInAGameTests
{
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

    private static string Dump(LiveTable t)
    {
        lock (t.Prompts)
            return string.Join(" ;; ", t.Prompts.Where(p => !p.ExpectedKinds.Contains(nameof(PassPriorityCommand)) || p.LegalActions == null).Select(p =>
                $"{(p.PlayerId == t.Alice.Id ? "A" : "B")}:{string.Join("/", p.ExpectedKinds)}|{p.Label}|{p.ChoiceView?.Kind}|opts={string.Join(",", (p.ChoiceOptions ?? []).Take(3).Select(o => o.Label))}|cand={p.Candidates?.Count}"));
    }

    private static CardSnapshotDto Snap(LiveTable t, ICard c) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards).Single(x => x.InstanceId == c.InstanceId);

    // ── Cursed Totem ────────────────────────────────────────────────────

    [Fact(Skip = "#3844 Cursed Totem does not stop creatures' activated abilities (Walking Ballista can still be activated)")]
    [Validates("Cursed Totem", 1)]
    public async Task CursedTotem_StopsACreaturesActivatedAbility_OfEitherPlayer()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cursed Totem"], Battlefield: ["Walking Ballista", .. Wastes(2)]), new Seat(Battlefield: ["Walking Ballista"]));
        var totem = t.In(t.Alice, ZoneType.Hand, "Cursed Totem");
        var mine = t.In(t.Alice, ZoneType.Battlefield, "Walking Ballista");
        ((Permanent)mine).Counters.Add(CounterType.PlusOnePlusOne, 2);
        bool? before = null, after = null;
        var script = t.InMain(() => { before = Offered(t.Prompts.Last(), mine, 1); return LiveTable.Cast(totem); }, () => { after = Offered(t.Prompts.Last(), mine, 1); return null; });
        await t.RunAsync(script);
        t.Problems.Should().BeEmpty();
        before.Should().BeTrue("the control: the Ballista's ping is offered before the Totem");
        after.Should().BeFalse("CR 602.5: activated abilities of creatures can't be activated");
    }

    [Fact]
    [Validates("Cursed Totem", 1)]
    public async Task CursedTotem_DoesNotStopANoncreatureArtifactsAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cursed Totem"], Battlefield: ["Expedition Map", .. Wastes(4)]), new Seat());
        var totem = t.In(t.Alice, ZoneType.Hand, "Cursed Totem");
        var map = t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        bool? after = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(totem), () => { after = Offered(t.Prompts.Last(), map, 0); return null; }));
        t.Problems.Should().BeEmpty();
        totem.Zone.Should().Be(ZoneType.Battlefield);
        after.Should().BeTrue("an artifact that is not a creature is unaffected");
    }

    [Fact(Skip = "#3761 Cursed Totem does not stop creatures' mana abilities (CR 605.1a)")]
    [Validates("Cursed Totem", 1)]
    public async Task CursedTotem_StopsACreaturesManaAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cursed Totem"], Battlefield: ["Llanowar Elves", .. Wastes(2)]), new Seat());
        var totem = t.In(t.Alice, ZoneType.Hand, "Cursed Totem");
        var elves = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Llanowar Elves");
        var paying = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToList();
        t.ManaAnswer = _ => new ChooseManaCommand(paying);
        var pool = -1;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(totem), () => new ActivateManaAbilityCommand(elves.InstanceId, "G"), () => { pool = t.Alice.ManaPool.Green; return null; }));
        pool.Should().Be(0, "Llanowar Elves' {T}: Add {G} is an activated ability of a creature");
    }

    // ── Liquimetal Coating ──────────────────────────────────────────────

    [Fact]
    [Validates("Liquimetal Coating", 1)]
    public async Task LiquimetalCoating_TargetPermanentBecomesAnArtifactInAdditionToItsTypes_UntilEndOfTurn()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Liquimetal Coating"]), new Seat(Battlefield: ["Hill Giant"]));
        var coating = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Liquimetal Coating");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        string[]? during = null;
        string[]? bobsTurn = null;
        await t.RunAsync(t.InMain(() => Ability(coating, 0), () => { during = Snap(t, giant).Types.ToArray(); return null; }), p =>
        {
            if (bobsTurn is null && !t.AliceTurn && t.IsMain && t.StackCount == 0) bobsTurn = Snap(t, giant).Types.ToArray();
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        coating.IsTapped.Should().BeTrue();
        during.Should().Contain(["Artifact", "Creature"], "an artifact in addition to its other types (CR 205.1b)");
        bobsTurn.Should().NotBeNull();
        bobsTurn.Should().NotContain("Artifact", "until end of turn");
        bobsTurn.Should().Contain("Creature");
    }

    [Fact]
    [Validates("Liquimetal Coating", 1)]
    public async Task LiquimetalCoating_ALand_BecomesAnArtifactLand_AndStillTapsForMana()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Liquimetal Coating", "Wastes"]), new Seat());
        var coating = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Liquimetal Coating");
        var land = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        t.PreferTargets.Add(land.InstanceId);
        string[]? during = null;
        var colorless = -1;
        await t.RunAsync(t.InMain(() => Ability(coating, 0), () =>
        {
            during = Snap(t, land).Types.ToArray();
            return new ActivateManaAbilityCommand(land.InstanceId, "C");
        }, () => { colorless = t.Alice.ManaPool.Colorless; return null; }));
        t.Problems.Should().BeEmpty();
        during.Should().Contain(["Land", "Artifact"]);
        colorless.Should().Be(1, "it keeps its other abilities");
    }

    // ── Pithing Needle ──────────────────────────────────────────────────

    /// <summary>Alice casts Pithing Needle (paid with her Wastes) naming <paramref name="named"/>, one of Bob's permanents
    /// (the engine offers only the opponents' permanents' names, #3983); at Bob's first main phase
    /// <paramref name="probe"/> runs with Bob's prompt and returns what Bob's seat does.</summary>
    private static async Task<(LiveTable T, ICard Needle)> NeedleOnBobsPermanent(string named, string[] bobBattlefield, Func<LiveTable, PromptDto, GameCommand?> probe)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Pithing Needle"], Battlefield: Wastes(1)), new Seat(Battlefield: bobBattlefield));
        foreach (var b in t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Walking Ballista")) ((Permanent)b).Counters.Add(CounterType.PlusOnePlusOne, 1);
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        t.PreferNames.Add(named);
        t.ManaAnswer = p => p.PlayerId == t.Alice.Id ? new ChooseManaCommand([wastes.InstanceId]) : null;
        var probed = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(needle)), p =>
        {
            if (probed || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            probed = true;
            return probe(t, p);
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        needle.Zone.Should().Be(ZoneType.Battlefield);
        return (t, needle);
    }

    [Fact(Skip = "#3983 a card name can be chosen only among the opponents' battlefield names, not any card name")]
    [Validates("Pithing Needle", 1)]
    public async Task PithingNeedle_AsItEnters_ThePersonCanNameAnyCard()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Pithing Needle"], Battlefield: Wastes(1)), new Seat());
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(needle)));
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.Label != null && p.Label.Contains("card name"),
            "CR 201.3: the name may be any card's; with no opposing permanent there is still a prompt");
    }

    [Fact]
    [Validates("Pithing Needle", 1)]
    public async Task PithingNeedle_AsItEnters_ThePersonChoosesAmongTheOpponentsPermanentsNames()
    {
        var (t, _) = await NeedleOnBobsPermanent("Walking Ballista", ["Walking Ballista", "Memnite"], (_, _) => null);
        var prompt = t.Prompts.Single(p => p.PlayerId == t.Alice.Id && p.Label != null && p.Label.Contains("card name"));
        prompt.ChoiceOptions!.Select(o => o.Label).Should().Contain(["Walking Ballista", "Memnite"]);
    }

    [Fact]
    [Validates("Pithing Needle", 2)]
    public async Task PithingNeedle_NamingWalkingBallista_StopsItsActivatedAbilities_ButNotAnotherCardsAbility()
    {
        bool? ping = null, otherCard = null;
        ICard? ballista = null, map = null;
        var t = LiveTable.Create(new Seat(Hand: ["Pithing Needle"], Battlefield: Wastes(1)), new Seat(Battlefield: ["Walking Ballista", "Expedition Map", .. Wastes(2)]));
        ballista = t.In(t.Bob, ZoneType.Battlefield, "Walking Ballista");
        ((Permanent)ballista).Counters.Add(CounterType.PlusOnePlusOne, 2);
        map = t.In(t.Bob, ZoneType.Battlefield, "Expedition Map");
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        t.PreferNames.Add("Walking Ballista");
        t.ManaAnswer = p => p.PlayerId == t.Alice.Id ? new ChooseManaCommand([wastes.InstanceId]) : null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(needle)), p =>
        {
            if (ping is not null || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            ping = Offered(p, ballista, 1);
            otherCard = Offered(p, map, 0);
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        needle.Zone.Should().Be(ZoneType.Battlefield);
        ping.Should().BeFalse("CR 602.5: activated abilities of sources named Walking Ballista can't be activated");
        otherCard.Should().BeTrue("Expedition Map has another name");
    }

    [Fact]
    [Validates("Pithing Needle", 2)]
    public async Task PithingNeedle_NamingAnotherCard_LeavesWalkingBallistaAlone()
    {
        bool? ping = null;
        var t = LiveTable.Create(new Seat(Hand: ["Pithing Needle"], Battlefield: Wastes(1)), new Seat(Battlefield: ["Walking Ballista", "Memnite"]));
        var ballista = t.In(t.Bob, ZoneType.Battlefield, "Walking Ballista");
        ((Permanent)ballista).Counters.Add(CounterType.PlusOnePlusOne, 2);
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        t.PreferNames.Add("Memnite");
        t.ManaAnswer = p => p.PlayerId == t.Alice.Id ? new ChooseManaCommand([wastes.InstanceId]) : null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(needle)), p =>
        {
            if (ping is not null || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            ping = Offered(p, ballista, 1);
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        ping.Should().BeTrue("the chosen name is Memnite's");
    }

    [Fact]
    [Validates("Pithing Needle", 2)]
    public async Task PithingNeedle_UnlessTheyAreManaAbilities_TheNamedSourceStillTapsForMana()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Pithing Needle"], Battlefield: Wastes(1)), new Seat(Battlefield: ["Mind Stone"]));
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var wastes = t.In(t.Alice, ZoneType.Battlefield, "Wastes");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        t.PreferNames.Add("Mind Stone");
        t.ManaAnswer = p => p.PlayerId == t.Alice.Id ? new ChooseManaCommand([wastes.InstanceId]) : null;
        bool? drawOffered = null;
        var colorless = -1;
        var step = 0;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(needle)), p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step = 1; drawOffered = Offered(p, stone, 0); return new ActivateManaAbilityCommand(stone.InstanceId, "C"); }
            if (step == 1) { step = 2; colorless = t.Bob.ManaPool.Colorless; }
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        drawOffered.Should().BeFalse("its {1},{T}, sacrifice: draw is an activated ability of a source with the chosen name");
        colorless.Should().Be(1, "unless they're mana abilities (CR 605.1a)");
    }

    // ── Ratchet Bomb ────────────────────────────────────────────────────

    [Fact]
    [Validates("Ratchet Bomb", 1)]
    public async Task RatchetBomb_Tap_PutsAChargeCounterOnIt()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Ratchet Bomb"]), new Seat());
        var bomb = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ratchet Bomb");
        await t.RunAsync(t.InMain(() => Ability(bomb, 0)));
        t.Problems.Should().BeEmpty();
        bomb.IsTapped.Should().BeTrue();
        bomb.Counters.Count(CounterType.Charge).Should().Be(1);
        bomb.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Ratchet Bomb", 2)]
    public async Task RatchetBomb_TapAndSacrifice_DestroysEachNonlandPermanentWithManaValueEqualToItsCounters_OnlyThose()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Ratchet Bomb", "Mind Stone", "Expedition Map", "Memnite", "Wastes"]),
            new Seat(Battlefield: ["Mind Stone", "Grizzly Bears", "Hill Giant", "Wastes"]));
        var bomb = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ratchet Bomb");
        bomb.Counters.Add(CounterType.Charge, 2);
        var aliceStone = t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var map = t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var bobStone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        await t.RunAsync(t.InMain(() => Ability(bomb, 1)));
        t.Problems.Should().BeEmpty();
        bomb.Zone.Should().Be(ZoneType.Graveyard, "sacrificed as a cost");
        new[] { aliceStone, bobStone, bears }.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard, "mana value 2 equals the 2 charge counters");
        new[] { map, memnite, giant }.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield, "mana values 1, 0 and 4 are not 2");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Wastes").Should().Be(1, "lands are not destroyed");
    }

    [Fact]
    [Validates("Ratchet Bomb", 2)]
    public async Task RatchetBomb_AtZeroCounters_DestroysTheManaValueZeroNonlandPermanents_ButNoLand()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Ratchet Bomb", "Memnite", "Expedition Map", "Wastes"]), new Seat());
        var bomb = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ratchet Bomb");
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var map = t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        await t.RunAsync(t.InMain(() => Ability(bomb, 1)));
        t.Problems.Should().BeEmpty();
        memnite.Zone.Should().Be(ZoneType.Graveyard);
        map.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Wastes").Should().Be(1);
    }

    // ── Soul-Guide Lantern ──────────────────────────────────────────────

    [Fact]
    [Validates("Soul-Guide Lantern", 1)]
    public async Task SoulGuideLantern_Enters_ExilesTargetCardFromAGraveyard()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Soul-Guide Lantern"], Battlefield: Wastes(1), Graveyard: ["Memnite"]), new Seat(Graveyard: ["Shock", "Mountain"]));
        var lantern = t.In(t.Alice, ZoneType.Hand, "Soul-Guide Lantern");
        var shock = t.In(t.Bob, ZoneType.Graveyard, "Shock");
        t.PreferTargets.Add(shock.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(lantern)));
        t.Problems.Should().BeEmpty();
        lantern.Zone.Should().Be(ZoneType.Battlefield);
        shock.Zone.Should().Be(ZoneType.Exile, "the targeted card");
        t.Bob.Zones.Graveyard.Count.Should().Be(1, "only the one card");
        t.Alice.Zones.Graveyard.Count.Should().Be(1);
    }

    [Fact]
    [Validates("Soul-Guide Lantern", 2)]
    public async Task SoulGuideLantern_TapSacrifice_ExilesEachOpponentsGraveyard_NotItsControllers()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Soul-Guide Lantern"], Graveyard: ["Memnite"]), new Seat(Graveyard: ["Shock", "Mountain", "Grizzly Bears"]));
        var lantern = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Soul-Guide Lantern");
        await t.RunAsync(t.InMain(() => Ability(lantern, 0)));
        t.Problems.Should().BeEmpty();
        lantern.Zone.Should().Be(ZoneType.Graveyard, "sacrificed as a cost");
        t.Bob.Zones.Graveyard.Count.Should().Be(0);
        t.Bob.Zones.Exile.Count.Should().Be(3);
        t.Alice.Zones.Graveyard.Count.Should().Be(2, "its controller's graveyard is untouched (and the Lantern joins it)");
    }

    [Fact]
    [Validates("Soul-Guide Lantern", 3)]
    public async Task SoulGuideLantern_OneTapSacrifice_DrawsACard_OnlyWhenOneCanBePaid()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Soul-Guide Lantern", "Wastes"]), new Seat());
        var lantern = t.In(t.Alice, ZoneType.Battlefield, "Soul-Guide Lantern");
        var handBefore = -1;
        await t.RunAsync(t.InMain(() => { handBefore = t.Alice.Zones.Hand.Count; return Ability(lantern, 1); }));
        t.Problems.Should().BeEmpty();
        lantern.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1);

        var broke = LiveTable.Create(new Seat(Battlefield: ["Soul-Guide Lantern"]), new Seat());
        var l2 = broke.In(broke.Alice, ZoneType.Battlefield, "Soul-Guide Lantern");
        bool? offered = null;
        await broke.RunAsync(broke.InMain(() => { offered = Offered(broke.Prompts.Last(), l2, 1); return null; }));
        offered.Should().BeFalse("nothing to pay {1}");
        l2.Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── The Stone Brain ─────────────────────────────────────────────────

    [Fact(Skip = "#3983 The Stone Brain never asks for a card name (nothing is exiled)")]
    [Validates("The Stone Brain", 1)]
    public async Task TheStoneBrain_NamesACard_ExilesUpToFourFromGraveyardHandAndLibrary_AndTheyDrawForEachFromHand()
    {
        // The name offered is one of the opponent's permanents (#3983): Bob has a Walking Ballista in play, and five more
        // across his graveyard, hand and library.
        var t = LiveTable.Create(
            new Seat(Battlefield: ["The Stone Brain", .. Wastes(2)]),
            new Seat(Hand: ["Walking Ballista", "Walking Ballista", "Shock"], Battlefield: ["Walking Ballista"], Graveyard: ["Walking Ballista"],
                Library: ["Walking Ballista", "Walking Ballista"]));
        var brain = t.In(t.Alice, ZoneType.Battlefield, "The Stone Brain");
        var onBattlefield = t.Bob.Zones.Battlefield.GetCards().Single(c => c.Name == "Walking Ballista");
        ((Permanent)onBattlefield).Counters.Add(CounterType.PlusOnePlusOne, 1);
        t.PreferNames.Add("Walking Ballista");
        t.PreferTargets.Add(t.Bob.Id);
        var handBefore = -1;
        var ballistasInHandBefore = -1;
        await t.RunAsync(t.InMain(() =>
        {
            handBefore = t.Bob.Zones.Hand.Count;
            ballistasInHandBefore = t.Bob.Zones.Hand.GetCards().Count(c => c.Name == "Walking Ballista");
            return Ability(brain, 0);
        }));
        t.Problems.Should().BeEmpty();
        brain.Zone.Should().Be(ZoneType.Exile, "exiled as a cost");
        var exiled = t.Bob.Zones.Exile.GetCards().ToList();
        exiled.Should().HaveCount(4, "up to four cards with that name, of the five in his graveyard, hand and library");
        exiled.Should().OnlyContain(c => c.Name == "Walking Ballista");
        onBattlefield.Zone.Should().Be(ZoneType.Battlefield, "only graveyard, hand and library are searched");
        var fromHand = ballistasInHandBefore - t.Bob.Zones.Hand.GetCards().Count(c => c.Name == "Walking Ballista" && c.Zone == ZoneType.Hand);
        t.Bob.Zones.Hand.Count.Should().Be(handBefore - fromHand + fromHand, "he draws a card for each card exiled from his hand");
        t.Bob.Zones.Hand.GetCards().Should().Contain(c => c.Name == "Shock");
    }
}
