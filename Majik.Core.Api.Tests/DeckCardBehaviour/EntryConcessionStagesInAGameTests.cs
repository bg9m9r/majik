using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5516 — the same boundary from the other sides: a player who leaves at any stage of an
/// event's entry questions (CR 800.4a), and the removal that takes the source of a duration
/// off the battlefield and then does something else (CR 610.3).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EntryConcessionStagesInAGameTests
{
    private static string[] Lands(string name, int count) => Enumerable.Repeat(name, count).ToArray();

    private static void Animate(LiveTable table, Permanent permanent, int size = 1)
    {
        var effects = table.Facade.Game.Services.Effects;
        effects.Register(TypeEffects.AddType(permanent, CardType.Creature));
        effects.Register(PtEffects.AnimatedBasePt(permanent, size, size, untilEndOfTurn: false));
    }

    // CR 610.3 — as Banishing Light's own ability leaves it.
    private static void Hold(LiveTable table, ICard light, ICard card)
    {
        table.Facade.Zones.MoveCard(card, card.Zone, ZoneType.Exile);
        (((Permanent)light).LiveState.ReturnsOnDeparture ??= [])
            .Add(new(card, card.Owner!, ZoneType.Battlefield, TrackedObject.Of(card)));
    }

    /// <summary>CR 610.3 — the removal's next sentence (a life change, the creature's own
    /// return) comes after what its first one gave back.</summary>
    [Theory]
    [InlineData("Swords to Plowshares", "life")]
    [InlineData("Anguished Unmaking", "life")]
    [InlineData("Condemn", "life")]
    [InlineData("Cloudshift", "own return")]
    [InlineData("Ephemerate", "own return")]
    [InlineData("Solitude", "life")]
    public async Task WhatARemovalGivesBack_IsBackBeforeItsNextInstruction(string removal, string next)
    {
        var table = LiveTable.Create(
            new Seat(Hand: [removal], Battlefield: ["Plains", "Plains", "Plains", "Swamp", "Swamp", "Plains", "Plains", "Banishing Light"]),
            new Seat(), new Seat(Battlefield: ["Plague Engineer"]), new Seat());
        var light = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Banishing Light");
        var engineer = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        var spell = table.In(table.Alice, ZoneType.Hand, removal);
        table.PreferTargets.Add(light.InstanceId);
        table.PreferNames.Add("Elf");
        var trace = new List<string>();
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.ToZone != ZoneType.Battlefield || move.FromZone != ZoneType.Exile) return;
            trace.Add(move.Card == engineer ? "return" : "own return");
        });
        table.Facade.EventBus.Subscribe<LifeChangedEvent>(_ => trace.Add("life"));

        if (removal == "Condemn")
        {
            table.Attack.Add(light.InstanceId);
            await table.RunAsync(prompt =>
            {
                if (table.AliceTurn && table.IsMain && engineer.Zone == ZoneType.Battlefield && light.Zone == ZoneType.Battlefield
                    && trace.Count == 0)
                {
                    Animate(table, light);
                    Hold(table, light, engineer);
                }
                return table.AliceTurn && table.Facade.CurrentPhase == StepStateType.DeclareAttackers
                    && table.StackCount == 0 && spell.Zone == ZoneType.Hand ? LiveTable.Cast(spell) : null;
            });
        }
        else
            // The Light is a creature from the prompt before the cast: the cast is offered for it.
            await table.RunAsync(table.InMain(
                () =>
                {
                    Animate(table, light);
                    Hold(table, light, engineer);
                    return new ActivateManaAbilityCommand(table.In(table.Alice, ZoneType.Battlefield, "Plains").InstanceId, "W");
                },
                () => LiveTable.Cast(spell)));

        table.Problems.Should().BeEmpty();
        trace.Take(2).Should().Equal("return", next);
    }

    /// <summary>CR 608.2c, 603.10a — what one instruction takes off the battlefield leaves as
    /// one event, whoever controls it.</summary>
    [Theory]
    [InlineData("All Is Dust")]
    [InlineData("Echoing Truth")]
    [InlineData("Hurkyl's Recall")]
    [InlineData("Smallpox")]
    public async Task WhatOneInstructionTakes_LeavesAsOneEvent(string name)
    {
        string[] mana = [.. Lands("Plains", 8), .. Lands("Island", 8), .. Lands("Swamp", 8)];
        var table = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: [.. mana, "Grizzly Bears"]),
            new Seat(Battlefield: ["Grizzly Bears", "Grizzly Bears", "Mind Stone", "Mind Stone"]), new Seat(), new Seat());
        var spell = table.In(table.Alice, ZoneType.Hand, name);
        var targets = name == "Hurkyl's Recall" ? table.Bob.Id : table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId;
        table.PreferTargets.Add(targets);
        var left = new List<CardMovedEvent>();
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.FromZone == ZoneType.Battlefield && !move.LkiHasType(CardType.Land)) left.Add(move);
        });

        await table.RunAsync(table.InMain(() => LiveTable.Cast(spell)));

        table.Problems.Should().BeEmpty();
        left.Should().HaveCountGreaterThan(1);
        left[0].Simultaneous.Should().NotBeNull();
        left.Should().OnlyContain(move => ReferenceEquals(move.Simultaneous, left[0].Simultaneous));
    }

    public static TheoryData<string, string> LeaversAndStages()
    {
        var data = new TheoryData<string, string>();
        foreach (var leaver in new[] { "Alice", "Bob", "Carol", "Dan" })
            foreach (var stage in new[] { "during Carol's", "between", "during Dan's" })
                // "between" is while Carol's answer is on its way: a seat that has conceded sends none.
                if ((leaver, stage) != ("Carol", "between")) data.Add(leaver, stage);
        return data;
    }

    /// <summary>CR 800.4a, 614.12 — Alice's two Lights are destroyed; Carol and Dan are asked.
    /// Whoever leaves, at whichever question or between the two, takes only what is theirs.</summary>
    [Theory]
    [MemberData(nameof(LeaversAndStages))]
    public async Task APlayerWhoLeavesAtAnyStage_LeavesTheRestOfTheEventWhole(string leaver, string stage)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Day of Judgment"], Battlefield: [.. Lands("Plains", 4), "Banishing Light", "Banishing Light"]),
            new Seat(Battlefield: ["Darksteel Myr"]),
            new Seat(Battlefield: ["Phyrexian Metamorph"]),
            new Seat(Battlefield: ["Phyrexian Metamorph"]));
        var dan = table.Facade.Seats[3];
        table.Facade.Game.RecordDeparture = table.Facade.Log.AppendDeparture;
        var seats = new Dictionary<string, Majik.Core.Players.Player>
        {
            ["Alice"] = table.Alice, ["Bob"] = table.Bob, ["Carol"] = table.Carol, ["Dan"] = dan,
        };
        var carols = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Phyrexian Metamorph");
        var dans = (Permanent)table.In(dan, ZoneType.Battlefield, "Phyrexian Metamorph");
        var myr = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Darksteel Myr");
        foreach (var metamorph in new[] { carols, dans })
            table.Facade.Game.Services.Effects.Register(PtEffects.AnimatedBasePt(metamorph, 1, 1, untilEndOfTurn: false));
        var sweep = table.In(table.Alice, ZoneType.Hand, "Day of Judgment");

        Task? concession = null;
        void Leave() => concession = table.Facade.ConcedeAsync(seats[leaver].Id);
        bool IsCopyQuestion(PromptDto prompt) => prompt.Label?.Contains("enter as a copy") == true;
        table.CancelPrompt = prompt =>
        {
            if (concession is not null || stage == "between" || !IsCopyQuestion(prompt)) return false;
            if (prompt.PlayerId != (stage == "during Dan's" ? dan.Id : table.Carol.Id)) return false;
            Leave();
            return true;
        };
        var returned = new List<CardMovedEvent>();
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.FromZone == ZoneType.Exile && move.ToZone == ZoneType.Battlefield) returned.Add(move);
        });
        table.ChoiceAnswer = prompt =>
        {
            if (!IsCopyQuestion(prompt)) return null;
            returned.Should().BeEmpty("both enter at once, after both answers");
            if (stage == "between" && concession is null) Leave();
            return prompt.ChoiceOptions!.Any(o => o.Id == myr.InstanceId)
                ? new ChoiceCommand(prompt.ChoiceView!.Kind, [myr.InstanceId])
                : new ChoiceCommand(prompt.ChoiceView!.Kind, []);
        };

        await table.RunAsync(table.InMain(() =>
        {
            var lights = table.Alice.Zones.Battlefield.CardsView.Where(c => c.Name == "Banishing Light").Cast<Permanent>().ToArray();
            Hold(table, lights[0], carols);
            Hold(table, lights[1], dans);
            foreach (var light in lights) Animate(table, light);
            return LiveTable.Cast(sweep);
        }));

        concession.Should().NotBeNull();
        await concession!.WaitAsync(HangGuard.Bound);
        table.Problems.Should().BeEmpty();
        var input = table.Facade.SaveSnapshot().Log.Select(row => row.Command)
            .OfType<LoggedDeparture>().Should().ContainSingle().Which.Input;
        input.Point.Boundary.Should().Be(Majik.Core.Game.DepartureBoundary.Entry);
        table.Facade.Seats[input.Seat].Should().BeSameAs(seats[leaver]);
        seats[leaver].HasLost.Should().BeTrue();
        seats[leaver].Zones.Battlefield.CardsView.Should().BeEmpty();
        var staying = new[] { (Seat: "Carol", Card: carols), (Seat: "Dan", Card: dans) }.Where(m => m.Seat != leaver).ToArray();
        returned.Select(m => m.Card).Should().BeEquivalentTo(staying.Select(m => m.Card));
        if (staying.Length == 2) returned[0].Simultaneous.Should().NotBeNull().And.BeSameAs(returned[1].Simultaneous);
        foreach (var (_, card) in staying)
        {
            if (leaver == "Bob") card.Zone.Should().Be(ZoneType.Graveyard, "there was nothing left to copy, so it entered as a 0/0");
            else CardNames.Of(card).Should().Equal("Darksteel Myr");
        }
        if (leaver is "Carol") carols.HasLeftTheGame.Should().BeTrue();
        if (leaver is "Dan") dans.HasLeftTheGame.Should().BeTrue();
    }

    /// <summary>CR 732.1 — a player can't reverse an action that moved a card to a library or
    /// had it shuffled: the Colossus sacrificed for the failed activation was put into its
    /// owner's library (CR 614.6) and stays there. The rest of the payment is taken back.</summary>
    [Fact]
    public async Task ALibraryChangedByAPaymentThatFails_IsNotPutBack()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Darksteel Colossus", "Grizzly Bears"], Library: [.. Lands("Plains", 20)]),
            new Seat(Battlefield: ["Hill Giant"]), new Seat(), new Seat());
        var colossus = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Darksteel Colossus");
        var bears = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        // "If this would be put into a graveyard, put it into its owner's library instead."
        table.Facade.Game.Services.Replacements!.Register(new ToTheLibrary(colossus));
        var ability = new ActivatedAbility(bears, table.Alice,
            costs: [AdditionalCost.PayLife(3), AdditionalCost.Sacrifice(colossus), AdditionalCost.Tap(colossus)]);
        bears.AddAbility(ability);
        // It holds a card in exile, which is back for good: its duration is over (CR 610.3).
        var giant = table.In(table.Bob, ZoneType.Battlefield, "Hill Giant");
        ICard[]? after = null;
        await table.RunAsync(table.InMain(
            () =>
            {
                Hold(table, colossus, giant);
                return new ActivateAbilityCommand(bears.InstanceId, ability.Id);
            },
            () =>
            {
                after = table.Alice.Zones.Library.CardsView.ToArray();
                return null;
            }));

        table.Problems.Should().BeEmpty();
        after.Should().NotBeNull();
        table.Alice.LifeTotal.Should().Be(20);
        colossus.Zone.Should().Be(ZoneType.Library);
        after.Should().Contain(colossus);
        table.In(table.Bob, ZoneType.Battlefield, "Hill Giant").Should().BeSameAs(giant);
    }

    private sealed class ToTheLibrary(ICard card) : IReplacementEffect<ZoneMoveIntent>
    {
        public bool OneShot => false;
        public object? Tag => this;

        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Graveyard;

        public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            intent with { ToZone = ZoneType.Library };
    }
}
