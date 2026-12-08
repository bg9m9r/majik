using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4942 — the keyword lines printed beside a predefined token line a family
/// proves (<see cref="PredefinedTokenLinesInAGameTests"/>), on creatures that
/// are fully proved once these are. Each keyword is played in combat or at
/// its timing through the facade.
/// </summary>
public sealed class KeywordLinesBesidePredefinedTokensInAGameTests
{
    /// <summary>CR 702.9b — it can be blocked only by a creature with flying
    /// or reach.</summary>
    [Theory]
    [Validates("Charmed Clothier", 1)]
    [Validates("Cold Case Cracker", 1)]
    [Validates("Koilos Roc", 2)]
    [Validates("Rapacious Dragon", 1)]
    [Validates("Waterwind Scout", 1)]
    [InlineData("Charmed Clothier")]
    [InlineData("Cold Case Cracker")]
    [InlineData("Koilos Roc")]
    [InlineData("Rapacious Dragon")]
    [InlineData("Waterwind Scout")]
    public async Task Flying_ItIsBlockedOnlyByFlyingOrReach(string card) =>
        await PredefinedTokenCardsInAGameTests.CanBeBlockedOnlyByFliersAndReach(card);

    /// <summary>CR 702.17b — it can block a creature with flying.</summary>
    [Theory]
    [Validates("Long-Bodied Grey Dog", 2)]
    [InlineData("Long-Bodied Grey Dog")]
    public async Task Reach_ItBlocksACreatureWithFlying(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Wind Drake"]), new Seat(Battlefield: [card, "Grizzly Bears"]));
        var drake = t.In(t.Alice, ZoneType.Battlefield, "Wind Drake");
        var blocker = t.In(t.Bob, ZoneType.Battlefield, card).InstanceId;
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        t.Attack.Add(drake.InstanceId);
        t.Blocks.Add((blocker, drake.InstanceId));
        List<Guid> offered = [];
        t.Observe = p =>
        {
            if (p.BlockOptions is { } options)
                offered = options.Where(o => o.AttackerIds.Contains(drake.InstanceId)).Select(o => o.BlockerId).ToList();
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        offered.Should().Equal([blocker], "reach blocks a creature with flying; the Bears cannot");
        offered.Should().NotContain(bears);
        t.Bob.LifeTotal.Should().Be(20, "the Drake is blocked");
    }

    /// <summary>CR 702.3b — it can't attack.</summary>
    [Theory]
    [Validates("Gleaming Barrier", 1)]
    [InlineData("Gleaming Barrier")]
    public async Task Defender_ItCannotAttack(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card, "Grizzly Bears"]), new Seat());
        var wall = t.In(t.Alice, ZoneType.Battlefield, card).InstanceId;
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        t.Attack.Add(bears);
        IReadOnlyList<Guid>? eligible = null;
        t.Observe = p =>
        {
            if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)) && p.PlayerId == t.Alice.Id)
                eligible = p.EligibleAttackerIds;
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        eligible.Should().NotBeNull().And.Contain(bears).And.NotContain(wall);
        t.Bob.LifeTotal.Should().Be(18, "the Bears attack alone");
    }

    /// <summary>CR 702.2b, 704.5h — any amount of its damage destroys the
    /// creature it is dealt to.</summary>
    [Theory]
    [Validates("Jewel-Eyed Cobra", 1)]
    [Validates("Scream Puff", 1)]
    [InlineData("Jewel-Eyed Cobra")]
    [InlineData("Scream Puff")]
    public async Task Deathtouch_ItsDamageDestroysABiggerCreature(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card]), new Seat(Battlefield: ["Colossal Dreadmaw"]));
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var dreadmaw = t.In(t.Bob, ZoneType.Battlefield, "Colossal Dreadmaw");
        attacker.GetPower().Should().BeLessThan(6, "less than the Dreadmaw's toughness");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((dreadmaw.InstanceId, attacker.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        dreadmaw.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>CR 702.111b — one creature can't block it alone: the block is
    /// refused and it connects.</summary>
    [Theory]
    [Validates("Falkenrath Celebrants", 1)]
    [InlineData("Falkenrath Celebrants")]
    public async Task Menace_OneCreatureCannotBlockIt(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card]), new Seat(Battlefield: ["Hill Giant"]));
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId;
        t.Attack.Add(attacker.InstanceId);
        PromptDto? prompt = null;
        string? refusal = null;
        t.Observe = p =>
        {
            if (prompt is not null || !p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) return;
            prompt = p;
            try
            {
                t.Facade.SubmitAsync(new DeclareBlockersCommand([new BlockerDeclarationDto(giant, attacker.InstanceId)])
                    { PlayerId = p.PlayerId }).GetAwaiter().GetResult();
            }
            catch (Exception ex) { refusal = ex.GetBaseException().Message; }
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        refusal.Should().Contain("Illegal block").And.Contain("2 or more creatures");
        prompt!.AttackerBlockRules.Should().ContainSingle(r => r.MinBlockers == 2);
        t.Bob.LifeTotal.Should().Be(20 - attacker.GetPower());
    }

    /// <summary>CR 702.111b — two creatures can block it.</summary>
    [Theory]
    [Validates("Falkenrath Celebrants", 1)]
    [InlineData("Falkenrath Celebrants")]
    public async Task Menace_TwoCreaturesCanBlockIt(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card]), new Seat(Battlefield: ["Hill Giant", "Runeclaw Bear"]));
        var attacker = t.In(t.Alice, ZoneType.Battlefield, card).InstanceId;
        t.Attack.Add(attacker);
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Hill Giant").InstanceId, attacker));
        t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Runeclaw Bear").InstanceId, attacker));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20, "it is blocked");
    }

    /// <summary>CR 702.19b — blocked, it assigns lethal damage to the blocker
    /// and the rest to the player. With double strike the blocker is dead
    /// before the second combat damage step, and all of that damage is the
    /// player's (CR 702.19e).</summary>
    [Theory]
    [Validates("Belligerent Guest", 1)]
    [Validates("Crimson Caravaneer", 1)]
    [Validates("Eager Trufflesnout", 1)]
    [Validates("Fierce Witchstalker", 1)]
    [Validates("Flamekin Gildweaver", 1)]
    [Validates("Jewel Thief", 1)]
    [InlineData("Belligerent Guest")]
    [InlineData("Crimson Caravaneer", 2)]
    [InlineData("Eager Trufflesnout")]
    [InlineData("Fierce Witchstalker")]
    [InlineData("Flamekin Gildweaver")]
    [InlineData("Jewel Thief")]
    public async Task Trample_ItsExcessDamageIsDealtToThePlayer(string card, int strikes = 1)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card]), new Seat(Battlefield: ["Memnite"]));
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        (strikes * attacker.GetPower()).Should().BeGreaterThan(1);
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((memnite.InstanceId, attacker.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        memnite.Zone.Should().Be(ZoneType.Graveyard, "1 damage is lethal to the 1/1");
        t.Bob.LifeTotal.Should().Be(20 - (strikes * attacker.GetPower() - 1), "the rest tramples over");
    }

    /// <summary>CR 702.4b — it deals combat damage in the first combat
    /// damage step and again in the second.</summary>
    [Theory]
    [Validates("Crimson Caravaneer", 1)]
    [InlineData("Crimson Caravaneer")]
    public async Task DoubleStrike_ItDealsCombatDamageTwice(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card, "Grizzly Bears"]), new Seat());
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        t.Attack.Add(attacker.InstanceId);
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20 - 2 * attacker.GetPower() - 2,
            "its damage twice; the control, Grizzly Bears, deals its 2 once");
    }

    /// <summary>CR 702.108a — whenever its controller casts a noncreature
    /// spell it gets +1/+1 until end of turn; a creature spell does not
    /// count.</summary>
    [Theory]
    [Validates("Meticulous Artisan", 1)]
    [InlineData("Meticulous Artisan")]
    public async Task Prowess_ANoncreatureSpellGivesItPlusOnePlusOneUntilEndOfTurn(string card)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock", "Memnite"], Battlefield: [card, "Mountain"]), new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var printed = (creature.GetPower(), creature.GetToughness());
        (int, int)? afterMemnite = null, afterShock = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Memnite")),
            () =>
            {
                afterMemnite = (creature.GetPower(), creature.GetToughness());
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"));
            },
            () =>
            {
                afterShock = (creature.GetPower(), creature.GetToughness());
                return null;
            }));

        t.Problems.Should().BeEmpty();
        afterMemnite.Should().Be(printed);
        afterShock.Should().Be((printed.Item1 + 1, printed.Item2 + 1));
        (creature.GetPower(), creature.GetToughness()).Should().Be(printed, "the turn has ended");
    }

    /// <summary>CR 702.15b — damage it deals also causes its controller to
    /// gain that much life; the Grizzly Bears beside it gain her none.</summary>
    [Theory]
    [Validates("Cursed Courtier", 1)]
    [InlineData("Cursed Courtier")]
    public async Task Lifelink_ItsDamageGainsItsControllerThatMuchLife(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card, "Grizzly Bears"]), new Seat());
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        t.Attack.Add(attacker.InstanceId);
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20 - attacker.GetPower() - 2);
        t.Alice.LifeTotal.Should().Be(20 + attacker.GetPower());
    }

    /// <summary>CR 702.20b — attacking doesn't cause it to tap.</summary>
    [Theory]
    [Validates("Jewel Thief", 1)]
    [InlineData("Jewel Thief")]
    public async Task Vigilance_AttackingDoesNotTapIt(string card)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [card, "Grizzly Bears"]), new Seat());
        var attacker = (Creature)t.In(t.Alice, ZoneType.Battlefield, card);
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.Attack.Add(attacker.InstanceId);
        t.Attack.Add(bears.InstanceId);
        bool? tapped = null, bearsTapped = null;

        await t.RunAsync(t.InStep(StepStateType.DeclareBlockers, () =>
        {
            tapped = attacker.IsTapped;
            bearsTapped = bears.IsTapped;
            return null;
        }));

        t.Problems.Should().BeEmpty();
        tapped.Should().BeFalse();
        bearsTapped.Should().BeTrue("the control: a creature without vigilance taps to attack (CR 508.1f)");
        t.Bob.LifeTotal.Should().Be(20 - attacker.GetPower() - 2);
    }

    /// <summary>CR 702.8a — it is cast when an instant could be: in its
    /// controller's upkeep, where a creature without flash is not offered.</summary>
    [Theory]
    [Validates("Koilos Roc", 1)]
    [Validates("Long-Bodied Grey Dog", 1)]
    [InlineData("Koilos Roc")]
    [InlineData("Long-Bodied Grey Dog")]
    public async Task Flash_ItIsCastInTheUpkeep(string card)
    {
        var lands = PredefinedTokenLinesInAGameTests.PayingLands(new EmbeddedCardRepository().GetByName(card)!.ManaCost);
        var t = LiveTable.Create(new Seat(Hand: [card, "Memnite"], Battlefield: lands), new Seat());
        var cast = t.In(t.Alice, ZoneType.Hand, card);
        var memnite = t.In(t.Alice, ZoneType.Hand, "Memnite");
        StepStateType? castIn = null;
        bool? memniteOffered = null;
        t.Facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Card, cast)) castIn = t.Facade.CurrentPhase;
        });

        await t.RunAsync(t.InStep(StepStateType.Upkeep, () =>
        {
            memniteOffered = t.Prompts[^1].LegalActions?.CastableCardIds?.Contains(memnite.InstanceId) == true;
            return LiveTable.Cast(cast);
        }));

        t.Problems.Should().BeEmpty();
        castIn.Should().Be(StepStateType.Upkeep);
        memniteOffered.Should().BeFalse("the control: a creature without flash is cast only in a main phase (CR 302.1)");
        cast.Zone.Should().Be(ZoneType.Battlefield);
    }
}
