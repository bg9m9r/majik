using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4461 — Ajani, Ral and Tamiyo: both faces, every printed line, in real games
/// through the facade. Each is exiled and returns transformed (CR 712.14a), a
/// new object (CR 400.7) that enters with its loyalty (CR 306.5b), and its
/// loyalty abilities are activated at sorcery speed, once a turn (CR 606.3).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TransformingPlaneswalkersInAGameTests
{
    private const string Ajani = "Ajani, Nacatl Pariah";
    private const string Ral = "Ral, Monsoon Mage";
    private const string Tamiyo = "Tamiyo, Inquisitive Student";
    private const string Bolt = "Lightning Bolt";
    private const string Season = "Doubling Season";
    private const string Bears = "Grizzly Bears";

    private static string[] Times(int n, string card) => Enumerable.Repeat(card, n).ToArray();

    private static Permanent Perm(LiveTable t, Core.Players.Player p, ZoneType zone, string name) =>
        (Permanent)t.In(p, zone, name);

    private static int Loyalty(Permanent p) => p.GetEffectiveLoyalty() ?? -1;

    private static bool Transformed(Card c) => c.MdfcState!.IsBackFace && c.Zone == ZoneType.Battlefield;

    private static GameCommand Activate(Permanent walker, int change) =>
        new ActivateLoyaltyAbilityCommand(walker.InstanceId,
            walker.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == change).Id);

    private static CardSnapshotDto Shown(LiveTable t, ICard card) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == card.InstanceId);

    /// <summary>A script: each step is taken once, in order, at Alice's first
    /// main-phase priority with an empty stack where it returns a command.</summary>
    private static Func<PromptDto, GameCommand?> Steps(LiveTable t, params Func<PromptDto, GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var command = steps[next](p);
            if (command != null) next++;
            return command;
        };
    }

    /// <summary>Cast the next Bolt in hand at Bob until Ral has transformed.</summary>
    private static Func<PromptDto, GameCommand?> UntilRalTransforms(LiveTable t, Card ral, Func<PromptDto, GameCommand?> then) =>
        p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (Transformed(ral)) return then(p);
            var bolt = t.Alice.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == Bolt);
            return bolt is null ? null : LiveTable.Cast(bolt);
        };

    private static LiveTable RalTable(string[]? extraHand = null, string[]? extraBoard = null, Seat? bob = null,
        string[]? library = null) =>
        LiveTable.Create(
            new Seat(
                Hand: [.. Times(6, Bolt), .. extraHand ?? []],
                Battlefield: [Ral, .. Times(8, "Mountain"), .. extraBoard ?? []],
                Library: library,
                Wastes: library is null ? 20 : 0),
            bob ?? new Seat());

    // ── Ral, Monsoon Mage ────────────────────────────────────────────────

    [Fact]
    public async Task Ral_InstantsCostOneLess()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Searing Spear"], Battlefield: [Ral, "Mountain"]), new Seat());
        var spear = t.In(t.Alice, ZoneType.Hand, "Searing Spear");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spear)));

        t.Problems.Should().BeEmpty();
        spear.Zone.Should().Be(ZoneType.Graveyard, "one Mountain pays a {1}{R} instant");
    }

    /// <summary>A transformed card is not a Planeswalker instance: a spell that
    /// says "player or planeswalker" still hits it.</summary>
    [Fact]
    public async Task TransformedPlaneswalker_IsHitByPlayerOrPlaneswalkerBurn()
    {
        const string burn = "Skullcrack";
        var t = RalTable(extraHand: [burn], extraBoard: Times(6, "Mountain"));
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var spell = t.In(t.Alice, ZoneType.Hand, burn);
        var cast = false;
        var before = 0;
        t.TargetAnswer = _ => cast ? new ChooseTargetsCommand([ral.InstanceId]) : null;
        var after = new List<int>();
        t.Observe = _ => { if (cast && spell.Zone == ZoneType.Graveyard && after.Count == 0) after.Add(Loyalty((Permanent)ral)); };
        var bolts = UntilRalTransforms(t, ral, _ =>
        {
            cast = true;
            before = Loyalty((Permanent)ral);
            return LiveTable.Cast(spell);
        });

        await t.RunAsync(p => cast ? null : bolts(p));

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        if (before <= 3)
            ral.Zone.Should().Be(ZoneType.Graveyard);
        else
            after.Should().Equal(before - 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Ral_CoinFlip_DamagesOnALoss_AndReturnsHimTransformedOnAWin(int seed)
    {
        var t = RalTable();
        t.Seed = seed;
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var moves = new List<(ZoneType From, ZoneType To)>();
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, ral)) moves.Add((e.FromZone, e.ToZone));
        });
        var casts = 0;
        var script = UntilRalTransforms(t, ral, _ => null);

        await t.RunAsync(p =>
        {
            var command = script(p);
            if (command is CastSpellCommand) casts++;
            return command;
        });

        t.Problems.Should().BeEmpty();
        var damage = 20 - t.Alice.LifeTotal;
        if (!Transformed(ral))
        {
            damage.Should().Be(6, "every flip was lost: Ral deals 1 damage to you each time");
            return;
        }
        damage.Should().Be(casts - 1, "each lost flip is 1 damage; the won flip is none");
        moves.Should().Equal((ZoneType.Battlefield, ZoneType.Exile), (ZoneType.Exile, ZoneType.Battlefield));
        Loyalty((Permanent)ral).Should().Be(2 + casts,
            "printed loyalty 2 and one more for each instant or sorcery cast this turn");
        Shown(t, ral).Name.Should().Be("Ral, Leyline Prodigy");
        Shown(t, ral).Types.Should().Equal("Planeswalker");
        Shown(t, ral).Loyalty.Should().Be(2 + casts);
        ((Permanent)ral).EffectiveAbilities.OfType<LoyaltyAbility>()
            .Select(a => a.LoyaltyChange).Should().BeEquivalentTo(new[] { 1, -2, -8 });
    }

    [Fact]
    public async Task Ral_DecliningTheWonFlip_KeepsHimACreature()
    {
        var t = RalTable();
        t.YesNoAnswer = false;
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);

        await t.RunAsync(UntilRalTransforms(t, ral, _ => null));

        t.Problems.Should().BeEmpty();
        Transformed(ral).Should().BeFalse();
        ral.Zone.Should().Be(ZoneType.Battlefield);
        (20 - t.Alice.LifeTotal).Should().BeLessThan(6, "at least one of six flips was won and declined");
    }

    [Fact]
    public async Task Ral_OnTheOpponentsTurn_DoesNotFlip()
    {
        var t = LiveTable.Create(new Seat(Hand: [Bolt, Bolt], Battlefield: [Ral, "Mountain", "Mountain"]), new Seat());
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);

        await t.RunAsync(p =>
        {
            if (t.AliceTurn || t.StackCount > 0) return null;
            var bolt = t.Alice.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == Bolt);
            return bolt is null ? null : LiveTable.Cast(bolt);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(14, "both Bolts resolved on Bob's turn");
        t.Alice.LifeTotal.Should().Be(20);
        Transformed(ral).Should().BeFalse();
    }

    [Fact]
    public async Task Ral_EnteringWithDoublingSeason_DoublesAllHisLoyalty()
    {
        var t = RalTable(extraBoard: [Season]);
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var casts = 0;
        var script = UntilRalTransforms(t, ral, _ => null);

        await t.RunAsync(p =>
        {
            var command = script(p);
            if (command is CastSpellCommand) casts++;
            return command;
        });

        t.Problems.Should().BeEmpty();
        Loyalty((Permanent)ral).Should().Be(2 * (2 + casts));
    }

    [Fact]
    public async Task RalPlusOne_ReducesInstantsAndSorceries_UntilYourNextTurn()
    {
        var t = RalTable(extraHand: ["Searing Spear"]);
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var spear = t.In(t.Alice, ZoneType.Hand, "Searing Spear");
        var costs = new List<(bool AliceTurn, int Total)>();
        var before = 0;
        var activated = false;
        t.Observe = _ =>
        {
            if (activated && t.StackCount == 0)
                costs.Add((t.AliceTurn, CostReduction.GetEffectiveCost(spear, t.Alice, new[] { t.Alice, t.Bob }).TotalValue));
        };

        await t.RunAsync(UntilRalTransforms(t, ral, _ =>
        {
            if (activated) return null;
            activated = true;
            before = Loyalty((Permanent)ral);
            return Activate((Permanent)ral, 1);
        }), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        costs.Where(c => !c.AliceTurn).Should().NotBeEmpty().And.OnlyContain(c => c.Total == 1,
            "it lasts through the opponent's turn");
        costs.Last().Should().Be((true, 2), "it ends as your next turn begins");
        Loyalty((Permanent)ral).Should().Be(before + 1);
    }

    [Fact]
    public async Task RalMinusTwo_DividesTwoDamage_AndDrawsWithAnotherBluePermanent()
    {
        var t = RalTable(extraBoard: ["Delver of Secrets"], bob: new Seat(Battlefield: [Bears, "Savannah Lions"]));
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var lions = t.In(t.Bob, ZoneType.Battlefield, "Savannah Lions");
        var bearsCard = Perm(t, t.Bob, ZoneType.Battlefield, Bears);
        var activated = false;
        int before = 0, hand = 0, life = 0;
        t.TargetAnswer = _ => activated ? new ChooseTargetsCommand([lions.InstanceId, bearsCard.InstanceId]) : null;
        var marked = 0; // cleanup removes damage before the run ends
        t.Observe = _ => marked = Math.Max(marked, ((Creature)bearsCard).Damage);

        await t.RunAsync(UntilRalTransforms(t, ral, _ =>
        {
            if (activated) return null;
            activated = true;
            before = Loyalty((Permanent)ral);
            hand = t.Alice.Zones.Hand.GetCards().Count();
            life = t.Bob.LifeTotal;
            return Activate((Permanent)ral, -2);
        }));

        t.Problems.Should().BeEmpty();
        Loyalty((Permanent)ral).Should().Be(before - 2);
        lions.Zone.Should().Be(ZoneType.Graveyard, "1 damage kills a 2/1");
        bearsCard.Zone.Should().Be(ZoneType.Battlefield);
        marked.Should().Be(1);
        t.Bob.LifeTotal.Should().Be(life);
        t.Alice.Zones.Hand.GetCards().Count().Should().Be(hand + 1, "Delver is a blue permanent other than Ral");
    }

    [Fact]
    public async Task RalMinusTwo_OneTarget_NoOtherBluePermanent_DrawsNothing()
    {
        var t = RalTable();
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var activated = false;
        int hand = 0, life = 0;

        await t.RunAsync(UntilRalTransforms(t, ral, _ =>
        {
            if (activated) return null;
            activated = true;
            hand = t.Alice.Zones.Hand.GetCards().Count();
            life = t.Bob.LifeTotal;
            return Activate((Permanent)ral, -2);
        }));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(life - 2);
        t.Alice.Zones.Hand.GetCards().Count().Should().Be(hand);
    }

    /// <summary>CR 108.4 — "if you control a blue permanent" counts one
    /// Alice controls whoever owns it, and not one she owns but gave away.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RalMinusTwo_DrawsForABluePermanentYouControl_NotOneYouOwn(bool aliceStoleIt)
    {
        var t = RalTable(
            extraBoard: aliceStoleIt ? null : ["Delver of Secrets"],
            bob: aliceStoleIt ? new Seat(Battlefield: ["Delver of Secrets"]) : null);
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var delver = (Card)t.In(aliceStoleIt ? t.Bob : t.Alice, ZoneType.Battlefield, "Delver of Secrets");
        delver.ChangeController(aliceStoleIt ? t.Alice : t.Bob);
        var activated = false;
        int hand = 0;

        await t.RunAsync(UntilRalTransforms(t, ral, _ =>
        {
            if (activated) return null;
            activated = true;
            hand = t.Alice.Zones.Hand.GetCards().Count();
            return Activate((Permanent)ral, -2);
        }));

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        t.Alice.Zones.Hand.GetCards().Count().Should().Be(aliceStoleIt ? hand + 1 : hand);
    }

    [Fact]
    public async Task RalMinusEight_ExilesEight_AndTheInstantsAreCastWithoutPaying()
    {
        var t = RalTable(extraBoard: [Season, Season], library: Times(30, Bolt));
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        var activated = false;
        var freeCast = false;
        var offeredAfterTheTurn = false;
        var exiled = new List<ICard>();
        var script = UntilRalTransforms(t, ral, p =>
        {
            if (!activated)
            {
                activated = true;
                return Activate((Permanent)ral, -8);
            }
            if (freeCast) return null;
            exiled = t.Alice.Zones.Exile.GetCards().ToList();
            var option = p.LegalActions?.CastOptions?.FirstOrDefault(o => exiled.Any(c => c.InstanceId == o.CardInstanceId));
            if (option is null) return null;
            freeCast = true;
            option.ManaCost.Should().Be("{0}");
            return new CastSpellCommand(option.CardInstanceId, Array.Empty<Guid>(), null, null, option.Id);
        });

        await t.RunAsync(p =>
        {
            if (activated && freeCast && !t.AliceTurn)
                offeredAfterTheTurn |= p.LegalActions?.CastOptions?.Any(o => exiled.Any(c => c.InstanceId == o.CardInstanceId)) == true;
            return script(p);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        exiled.Should().HaveCount(8);
        freeCast.Should().BeTrue("an exiled instant is offered at no cost");
        exiled.Count(c => c.Zone == ZoneType.Graveyard).Should().Be(1);
        offeredAfterTheTurn.Should().BeFalse("the permission ends with the turn");
    }

    [Fact]
    public async Task Ral_AttackedDownToZeroLoyalty_GoesToTheGraveyardAsRalMonsoonMage()
    {
        var t = RalTable(bob: new Seat(Battlefield: Times(8, Bears)));
        var ral = (Card)t.In(t.Alice, ZoneType.Battlefield, Ral);
        foreach (var bear in t.Bob.Zones.Battlefield.GetCards())
            t.BobAttacks.Add((bear.InstanceId, () => ral.InstanceId));

        await t.RunAsync(UntilRalTransforms(t, ral, _ => null), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.BobHadATurn.Should().BeTrue();
        ral.Zone.Should().Be(ZoneType.Graveyard, "0 loyalty (CR 704.5i)");
        ral.Name.Should().Be(Ral);
    }

    // ── Tamiyo, Inquisitive Student ──────────────────────────────────────

    /// <summary>Alice's Tamiyo is on the battlefield; casting Concentrate
    /// draws her third card, then <paramref name="then"/> runs.</summary>
    private static (LiveTable T, Card Tamiyo, Func<Func<PromptDto, GameCommand?>, Func<PromptDto, GameCommand?>> Script)
        TamiyoTable(string[]? board = null, string[]? graveyard = null, Seat? bob = null)
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Concentrate"],
                Battlefield: [Tamiyo, .. Times(4, "Island"), .. board ?? []],
                Graveyard: graveyard),
            bob ?? new Seat());
        var tamiyo = (Card)t.In(t.Alice, ZoneType.Battlefield, Tamiyo);
        var concentrate = t.In(t.Alice, ZoneType.Hand, "Concentrate");
        var cast = false;
        return (t, tamiyo, then => p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(concentrate); }
            return Transformed(tamiyo) ? then(p) : null;
        });
    }

    [Fact]
    public async Task Tamiyo_Flies_AndInvestigatesWhenSheAttacks()
    {
        var t = LiveTable.Create(new Seat(Battlefield: [Tamiyo]), new Seat(Battlefield: [Bears]));
        var tamiyo = t.In(t.Alice, ZoneType.Battlefield, Tamiyo);
        var bear = t.In(t.Bob, ZoneType.Battlefield, Bears);
        t.Attack.Add(tamiyo.InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        var block = t.Prompts.Should().ContainSingle(p => p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))).Which;
        block.AttackerIds.Should().Contain(tamiyo.InstanceId);
        block.BlockOptions.Should().NotContain(option =>
            option.BlockerId == bear.InstanceId && option.AttackerIds.Contains(tamiyo.InstanceId));
        t.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Clue");
        Shown(t, tamiyo).Keywords.Should().Contain("Flying");
    }

    [Fact]
    public async Task Tamiyo_ThirdDrawInATurn_ExilesHerAndReturnsHerTransformed()
    {
        var (t, tamiyo, script) = TamiyoTable();
        var moves = new List<(ZoneType From, ZoneType To)>();
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, tamiyo)) moves.Add((e.FromZone, e.ToZone));
        });

        await t.RunAsync(script(_ => null));

        t.Problems.Should().BeEmpty();
        moves.Should().Equal((ZoneType.Battlefield, ZoneType.Exile), (ZoneType.Exile, ZoneType.Battlefield));
        Loyalty((Permanent)tamiyo).Should().Be(2);
        ((Permanent)tamiyo).Counters.Count(CounterType.Loyalty).Should().Be(2);
        Shown(t, tamiyo).Name.Should().Be("Tamiyo, Seasoned Scholar");
        ((Permanent)tamiyo).EffectiveAbilities.OfType<LoyaltyAbility>()
            .Select(a => a.LoyaltyChange).Should().BeEquivalentTo(new[] { 2, -3, -7 });
    }

    [Fact]
    public async Task Tamiyo_TwoDrawsInATurn_DoNotTransformHer()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Divination"], Battlefield: [Tamiyo, .. Times(3, "Island")]), new Seat());
        var tamiyo = (Card)t.In(t.Alice, ZoneType.Battlefield, Tamiyo);
        var divination = t.In(t.Alice, ZoneType.Hand, "Divination");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(divination)), maxTurns: 3);

        divination.Zone.Should().Be(ZoneType.Graveyard);
        Transformed(tamiyo).Should().BeFalse("two draws on one turn and one on a later turn are never three in a turn");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TamiyoPlusTwo_EachCreatureAttackingYouOrHer_GetsMinusOne_UntilYourNextTurn(bool attackHer)
    {
        var (t, tamiyo, script) = TamiyoTable(bob: new Seat(Battlefield: [Bears, Bears]));
        var bears = t.Bob.Zones.Battlefield.GetCards().Cast<Creature>().ToList();
        foreach (var bear in bears)
            t.BobAttacks.Add((bear.InstanceId, () => attackHer ? tamiyo.InstanceId : t.Alice.Id));
        var activated = false;
        var onBobsTurn = new List<int>();
        t.Observe = _ =>
        {
            if (activated && !t.AliceTurn && t.Facade.CurrentPhase == StepStateType.DeclareBlockers)
                onBobsTurn.AddRange(bears.Select(b => b.Power));
        };

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            return Activate((Permanent)tamiyo, 2);
        }), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        onBobsTurn.Should().NotBeEmpty().And.OnlyContain(p => p == 1, "each attacker gets -1/-0 of its own");
        if (attackHer) Loyalty((Permanent)tamiyo).Should().Be(4 - 2, "+2, then two 1-power attackers");
        else t.Alice.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task TamiyoPlusTwo_IsOverOnceYourNextTurnBegins()
    {
        var (t, tamiyo, script) = TamiyoTable(bob: new Seat(Battlefield: [Bears]));
        var bear = (Creature)t.In(t.Bob, ZoneType.Battlefield, Bears);
        var activated = false;
        var bobTurns = 0;
        t.Observe = _ =>
        {
            // Bob attacks only on his second turn, after Alice's next turn began.
            if (activated && t.AliceTurn && bobTurns == 0 && t.Facade.CurrentPhase == StepStateType.Draw)
            {
                bobTurns = 1;
                t.BobAttacks.Add((bear.InstanceId, () => t.Alice.Id));
            }
        };

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            return Activate((Permanent)tamiyo, 2);
        }), maxTurns: 4);

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(18, "the bear attacks with its full 2 power");
    }

    [Fact]
    public async Task TamiyoMinusThree_ReturnsABlueInstant_AndAddsNoMana()
    {
        var (t, tamiyo, script) = TamiyoTable(graveyard: ["Opt"], board: [Season]);
        var opt = t.In(t.Alice, ZoneType.Graveyard, "Opt");
        var activated = false;
        var mana = new List<int>();
        t.Observe = _ => { if (activated) mana.Add(t.Alice.ManaPool.Total); };

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            return Activate((Permanent)tamiyo, -3);
        }));

        t.Problems.Should().BeEmpty();
        opt.Zone.Should().Be(ZoneType.Hand);
        Loyalty((Permanent)tamiyo).Should().Be(1, "4 with Doubling Season, less 3");
        mana.Should().OnlyContain(m => m == 0);
    }

    [Fact]
    public async Task TamiyoMinusThree_ReturnsAGreenInstant_AndAddsOneManaOfAnyColor()
    {
        var (t, tamiyo, script) = TamiyoTable(graveyard: ["Giant Growth"], board: [Season]);
        var growth = t.In(t.Alice, ZoneType.Graveyard, "Giant Growth");
        var activated = false;
        var red = new List<int>();
        t.ChoiceAnswer = p =>
        {
            var pick = p.ChoiceOptions?.FirstOrDefault(o => o.Label.Contains("Red"));
            return pick is null ? null : new ChoiceCommand(p.ChoiceView!.Kind, [pick.Id]);
        };
        t.Observe = _ => { if (activated) red.Add(t.Alice.ManaPool.Red); };

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            return Activate((Permanent)tamiyo, -3);
        }));

        t.Problems.Should().BeEmpty();
        growth.Zone.Should().Be(ZoneType.Hand);
        red.Should().Contain(1, "one mana in the pool after it resolves");
    }

    [Fact]
    public async Task TamiyoMinusSeven_DrawsHalfTheLibrary_AndRemovesTheMaximumHandSize()
    {
        var (t, tamiyo, script) = TamiyoTable(board: [Season, Season]);
        var activated = false;
        int library = 0, hand = 0;

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            library = t.Alice.Zones.Library.GetCards().Count();
            hand = t.Alice.Zones.Hand.GetCards().Count();
            return Activate((Permanent)tamiyo, -7);
        }), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        t.BobHadATurn.Should().BeTrue();
        t.Alice.Zones.Hand.GetCards().Count().Should().Be(hand + (library + 1) / 2,
            "nothing is discarded at cleanup");
        t.Alice.Zones.Hand.GetCards().Count().Should().BeGreaterThan(7);
        t.Alice.Emblems.Should().ContainSingle();
        Loyalty((Permanent)tamiyo).Should().Be(1, "8 with two Doubling Seasons, less 7");
    }

    [Fact]
    public async Task Tamiyo_ALoyaltyAbilityPerTurn_AndNoneWhileSheIsACreature()
    {
        var (t, tamiyo, script) = TamiyoTable();
        ((Permanent)tamiyo).EffectiveAbilities.OfType<LoyaltyAbility>().Should().BeEmpty("front face up");
        var offered = new List<int[]>(); // loyalty costs the prompt offers the client
        var activated = false;

        await t.RunAsync(script(p =>
        {
            var walker = (Permanent)tamiyo;
            var ids = (p.LegalActions?.ActivatableAbilities ?? []).Select(a => a.AbilityId).ToHashSet();
            offered.Add(walker.EffectiveAbilities.OfType<LoyaltyAbility>()
                .Where(a => ids.Contains(a.Id)).Select(a => a.LoyaltyChange).ToArray());
            if (!activated) { activated = true; return Activate(walker, 2); }
            return null;
        }));

        t.Problems.Should().BeEmpty();
        offered[0].Should().Equal([2], "loyalty 2 pays only the +2 (CR 606.6)");
        offered.Skip(1).Should().NotBeEmpty().And.OnlyContain(o => o.Length == 0, "once per turn (CR 606.3)");
    }

    [Fact]
    public async Task Tamiyo_BoltedAsAPlaneswalker_GoesToTheGraveyardAsTheStudent()
    {
        var (t, tamiyo, script) = TamiyoTable(bob: new Seat(Hand: [Bolt], Battlefield: ["Mountain"]));
        var bolt = t.In(t.Bob, ZoneType.Hand, Bolt);
        var cast = false;
        t.PreferTargets.Add(tamiyo.InstanceId);

        await t.RunAsync(script(_ => null), _ =>
        {
            if (cast || !Transformed(tamiyo)) return null;
            cast = true;
            return LiveTable.Cast(bolt);
        });

        t.Problems.Should().BeEmpty();
        tamiyo.Zone.Should().Be(ZoneType.Graveyard);
        tamiyo.Name.Should().Be(Tamiyo);
    }

    // ── Ajani, Nacatl Pariah ─────────────────────────────────────────────

    /// <summary>Alice casts Ajani (a Cat Warrior follows), Bolts the token,
    /// and Ajani returns transformed; then <paramref name="then"/> runs.</summary>
    private static (LiveTable T, Card Ajani, Func<Func<PromptDto, GameCommand?>, Func<PromptDto, GameCommand?>> Script)
        AjaniTable(string[]? board = null, Seat? bob = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt], Battlefield: ["Plains", "Plains", "Mountain", .. board ?? []]),
            bob ?? new Seat());
        var ajani = (Card)t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolt = t.In(t.Alice, ZoneType.Hand, Bolt);
        t.TargetAnswer = _ =>
        {
            var cat = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Cat Warrior");
            return bolt.Zone == ZoneType.Stack && cat != null ? new ChooseTargetsCommand([cat.InstanceId]) : null;
        };
        int step = 0;
        return (t, ajani, then => p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step++; return LiveTable.Cast(ajani); }
            if (step == 1) { step++; return LiveTable.Cast(bolt); }
            if (!Transformed(ajani)) return null;
            t.TargetAnswer = null;
            return then(p);
        });
    }

    [Fact]
    public async Task Ajani_EntersWithACatWarrior_AndReturnsTransformedWhenItDies()
    {
        var (t, ajani, script) = AjaniTable();
        var seen = new List<(string Name, int Power, int Toughness, string Colors)>();
        t.Observe = _ => seen.AddRange(t.Alice.Zones.Battlefield.GetCards().OfType<Creature>()
            .Where(c => c.Name == "Cat Warrior")
            .Select(c => (c.Name, c.Power, c.Toughness, string.Join(",", c.GetEffectiveColors()))));

        await t.RunAsync(script(_ => null));

        t.Problems.Should().BeEmpty();
        seen.Should().Contain(("Cat Warrior", 2, 1, "White"));
        Transformed(ajani).Should().BeTrue();
        Loyalty((Permanent)ajani).Should().Be(3);
        Shown(t, ajani).Name.Should().Be("Ajani, Nacatl Avenger");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Cat Warrior",
            "returning transformed is not the front face's enters ability");
        ((Permanent)ajani).EffectiveAbilities.OfType<LoyaltyAbility>()
            .Select(a => a.LoyaltyChange).Should().BeEquivalentTo(new[] { 2, 0, -4 });
    }

    [Fact]
    public async Task Ajani_TwoCatsDyingAtOnce_AsksOnce()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, "Forked Bolt"], Battlefield: ["Plains", "Plains", "Mountain", "Mountain", Season]),
            new Seat());
        var ajani = (Card)t.In(t.Alice, ZoneType.Hand, Ajani);
        var forked = t.In(t.Alice, ZoneType.Hand, "Forked Bolt");
        t.YesNoAnswer = false;
        t.TargetAnswer = _ => new ChooseTargetsCommand(t.Alice.Zones.Battlefield.GetCards()
            .Where(c => c.Name == "Cat Warrior").Select(c => c.InstanceId).ToList());

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ajani), () => LiveTable.Cast(forked)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Cat Warrior");
        t.Prompts.Count(p => p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand))
            || p.ChoiceView?.Kind == "YesNo").Should().Be(1, "CR 603.2c: one or more Cats");
        Transformed(ajani).Should().BeFalse("declined");
    }

    [Fact]
    public async Task AjaniPlusTwo_PutsACounterOnEachCat()
    {
        var (t, ajani, script) = AjaniTable(board: ["Savannah Lions", Bears]);
        var lions = Perm(t, t.Alice, ZoneType.Battlefield, "Savannah Lions");
        var bears = Perm(t, t.Alice, ZoneType.Battlefield, Bears);
        var activated = false;

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            return Activate((Permanent)ajani, 2);
        }));

        t.Problems.Should().BeEmpty();
        lions.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "Savannah Lions is a Cat");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        Loyalty((Permanent)ajani).Should().Be(5);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Goblin Guide")]
    public async Task AjaniZero_MakesACatWarrior_AndWithAnotherRedPermanentDealsDamage(string? red)
    {
        var (t, ajani, script) = AjaniTable(board: red is null ? [] : [red]);
        var activated = false;
        var life = 0;

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            life = t.Bob.LifeTotal;
            return Activate((Permanent)ajani, 0);
        }));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Cat Warrior");
        var creatures = red is null ? 0 : 2; // Goblin Guide and the token
        t.Bob.LifeTotal.Should().Be(life - creatures);
        Loyalty((Permanent)ajani).Should().Be(3);
    }

    [Fact]
    public async Task AjaniMinusFour_TheOpponentKeepsOneOfEachTypeAndSacrificesTheRest()
    {
        string[] theirs = [Bears, "Savannah Lions", "Mind Stone", "Ornithopter", "Blood Moon", "Mountain"];
        var (t, ajani, script) = AjaniTable(board: [Season], bob: new Seat(Battlefield: theirs));
        var activated = false;

        await t.RunAsync(script(_ =>
        {
            if (activated) return null;
            activated = true;
            return Activate((Permanent)ajani, -4);
        }));

        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        var left = t.Bob.Zones.Battlefield.GetCards().ToList();
        left.Should().Contain(c => c.Name == "Mountain").And.Contain(c => c.Name == "Blood Moon");
        left.Count(c => c.Name is Bears or "Savannah Lions" or "Ornithopter").Should().BeInRange(1, 2,
            "one creature, and Ornithopter may be the artifact kept");
        left.Count(c => c.Name is "Mind Stone" or "Ornithopter").Should().BeInRange(1, 2);
        left.Count.Should().BeLessThan(theirs.Length);
        Loyalty((Permanent)ajani).Should().Be(2, "6 with Doubling Season, less 4");
    }
}
