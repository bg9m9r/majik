using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5516 — entry questions that other things interrupt, in real four-seat games: what one
/// cost moves returns together (CR 601.2h, 610.3), a pass of state-based actions sees what
/// just returned (CR 704.3), a departure during a question changes the board the others are
/// asked about (CR 800.4a), a later chooser knows the earlier public answers (CR 101.4b), and
/// an activation that cannot be paid for is taken back whole (CR 732.1).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EntryQuestionsAndReversalsInAGameTests
{
    private static string[] Plains(int count) => Enumerable.Repeat("Plains", count).ToArray();

    private static void Animate(LiveTable table, Permanent permanent)
    {
        var effects = table.Facade.Game.Services.Effects;
        effects.Register(TypeEffects.AddType(permanent, CardType.Creature));
        effects.Register(PtEffects.AnimatedBasePt(permanent, 1, 1, untilEndOfTurn: false));
    }

    // CR 610.3 — as Banishing Light's own ability leaves it.
    private static void Hold(LiveTable table, ICard light, ICard card)
    {
        table.Facade.Zones.MoveCard(card, card.Zone, ZoneType.Exile);
        (((Permanent)light).LiveState.ReturnsOnDeparture ??= [])
            .Add(new(card, card.Owner!, ZoneType.Battlefield, TrackedObject.Of(card)));
    }

    /// <summary>Alice's two Banishing Lights hold a Metamorph of Carol and one of Dan; a Day of
    /// Judgment destroys both. Returns the two Metamorphs.</summary>
    private static (LiveTable Table, Permanent Carol, Permanent Dan) TwoReturningMetamorphs(string[] bob)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Day of Judgment"], Battlefield: [.. Plains(4), "Banishing Light", "Banishing Light"]),
            new Seat(Battlefield: bob),
            new Seat(Battlefield: ["Phyrexian Metamorph", "Darksteel Myr"]),
            new Seat(Battlefield: ["Phyrexian Metamorph"]));
        var carols = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Phyrexian Metamorph");
        var dans = (Permanent)table.In(table.Facade.Seats[3], ZoneType.Battlefield, "Phyrexian Metamorph");
        // The position starts after each entered as a copy.
        KeepAlive(table, carols);
        KeepAlive(table, dans);
        return (table, carols, dans);
    }

    // A creature with printed 0/0 that has entered as something larger.
    private static void KeepAlive(LiveTable table, Permanent permanent)
    {
        var effects = table.Facade.Game.Services.Effects;
        effects.Register(PtEffects.AnimatedBasePt(permanent, 1, 1, untilEndOfTurn: false));
    }

    private static Func<PromptDto, GameCommand?> SweepTheLights(LiveTable table, params ICard[] held)
    {
        var sweep = table.In(table.Alice, ZoneType.Hand, "Day of Judgment");
        return table.InMain(() =>
        {
            var lights = table.Alice.Zones.Battlefield.CardsView.Where(c => c.Name == "Banishing Light").ToArray();
            for (var i = 0; i < lights.Length; i++)
            {
                Hold(table, lights[i], held[i]);
                Animate(table, (Permanent)lights[i]);
            }
            return LiveTable.Cast(sweep);
        });
    }

    private static ChoiceCommand Copy(PromptDto prompt, ICard original) =>
        new(prompt.ChoiceView!.Kind, [prompt.ChoiceOptions!.Single(option => option.Id == original.InstanceId).Id]);

    /// <summary>CR 601.2h, 610.3, 704.3 — ten permanents sacrificed for one cost leave as one
    /// event, so what they held returns as one event: Carol and Dan are both asked first.</summary>
    [Fact]
    public async Task WhatOneSacrificeCostReleases_ReturnsTogether()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Bolas's Citadel", "Banishing Light", "Banishing Light", .. Enumerable.Repeat("Ornithopter", 8)]),
            new Seat(),
            new Seat(Battlefield: ["Plague Engineer"]),
            new Seat(Battlefield: ["Plague Engineer"]));
        var citadel = table.In(table.Alice, ZoneType.Battlefield, "Bolas's Citadel");
        var carols = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        var dans = table.In(table.Facade.Seats[3], ZoneType.Battlefield, "Plague Engineer");
        var lights = table.Alice.Zones.Battlefield.CardsView.Where(c => c.Name == "Banishing Light").ToArray();
        table.PreferTargets.AddRange(table.Alice.Zones.Battlefield.CardsView.Where(c => c != citadel).Select(c => c.InstanceId));
        table.ChoiceTake = 10;
        var trace = new List<string>();
        var returns = new List<CardMovedEvent>();
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceOptions?.FirstOrDefault(o => o.Label == "Elf") is not { } elf) return null;
            trace.Add($"ask {(prompt.PlayerId == table.Carol.Id ? "Carol" : "Dan")}");
            return new ChoiceCommand(prompt.ChoiceView!.Kind, [elf.Id]);
        };
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.ToZone != ZoneType.Battlefield || move.Card != carols && move.Card != dans) return;
            trace.Add("return");
            returns.Add(move);
        });

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0 || lights[0].Zone != ZoneType.Battlefield) return null;
            Hold(table, lights[0], carols);
            Hold(table, lights[1], dans);
            return new ActivateAbilityCommand(citadel.InstanceId, prompt.LegalActions!.ActivatableAbilities
                .Single(ability => ability.PermanentInstanceId == citadel.InstanceId).AbilityId);
        });

        table.Problems.Should().BeEmpty();
        table.Bob.LifeTotal.Should().Be(10, "the cost was paid");
        trace.Should().Equal("ask Carol", "ask Dan", "return", "return");
        returns[0].Simultaneous.Should().NotBeNull();
        returns[1].Simultaneous.Should().BeSameAs(returns[0].Simultaneous);
    }

    /// <summary>CR 704.3, 510.4 — first-strike damage destroys the Light and a 0/0 returns: the
    /// next pass sees it, so it is in the graveyard before the other attacker deals damage.</summary>
    [Fact]
    public async Task AZeroToughnessCreatureReturnedInCombat_DiesInTheNextPass()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Banishing Light", "Grizzly Bears"]),
            new Seat(Battlefield: ["Youthful Knight"]),
            new Seat(Graveyard: ["Walking Ballista"]),
            new Seat());
        var light = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Banishing Light");
        var ballista = table.In(table.Carol, ZoneType.Graveyard, "Walking Ballista");
        var moves = new List<ZoneType>();
        bool? seenAlive = null;
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.Card == ballista) moves.Add(move.ToZone);
        });
        var bears = table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        table.Facade.EventBus.Subscribe<LifeChangedEvent>(_ => seenAlive = ballista.Zone == ZoneType.Battlefield);
        var blocker = table.In(table.Bob, ZoneType.Battlefield, "Youthful Knight");
        table.Attack.AddRange([light.InstanceId, bears.InstanceId]);
        table.Blocks.Add((blocker.InstanceId, light.InstanceId));

        await table.RunAsync(table.InMain(() =>
        {
            Animate(table, light);
            Hold(table, light, ballista);
            moves.Clear();
            return null;
        }));

        table.Problems.Should().BeEmpty();
        moves.Should().Equal(ZoneType.Battlefield, ZoneType.Graveyard);
        seenAlive.Should().BeFalse("the returned 0/0 died before the regular damage");
    }

    /// <summary>CR 800.4a — Bob leaves while Dan is asked. Carol chose to copy Bob's Darksteel
    /// Colossus, which left with them: she is asked again. An answer that still stands is kept.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APlayerWhoLeavesDuringAQuestion_TakesOnlyTheirOwnThingsOutOfTheAnswers(bool carolCopiesBobs)
    {
        var (table, carols, dans) = TwoReturningMetamorphs(["Darksteel Colossus"]);
        var colossus = table.In(table.Bob, ZoneType.Battlefield, "Darksteel Colossus");
        var myr = table.In(table.Carol, ZoneType.Battlefield, "Darksteel Myr");
        var asked = new List<string>();
        Task? concession = null;
        table.CancelPrompt = prompt =>
        {
            if (concession is not null || prompt.PlayerId != table.Facade.Seats[3].Id
                || prompt.Label?.Contains("enter as a copy") != true) return false;
            asked.Add("Dan");
            concession = table.Facade.ConcedeAsync(table.Bob.Id);
            return true;
        };
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.Label?.Contains("enter as a copy") != true) return null;
            asked.Add(prompt.PlayerId == table.Carol.Id ? "Carol" : "Dan");
            var choice = carolCopiesBobs && prompt.PlayerId == table.Carol.Id && concession is null ? colossus : myr;
            return Copy(prompt, choice);
        };

        await table.RunAsync(SweepTheLights(table, carols, dans));

        concession.Should().NotBeNull();
        await concession!.WaitAsync(HangGuard.Bound);
        table.Problems.Should().BeEmpty();
        asked.Should().Equal(carolCopiesBobs ? ["Carol", "Dan", "Carol", "Dan"] : new[] { "Carol", "Dan", "Dan" });
        carols.Zone.Should().Be(ZoneType.Battlefield);
        CardNames.Of(carols).Should().Equal("Darksteel Myr");
        CardNames.Of(dans).Should().Equal("Darksteel Myr");
    }

    /// <summary>A seat that closes while it is asked answers as its question does by itself:
    /// the creature type question has a first legal answer, the copy question may be declined.</summary>
    [Theory]
    [InlineData("Plague Engineer")]
    [InlineData("Phyrexian Metamorph")]
    public async Task ASeatThatClosesDuringItsEntryQuestion_GivesALegalAnswer(string held)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Disenchant"], Battlefield: [.. Plains(2), "Banishing Light"]),
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Battlefield: [held]),
            new Seat());
        var light = table.In(table.Alice, ZoneType.Battlefield, "Banishing Light");
        var creature = (Permanent)table.In(table.Carol, ZoneType.Battlefield, held);
        KeepAlive(table, creature);
        var disenchant = table.In(table.Alice, ZoneType.Hand, "Disenchant");
        table.PreferTargets.Add(light.InstanceId);
        var closed = 0;
        var returned = 0;
        table.CancelPrompt = prompt =>
        {
            if (prompt.PlayerId != table.Carol.Id || creature.Zone != ZoneType.Exile) return false;
            closed++;
            table.Facade.RemoteAgentOf(table.Carol.Id).Close();
            return true;
        };
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.Card == creature && move.ToZone == ZoneType.Battlefield) returned++;
        });
        using var diagnostics = Majik.Core.Game.EngineDiagnostics.Collect();

        await table.RunAsync(table.InMain(() =>
        {
            Hold(table, light, creature);
            return LiveTable.Cast(disenchant);
        }));

        table.Problems.Should().BeEmpty();
        closed.Should().Be(1);
        returned.Should().Be(1);
        diagnostics.Faults.Should().BeEmpty();
    }

    /// <summary>CR 101.4b — Carol pays 2 life for her Hallowed Fountain in the open: Dan's
    /// question says so. Her refusal is public as well.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALaterChooser_IsToldThatLifeIsPaid(bool pays)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Day of Judgment"], Battlefield: [.. Plains(4), "Banishing Light", "Banishing Light"]),
            new Seat(Battlefield: ["Darksteel Myr"]),
            new Seat(Battlefield: ["Hallowed Fountain"]),
            new Seat(Battlefield: ["Phyrexian Metamorph"]));
        var fountain = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Hallowed Fountain");
        var metamorph = table.In(table.Facade.Seats[3], ZoneType.Battlefield, "Phyrexian Metamorph");
        KeepAlive(table, (Permanent)metamorph);
        table.YesNoAnswer = pays;
        string? dansPrompt = null;
        var lifeWhenDanIsAsked = 0;
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.Label?.Contains("enter as a copy") != true) return null;
            dansPrompt = prompt.Label;
            lifeWhenDanIsAsked = table.Carol.LifeTotal;
            return Copy(prompt, table.In(table.Bob, ZoneType.Battlefield, "Darksteel Myr"));
        };

        await table.RunAsync(SweepTheLights(table, fountain, metamorph));

        table.Problems.Should().BeEmpty();
        dansPrompt.Should().Contain("Earlier choices").And.Contain($"chose {(pays ? "yes" : "no")}").And.Contain("life");
        lifeWhenDanIsAsked.Should().Be(20, "nothing is paid before every choice is made");
        table.Carol.LifeTotal.Should().Be(pays ? 18 : 20);
        fountain.IsTapped.Should().Be(!pays);
    }

    /// <summary>CR 601.2h, 602.2b, 732.1 — the sacrifice is paid, the held creature returns,
    /// and the Light can no longer be tapped: nothing of the activation stays, and the Light is
    /// the same object, so it still holds the creature (CR 400.7, 610.3).</summary>
    [Fact]
    public async Task AnActivationWhoseSecondCostFails_IsTakenBackWithWhatReturned()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Disenchant"], Battlefield: [.. Plains(2), "Banishing Light", "Grizzly Bears", "Swiftfoot Boots"]),
            new Seat(Battlefield: ["Soul Warden"]),
            new Seat(Battlefield: ["Plague Engineer"]),
            new Seat());
        var light = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Banishing Light");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var boots = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Swiftfoot Boots");
        var engineer = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        var disenchant = table.In(table.Alice, ZoneType.Hand, "Disenchant");
        table.PreferTargets.Add(light.InstanceId);
        var resolved = false;
        var ability = new ActivatedAbility(bears, table.Alice,
            costs: [AdditionalCost.PayLife(3), AdditionalCost.Sacrifice(light), AdditionalCost.Tap(light)],
            effects: [new Majik.Core.Abilities.Effect("probe", () => resolved = true)]);
        bears.AddAbility(ability);
        var asked = 0;
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceOptions?.FirstOrDefault(o => o.Label == "Elf") is not { } elf) return null;
            asked++;
            return new ChoiceCommand(prompt.ChoiceView!.Kind, [elf.Id]);
        };

        ObjectRef? before = null, held = null;
        string[] board = [];
        var step = 0;
        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            switch (step++)
            {
                case 0:
                    Hold(table, light, engineer);
                    Animate(table, light);
                    light.Counters.Add(CounterType.PlusOnePlusOne, 2);
                    boots.AttachTo(light);
                    before = light.Ref;
                    held = ((Card)engineer).Ref;
                    board = table.Alice.Zones.Battlefield.CardsView.Select(c => c.Name).ToArray();
                    return new ActivateAbilityCommand(bears.InstanceId, ability.Id);
                case 1:
                    asked.Should().Be(1, "the creature did return before the cost failed");
                    resolved.Should().BeFalse();
                    light.Zone.Should().Be(ZoneType.Battlefield);
                    light.Ref.Should().Be(before);
                    light.IsTapped.Should().BeFalse();
                    light.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
                    light.GetEffectivePower().Should().Be(3);
                    boots.AttachedTo.Should().BeSameAs(light);
                    table.Alice.Zones.Battlefield.CardsView.Select(c => c.Name).Should().Equal(board);
                    table.Alice.Zones.Graveyard.CardsView.Should().BeEmpty();
                    table.Alice.LifeTotal.Should().Be(20);
                    engineer.Zone.Should().Be(ZoneType.Exile);
                    ((Card)engineer).Ref.Should().Be(held);
                    table.Carol.Zones.Battlefield.CardsView.Should().BeEmpty();
                    table.Bob.LifeTotal.Should().Be(20, "nothing that was taken back triggers Soul Warden");
                    return LiveTable.Cast(disenchant);
                default:
                    return null;
            }
        });

        table.Problems.Should().BeEmpty();
        step.Should().BeGreaterThan(1);
        light.Zone.Should().Be(ZoneType.Graveyard);
        engineer.Zone.Should().Be(ZoneType.Battlefield);
        asked.Should().Be(2, "the Light still held the creature, which now returns for good");
        table.Bob.LifeTotal.Should().Be(21, "Soul Warden triggers once, for the return that happened");
    }

    /// <summary>CR 732.1, 800.4a — Dan leaves while Carol is asked in the middle of the payment,
    /// and the payment fails. Only the payment is undone: Dan and what is Dan's stay out, the
    /// creature Dan had taken is its owner's, and what Dan's own Light held returns.</summary>
    [Fact]
    public async Task APlayerWhoLeavesDuringAPaymentThatFails_StaysOut()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Banishing Light", "Grizzly Bears", "Ornithopter"]),
            new Seat(Battlefield: ["Darksteel Myr"]),
            new Seat(Battlefield: ["Plague Engineer"]),
            new Seat(Battlefield: ["Banishing Light", "Soul Warden"]));
        var dan = table.Facade.Seats[3];
        var light = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Banishing Light");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var thopter = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Ornithopter");
        var myr = table.In(table.Bob, ZoneType.Battlefield, "Darksteel Myr");
        var engineer = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        var dansLight = (Card)table.In(dan, ZoneType.Battlefield, "Banishing Light");
        var ability = new ActivatedAbility(bears, table.Alice, costs: [AdditionalCost.Sacrifice(light), AdditionalCost.Tap(light)]);
        bears.AddAbility(ability);
        Task? concession = null;
        table.CancelPrompt = prompt =>
        {
            if (concession is not null || prompt.ChoiceOptions?.Any(o => o.Label == "Elf") != true) return false;
            concession = table.Facade.ConcedeAsync(dan.Id);
            return true;
        };
        table.PreferNames.Add("Elf");
        var step = 0;
        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0 || step++ != 0) return null;
            Hold(table, light, engineer);
            Hold(table, dansLight, myr);
            table.Facade.Game.Services.Effects.Register(ControlEffects.Gain(thopter, dan));
            return new ActivateAbilityCommand(bears.InstanceId, ability.Id);
        });

        concession.Should().NotBeNull();
        await concession!.WaitAsync(HangGuard.Bound);
        table.Problems.Should().BeEmpty();
        dan.HasLost.Should().BeTrue();
        dan.Zones.Battlefield.CardsView.Should().BeEmpty();
        dansLight.HasLeftTheGame.Should().BeTrue();
        dansLight.Zone.Should().Be(ZoneType.None);
        thopter.Controller.Should().BeSameAs(table.Alice);
        table.Alice.Zones.Battlefield.CardsView.Should().BeEquivalentTo([light, bears, thopter]);
        engineer.Zone.Should().Be(ZoneType.Exile, "Alice's Light is back and still holds it");
        myr.Zone.Should().Be(ZoneType.Battlefield, "Dan's Light left with Dan");
        table.Bob.Zones.Battlefield.CardsView.Should().Equal(myr);
    }

    /// <summary>CR 611.2b, 732.1 — Alice controls Bob's creature for as long as her enchantment
    /// remains on the battlefield. She sacrifices it and the activation fails: she still controls
    /// the creature, and it is Bob's once the enchantment really leaves.</summary>
    [Fact]
    public async Task ControlThatEndedWithASacrificeTakenBack_GoesOnAndEndsAsItWould()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Disenchant"], Battlefield: [.. Plains(2), "Banishing Light", "Grizzly Bears"]),
            new Seat(Battlefield: ["Darksteel Myr"]), new Seat(), new Seat());
        var keeper = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Banishing Light");
        var disenchant = table.In(table.Alice, ZoneType.Hand, "Disenchant");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var myr = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Darksteel Myr");
        table.PreferTargets.Add(keeper.InstanceId);
        var ability = new ActivatedAbility(bears, table.Alice, costs: [AdditionalCost.Sacrifice(keeper), AdditionalCost.Tap(keeper)]);
        bears.AddAbility(ability);
        var controllers = new List<string>();

        await table.RunAsync(table.InMain(
            () =>
            {
                table.Facade.Game.Services.Effects.Register(ControlEffects.GainWhileOnBattlefield(myr, table.Alice, keeper));
                controllers.Add(myr.Controller!.Name);
                return new ActivateAbilityCommand(bears.InstanceId, ability.Id);
            },
            () =>
            {
                controllers.Add(myr.Controller!.Name);
                table.Alice.Zones.Battlefield.CardsView.Should().Contain([myr, keeper]).And.OnlyHaveUniqueItems();
                return LiveTable.Cast(disenchant);
            }));

        table.Problems.Should().BeEmpty();
        controllers.Should().Equal(table.Alice.Name, table.Alice.Name);
        keeper.Zone.Should().Be(ZoneType.Graveyard);
        myr.Controller.Should().BeSameAs(table.Bob);
        table.Bob.Zones.Battlefield.CardsView.Should().Equal(myr);
        table.Alice.Zones.Battlefield.CardsView.Should().NotContain(myr);
    }

    /// <summary>As above for a token and what its sacrifice made: the token is on the battlefield
    /// again as the same object, and the token made because of it is gone.</summary>
    [Fact]
    public async Task ATokenSacrificedForAFailedActivation_IsTheSameObjectAgain()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Grizzly Bears", "Banishing Light"]), new Seat(),
            new Seat(Battlefield: ["Plague Engineer"]), new Seat());
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        Permanent? token = null;
        ActivatedAbility? ability = null;
        ObjectRef? before = null;
        var step = 0;
        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (step++ == 0)
            {
                token = Majik.Core.Tokens.TokenFactory.CreateTreasure(table.Alice);
                before = token.Ref;
                ability = new ActivatedAbility(bears, table.Alice, costs: [AdditionalCost.Sacrifice(token), AdditionalCost.Tap(token)]);
                bears.AddAbility(ability);
                return null;
            }
            return step == 2 ? new ActivateAbilityCommand(bears.InstanceId, ability!.Id) : null;
        }, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        token!.Zone.Should().Be(ZoneType.Battlefield);
        token.Ref.Should().Be(before);
        table.Alice.Zones.Battlefield.CardsView.Should().Contain(token);
        token.IsTapped.Should().BeFalse();
    }

    /// <summary>CR 107.3m, 400.7 — the X of a spell belongs to the permanent it becomes. The
    /// same card returned from exile is a new object: its X is 0.</summary>
    [Fact]
    public async Task TheAnnouncedX_IsNotKeptByACardThatReturnsFromExile()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista", "Disenchant"], Battlefield: Plains(6)),
            new Seat(Battlefield: ["Banishing Light"]), new Seat(), new Seat());
        var ballista = (Permanent)table.In(table.Alice, ZoneType.Hand, "Walking Ballista");
        var light = table.In(table.Bob, ZoneType.Battlefield, "Banishing Light");
        var disenchant = table.In(table.Alice, ZoneType.Hand, "Disenchant");
        table.PreferTargets.Add(light.InstanceId);
        var entries = new List<int?>();
        var counters = new List<int>();
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.Card != ballista || move.ToZone != ZoneType.Battlefield) return;
            entries.Add(move.CastX);
            counters.Add(ballista.Counters.Count(CounterType.PlusOnePlusOne));
        });

        await table.RunAsync(table.InMain(
            () => LiveTable.Cast(ballista, x: 2),
            () =>
            {
                Hold(table, light, ballista);
                return LiveTable.Cast(disenchant);
            }));

        table.Problems.Should().BeEmpty();
        entries.Should().Equal(2, null);
        counters.Should().Equal(2, 0);
        ballista.Zone.Should().Be(ZoneType.Graveyard);
    }
}
