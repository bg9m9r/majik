using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3825: the Yawgmoth deck's known interactions, each played as a sequence
/// of real actions in ONE game (deck-built cards, through the facade, a
/// scripted seat answered as a client), asserting the outcome of every step.
/// The line proofs live in the other Yawgmoth files; these prove the cards
/// work together.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class YawgmothInteractionSequencesInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";
    private const string Grist = "Grist, the Hunger Tide";

    /// <summary>Alice's steps, each sent once, in order, at her priority prompts
    /// in a main phase with an empty stack. A step reads what the one before it
    /// did, then returns the next command.</summary>
    private static Func<PromptDto, GameCommand?> Script(LiveTable t, params Func<PromptDto, GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            return steps[next++](p);
        };
    }

    private static Permanent? Alive(Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == name);

    private static int Plus(Permanent p) => p.Counters.Count(CounterType.PlusOnePlusOne);
    private static int Minus(Permanent p) => p.Counters.Count(CounterType.MinusOneMinusOne);

    private static ActivateAbilityCommand Activate(PromptDto p, ICard card)
    {
        var a = p.LegalActions!.ActivatableAbilities.First(x => x.PermanentInstanceId == card.InstanceId && x.Kind == "Activated");
        return new ActivateAbilityCommand(card.InstanceId, a.AbilityId);
    }

    private static void OnTop(Player p, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var c = p.Zones.Library.GetCards().First(x => x.Name == names[i]);
            p.Zones.Library.RemoveCard(c);
            p.Zones.Library.InsertCardAt(i, c);
        }
    }

    // 1 ── Yawgmoth + undying ────────────────────────────────────────────

    [Fact]
    public async Task Yawgmoth_UndyingLoop_WolfReturnsWithACounter_ASecondMinusCounterCancelsIt_AndTheLoopDrawsForLife()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Yawgmoth, "Young Wolf", "Memnite"]),
            new Seat(Battlefield: ["Craw Wurm"]));
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        var yawgmoth = t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");

        (int Plus, int Minus, int Hand, int Life)? afterFirst = null, afterSecond = null;
        ZoneType? memniteAfterSecond = null;
        (int Hand, int Life)? start = null;

        (int Plus, int Minus, int Hand, int Life) Wolf() =>
            Alive(t.Alice, "Young Wolf") is { } w ? (Plus(w), Minus(w), t.Alice.Zones.Hand.Count, t.Alice.LifeTotal) : (-1, -1, t.Alice.Zones.Hand.Count, t.Alice.LifeTotal);

        // The sacrifice is chosen from PreferTargets, the target from TargetOrder
        // (targets are chosen before costs are paid: CR 601.2c, 601.2h).
        GameCommand? Sac(PromptDto p, Guid sacrifice, Guid target)
        {
            t.PreferTargets.Clear();
            t.PreferTargets.Add(sacrifice);
            t.TargetOrder.Enqueue(target);
            return Activate(p, yawgmoth);
        }

        await t.RunAsync(Script(t,
            p =>
            {
                start = (t.Alice.Zones.Hand.Count, t.Alice.LifeTotal);
                // 1. Sacrifice the Wolf (undying: no +1/+1 counter on it), -1/-1 on Bob's Wurm.
                return Sac(p, Alive(t.Alice, "Young Wolf")!.InstanceId, wurm.InstanceId);
            },
            p =>
            {
                afterFirst = Wolf();
                // 2. Sacrifice the Memnite, the -1/-1 counter goes on the returned Wolf.
                return Sac(p, memnite.InstanceId, Alive(t.Alice, "Young Wolf")!.InstanceId);
            },
            p =>
            {
                afterSecond = Wolf();
                memniteAfterSecond = memnite.Zone;
                // 3. The Wolf has no counters again: sacrifice it a second time.
                return Sac(p, Alive(t.Alice, "Young Wolf")!.InstanceId, wurm.InstanceId);
            }));

        t.Problems.Should().BeEmpty();
        start.Should().NotBeNull();
        afterFirst.Should().Be((1, 0, start!.Value.Hand + 1, start.Value.Life - 1),
            "the sacrificed Wolf came back with a +1/+1 counter (CR 702.93a); one life paid, one card drawn");
        memniteAfterSecond.Should().Be(ZoneType.Graveyard, "Memnite was the second sacrifice");
        afterSecond.Should().Be((0, 0, start.Value.Hand + 2, start.Value.Life - 2),
            "the -1/-1 counter and the +1/+1 counter were removed as a pair (CR 704.5q)");
        var wolf = Alive(t.Alice, "Young Wolf");
        wolf.Should().NotBeNull("with no +1/+1 counter on it when it died, undying returned it again");
        Plus(wolf!).Should().Be(1);
        t.Alice.LifeTotal.Should().Be(start.Value.Life - 3, "each of the three activations paid 1 life");
        t.Alice.Zones.Hand.Count.Should().Be(start.Value.Hand + 3, "and drew a card");
        Minus(wurm).Should().Be(2, "the first and third activations targeted Craw Wurm");
    }

    // 2 ── Agatha's Soul Cauldron, exile to activation ───────────────────

    [Fact]
    public async Task Cauldron_CastExileACreatureCard_TheCounteredCreatureActivatesItsAbility_PaidWithAnyColour_ButAShockStillNeedsRed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Agatha's Soul Cauldron", "Shock"],
                Battlefield: ["Hill Giant", "Forest", "Wastes", "Wastes"],
                Graveyard: ["Grim Lavamancer", "Opt", "Opt"]),
            new Seat());
        var cauldron = t.In(t.Alice, ZoneType.Hand, "Agatha's Soul Cauldron");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var forest = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Forest");
        var wastes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToArray();
        var lavamancer = t.In(t.Alice, ZoneType.Graveyard, "Grim Lavamancer");
        var castingCauldron = true;
        t.ManaAnswer = _ => new ChooseManaCommand(castingCauldron ? wastes : Array.Empty<Guid>());
        t.PreferTargets.Add(t.Bob.Id);

        var giantAbilitiesBefore = -1;
        bool? lavamancerOffered = null, shockCastable = null;
        ZoneType? lavamancerZone = null;
        var giantAbilitiesAfter = -1;
        int? counters = null;

        await t.RunAsync(Script(t,
            p =>
            {
                giantAbilitiesBefore = giant.EffectiveAbilities.OfType<IActivatedAbility>().Count(a => a is not IManaAbility);
                return LiveTable.Cast(cauldron);
            },
            p =>
            {
                // The Cauldron is on the battlefield; exile the creature card, counter the Giant.
                castingCauldron = false;
                t.TargetOrder.Enqueue(lavamancer.InstanceId);
                t.TargetOrder.Enqueue(giant.InstanceId);
                return Activate(p, Alive(t.Alice, "Agatha's Soul Cauldron")!);
            },
            p =>
            {
                lavamancerZone = lavamancer.Zone;
                counters = Plus(giant);
                var ping = giant.EffectiveAbilities.OfType<IActivatedAbility>().FirstOrDefault(a => a is not IManaAbility);
                giantAbilitiesAfter = giant.EffectiveAbilities.OfType<IActivatedAbility>().Count(a => a is not IManaAbility);
                lavamancerOffered = ping is not null && p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == giant.InstanceId && a.AbilityId == ping.Id);
                shockCastable = p.LegalActions!.CastableCardIds.Contains(shock.InstanceId);
                return ping is null ? null : new ActivateAbilityCommand(giant.InstanceId, ping.Id);
            }));

        t.Problems.Should().BeEmpty();
        giantAbilitiesBefore.Should().Be(0, "a Hill Giant has no activated abilities");
        lavamancerZone.Should().Be(ZoneType.Exile, "the Cauldron exiled the creature card from the graveyard");
        counters.Should().Be(1, "a creature card was exiled: a +1/+1 counter on the Giant (CR 603.12)");
        giantAbilitiesAfter.Should().Be(1, "with a +1/+1 counter it has Grim Lavamancer's activated ability (CR 613.1f)");
        lavamancerOffered.Should().BeTrue("the Forest can pay {R} for a creature's ability (CR 609.4b)");
        shockCastable.Should().BeFalse("the any-colour permission is for creature abilities, not spells (CR 106.6)");
        forest.IsTapped.Should().BeTrue("the Forest paid the granted ability's {R}");
        giant.IsTapped.Should().BeTrue("its {T} cost tapped the Giant");
        t.Bob.LifeTotal.Should().Be(18, "the granted ability resolved: 2 damage");
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty("its cost exiled the two Opt");
        shock.Zone.Should().Be(ZoneType.Hand);
    }

    // 3 ── Green Sun's Zenith ────────────────────────────────────────────

    [Fact]
    public async Task GreenSunsZenith_XZeroFindsDryadArbor_XThreeCannotFindYawgmoth_AndEachGreenSunsZenithIsShuffledBackIn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Green Sun's Zenith", "Green Sun's Zenith"],
                Battlefield: ["Forest", "Forest", "Forest", "Forest", "Forest"],
                Library: ["Dryad Arbor", Yawgmoth]),
            new Seat());
        var gszCards = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Green Sun's Zenith").ToList();
        var offered = new List<List<string>>();
        using var watch = t.Facade.SubscribePrompts(p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)))
                lock (offered) offered.Add((p.Candidates ?? []).Select(c => c.Name).ToList());
        });
        (ZoneType First, bool Arbor)? afterFirst = null;

        await t.RunAsync(Script(t,
            p => { t.XAnswer = 0; return LiveTable.Cast(gszCards[0], 0); },
            p =>
            {
                afterFirst = (gszCards[0].Zone, Alive(t.Alice, "Dryad Arbor") is not null);
                t.XAnswer = 3;
                return LiveTable.Cast(gszCards[1], 3);
            }));

        t.Problems.Should().BeEmpty();
        afterFirst.Should().Be((ZoneType.Library, true),
            "X = 0 found Dryad Arbor (a green creature, mana value 0) and put it onto the battlefield; the spell was shuffled into the library");
        offered.Should().HaveCount(2);
        offered[0].Should().Equal("Dryad Arbor");
        offered[1].Should().BeEmpty("Yawgmoth is black, so X = 3 finds nothing in this library (it names only green creature cards)");
        gszCards.Should().OnlyContain(c => c.Zone == ZoneType.Library, "Green Sun's Zenith shuffles itself into its owner's library (CR 701.24)");
        Alive(t.Alice, Yawgmoth).Should().BeNull();
        t.Alice.Zones.Library.GetCards().Should().Contain(c => c.Name == Yawgmoth);
    }

    // 4 ── Grist as a creature card off the battlefield ───────────────────

    [Fact]
    public async Task Grist_InTheLibraryItIsACreatureCard_GreenSunsZenithXThreeFindsIt_OnTheBattlefieldItIsAPlaneswalkerWithThreeLoyalty()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Green Sun's Zenith"], Battlefield: ["Forest", "Forest", "Forest", "Forest"], Library: [Grist]),
            new Seat());
        var gsz = t.In(t.Alice, ZoneType.Hand, "Green Sun's Zenith");
        var grist = t.In(t.Alice, ZoneType.Library, Grist);
        var offered = new List<string>();
        using var watch = t.Facade.SubscribePrompts(p =>
        {
            if (p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)))
                lock (offered) offered.AddRange((p.Candidates ?? []).Select(c => c.Name));
        });
        bool? creatureInLibrary = null;
        MajikCharacteristics? inLibrary = null;

        await t.RunAsync(Script(t, p =>
        {
            creatureInLibrary = grist.HasType(CardType.Creature);
            inLibrary = new(grist.CardTypes.ToList(), grist.Subtypes.ToList());
            t.XAnswer = 3;
            return LiveTable.Cast(gsz, 3);
        }));
        t.Problems.Should().BeEmpty();
        creatureInLibrary.Should().BeTrue("Grist is a creature card in every zone but the battlefield (CR 604.3)");
        inLibrary!.Types.Should().Contain([CardType.Creature, CardType.Planeswalker]);
        offered.Should().Contain(Grist, "a green creature card with mana value 3 is found by X = 3");
        grist.Zone.Should().Be(ZoneType.Battlefield);
        grist.HasType(CardType.Creature).Should().BeFalse("on the battlefield Grist is not a creature");
        var walker = (Planeswalker)grist;
        walker.Loyalty.Should().Be(3);
        walker.CardTypes.Should().BeEquivalentTo([CardType.Planeswalker]);
        gsz.Zone.Should().Be(ZoneType.Library);
    }

    private sealed record MajikCharacteristics(List<CardType> Types, List<CardSubtype> Subtypes);

    // 5 ── Delighted Halfling ────────────────────────────────────────────

    [Fact]
    public async Task DelightedHalfling_ItsManaMakesALegendarySpellUncounterable_ThenThePlainsPaidOneIsCountered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Isamaru, Hound of Konda", "Isamaru, Hound of Konda"], Battlefield: ["Delighted Halfling", "Plains"]),
            new Seat(Hand: ["Counterspell", "Counterspell"], Battlefield: ["Island", "Island", "Island", "Island"]));
        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        var isamarus = t.Alice.Zones.Hand.GetCards().Where(c => c.Name.StartsWith("Isamaru")).ToList();
        var counters = t.Bob.Zones.Hand.GetCards().Where(c => c.Name == "Counterspell").ToList();
        var castHalfling = true;
        t.ManaAnswer = p => p.PlayerId == t.Alice.Id && castHalfling
            ? new ChooseManaCommand([halfling.InstanceId])
            : new ChooseManaCommand(Array.Empty<Guid>());
        ZoneType? firstAfterCounterspell = null;
        var bobCasts = 0;

        await t.RunAsync(
            Script(t,
                p => LiveTable.Cast(isamarus[0]),
                p =>
                {
                    firstAfterCounterspell = isamarus[0].Zone;
                    castHalfling = false;
                    return LiveTable.Cast(isamarus[1]);
                }),
            p =>
            {
                // Bob answers each Isamaru on the stack with a Counterspell.
                var onStack = isamarus.FirstOrDefault(c => c.Zone == ZoneType.Stack);
                var spare = counters.FirstOrDefault(c => c.Zone == ZoneType.Hand);
                if (onStack is null || spare is null) return null;
                bobCasts++;
                return LiveTable.Cast(spare);
            });

        t.Problems.Should().BeEmpty();
        bobCasts.Should().BeGreaterThanOrEqualTo(2, "Bob tried to counter both legendary spells");
        firstAfterCounterspell.Should().Be(ZoneType.Battlefield,
            "paid with the Halfling's mana the legendary spell can't be countered (Counterspell does nothing)");
        isamarus[1].Zone.Should().Be(ZoneType.Graveyard, "paid with a Plains, the second legendary spell is countered");
        counters.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard, "both Counterspells resolved and were spent");
    }

    // 6 ── Alice's turn: Endurance, Plague Engineer, Boseiju, Toxic Deluge ─

    [Fact]
    public async Task EvokedEndurance_PlagueEngineerNamingBear_BoseijuChannel_ThenToxicDelugePayingXLife_InOneTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Endurance", "Llanowar Elves", "Plague Engineer", "Boseiju, Who Endures", "Toxic Deluge"],
                Battlefield: ["Swamp", "Swamp", "Forest", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes"]),
            new Seat(Battlefield: ["Grizzly Bears", "Hill Giant", "Underground Mortuary"],
                Graveyard: ["Shock", "Opt"], Library: ["Swamp"]));
        var endurance = t.In(t.Alice, ZoneType.Hand, "Endurance");
        var elves = t.In(t.Alice, ZoneType.Hand, "Llanowar Elves");
        var engineer = t.In(t.Alice, ZoneType.Hand, "Plague Engineer");
        var boseiju = t.In(t.Alice, ZoneType.Hand, "Boseiju, Who Endures");
        var deluge = t.In(t.Alice, ZoneType.Hand, "Toxic Deluge");
        var bears = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var giant = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var mortuary = t.In(t.Bob, ZoneType.Battlefield, "Underground Mortuary");
        t.PreferNames.Add("Bear");
        t.XAnswer = 3;
        var swamps = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Swamp").Select(c => c.InstanceId).ToArray();
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest").InstanceId;
        var wastes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToArray();
        // Each spell or ability names its sources, so each colour is left for the next.
        Guid[] pay = [];
        t.ManaAnswer = _ => new ChooseManaCommand(pay);

        (ZoneType Endurance, ZoneType Elves, int BobGrave)? afterEvoke = null;
        ((int, int) Bears, (int, int) Giant)? afterEngineer = null;
        (ZoneType Boseiju, ZoneType Mortuary, bool Swamp)? afterChannel = null;

        await t.RunAsync(Script(t,
            p =>
            {
                t.PreferTargets.Clear();
                t.PreferTargets.Add(t.Bob.Id);
                t.PreferTargets.Add(elves.InstanceId);
                var evoke = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == endurance.InstanceId && o.Kind == "Evoke");
                return evoke is null ? null : new CastSpellCommand(endurance.InstanceId, Array.Empty<Guid>(), null, null, evoke.Id);
            },
            p =>
            {
                afterEvoke = (endurance.Zone, elves.Zone, t.Bob.Zones.Graveyard.Count);
                pay = [swamps[0], wastes[0], wastes[1]];
                return LiveTable.Cast(engineer);
            },
            p =>
            {
                afterEngineer = ((bears.GetPower(), bears.GetToughness()), (giant.GetPower(), giant.GetToughness()));
                t.PreferTargets.Clear();
                t.PreferTargets.Add(mortuary.InstanceId);
                pay = [forest, wastes[2]];
                return Activate(p, boseiju);
            },
            p =>
            {
                afterChannel = (boseiju.Zone, mortuary.Zone, t.Bob.Zones.Battlefield.GetCards().Any(c => c.Name == "Swamp"));
                pay = [swamps[1], wastes[3], wastes[4]];
                return LiveTable.Cast(deluge, 3);
            }));

        t.Problems.Should().BeEmpty();
        afterEvoke.Should().NotBeNull();
        afterEvoke!.Value.Elves.Should().Be(ZoneType.Exile, "the green card was exiled as the evoke cost (CR 702.74a)");
        afterEvoke.Value.Endurance.Should().Be(ZoneType.Graveyard, "evoked, it is sacrificed when it enters");
        afterEvoke.Value.BobGrave.Should().Be(0, "its enters trigger put Bob's graveyard on the bottom of his library");
        engineer.Zone.Should().Be(ZoneType.Graveyard, "Toxic Deluge's -3/-3 later killed the 2/2 Engineer too");
        afterEngineer.Should().NotBeNull();
        afterEngineer!.Value.Bears.Should().Be((1, 1), "Plague Engineer naming Bear gives Bob's Bears -1/-1");
        afterEngineer.Value.Giant.Should().Be((3, 3), "a Giant is not a Bear");
        afterChannel.Should().NotBeNull();
        afterChannel!.Value.Boseiju.Should().Be(ZoneType.Graveyard, "channel discards it as a cost");
        afterChannel.Value.Mortuary.Should().Be(ZoneType.Graveyard, "Boseiju destroyed the nonbasic land");
        afterChannel.Value.Swamp.Should().BeTrue("its controller searched for a land with a basic land type");
        t.Alice.LifeTotal.Should().Be(17, "Toxic Deluge was cast for X = 3: three life paid");
        bears.Zone.Should().Be(ZoneType.Graveyard);
        giant.Zone.Should().Be(ZoneType.Graveyard, "-3/-3 killed the 3/3 Hill Giant");
        deluge.Zone.Should().Be(ZoneType.Graveyard);
    }

    // 6 ── Orcish Bowmasters on the opponent's extra draw ─────────────────

    [Fact]
    public async Task OrcishBowmasters_BobsDrawStepCardIsFree_HisDivinationDrawsEachPingHimAndAmass()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Orcish Bowmasters"]),
            new Seat(Hand: ["Divination"], Battlefield: ["Island", "Island", "Island"]));
        var divination = t.In(t.Bob, ZoneType.Hand, "Divination");
        var bobDraws = 0;
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e => { if (ReferenceEquals(e.Player, t.Bob)) Interlocked.Increment(ref bobDraws); });
        int? lifeAtMain = null, drawsAtMain = null;
        var cast = false;

        await t.RunAsync(
            _ => null,
            p =>
            {
                if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || cast) return null;
                cast = true;
                lifeAtMain = t.Bob.LifeTotal;
                drawsAtMain = bobDraws;
                return LiveTable.Cast(divination);
            },
            maxTurns: 2);

        t.Problems.Should().BeEmpty();
        drawsAtMain.Should().Be(1, "Bob drew his draw step card");
        lifeAtMain.Should().Be(20, "the first card he draws in his draw step does not trigger Orcish Bowmasters");
        bobDraws.Should().Be(3, "then Divination drew two more");
        t.Bob.LifeTotal.Should().Be(18, "each of those two draws made Bowmasters deal 1 damage to Bob");
        var army = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Subtypes.Contains(CardSubtype.Army));
        Plus(army).Should().Be(2, "each trigger amassed Orcs 1: two +1/+1 counters on the one Army (CR 701.47)");
    }

    // 7 ── a sacrifice cost is never chosen by auto-pay ───────────────────

    [Fact]
    public async Task ASacrificeCost_IsNeverChosenByAutoPay_YawgmothsAndSeersAreExplicit_PhyrexianTowerOnlyWhenNamed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Duress"],
                Battlefield: [Yawgmoth, "Viscera Seer", "Young Wolf", "Phyrexian Tower"]),
            new Seat());
        var duress = t.In(t.Alice, ZoneType.Hand, "Duress");
        var tower = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Phyrexian Tower");
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var sacrificed = new List<string>();
        t.Facade.EventBus.Subscribe<PermanentSacrificedEvent>(e => { lock (sacrificed) sacrificed.Add(e.SacrificedCard.Name); });
        var named = false;
        t.ManaAnswer = _ => named ? new ChooseManaCommand([tower.InstanceId]) : new ChooseManaCommand(Array.Empty<Guid>());
        t.DeclineTargets = false;
        t.PreferTargets.Add(t.Bob.Id);
        List<string>? seerOptions = null;
        List<string> afterAuto = [];
        (ZoneType Duress, bool Tapped)? afterRefusal = null;

        await t.RunAsync(Script(t,
            p => LiveTable.Cast(duress),
            p =>
            {
                // 1. Auto-pay could not pay {B} (only the Tower can): the cast backed out, nothing was sacrificed.
                afterRefusal = (duress.Zone, tower.IsTapped);
                afterAuto = [.. sacrificed];
                // 2. Viscera Seer's sacrifice is an explicit choice from every creature we control.
                t.PreferNames.Clear();
                t.PreferNames.Add("Young Wolf");
                return Activate(p, seer);
            },
            p =>
            {
                // 3. Name the Tower: its cost sacrifices a creature, chosen by Alice.
                named = true;
                t.PreferNames.Clear();
                t.PreferNames.Add("Viscera Seer");
                return LiveTable.Cast(duress);
            }));

        t.Problems.Should().OnlyContain(m => m.Contains("Auto-pay will not sacrifice a source"),
            "the only refusal is the engine declining the empty (auto-pay) answer");
        var manaPrompts = t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseManaCommand))).ToList();
        manaPrompts.Should().NotBeEmpty();
        manaPrompts[0].ManaPayment!.AutoPayAvailable.Should().BeFalse("auto-pay never sacrifices a creature to pay (CR 601.2g, 605.3a)");
        afterRefusal.Should().Be((ZoneType.Hand, false), "the cast was reversed and the Tower stayed untapped");
        afterAuto.Should().BeEmpty("auto-pay sacrificed nothing");
        var seerChoice = t.Prompts.First(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChoiceCommand)));
        seerOptions = (seerChoice.ChoiceOptions?.Select(o => o.Label) ?? (seerChoice.Candidates ?? []).Select(c => c.Name)).ToList();
        seerOptions.Should().Contain([Yawgmoth, "Young Wolf"], "Seer's sacrifice is chosen by Alice among her creatures, not by the engine");
        sacrificed.Should().Contain("Young Wolf", "the creature Alice chose was sacrificed to the Seer");
        duress.Zone.Should().Be(ZoneType.Graveyard, "named, the Tower paid {B}{B} and Duress resolved");
        tower.IsTapped.Should().BeTrue();
        sacrificed.Should().HaveCount(2, "one creature for the Seer, one for the Tower's cost: nothing else was sacrificed by a payment");
    }

    [Fact]
    public async Task VisceraSeer_CanSacrificeItself_AsAnExplicitChoice()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Young Wolf"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        t.PreferNames.Add("Viscera Seer");

        await t.RunAsync(Script(t, p => Activate(p, seer)));

        t.Problems.Should().BeEmpty();
        var choice = t.Prompts.First(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChoiceCommand)));
        (choice.ChoiceOptions?.Select(o => o.Label) ?? (choice.Candidates ?? []).Select(c => c.Name))
            .Should().Contain("Viscera Seer", "its cost is 'Sacrifice a creature': the Seer itself is a legal choice");
        seer.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task PhyrexianTower_NamedToPay_AsksWhichCreatureToSacrifice()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Duress"], Battlefield: ["Phyrexian Tower", "Grizzly Bears", "Hill Giant"]), new Seat());
        var duress = t.In(t.Alice, ZoneType.Hand, "Duress");
        var tower = t.In(t.Alice, ZoneType.Battlefield, "Phyrexian Tower");
        var giant = t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferNames.Add("Hill Giant");
        t.PreferTargets.Add(t.Bob.Id);
        t.ManaAnswer = _ => new ChooseManaCommand([tower.InstanceId]);

        await t.RunAsync(Script(t, p => LiveTable.Cast(duress)));

        t.Problems.Should().BeEmpty();
        var choice = t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChoiceCommand)),
            "which creature to sacrifice is Alice's choice").Subject;
        (choice.ChoiceOptions?.Select(o => o.Label) ?? (choice.Candidates ?? []).Select(c => c.Name))
            .Should().BeEquivalentTo(["Hill Giant", "Grizzly Bears"], "Alice chose between her two creatures");
        giant.Zone.Should().Be(ZoneType.Graveyard, "the named creature was sacrificed");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }
}
