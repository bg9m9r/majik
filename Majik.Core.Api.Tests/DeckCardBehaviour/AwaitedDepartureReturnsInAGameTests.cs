using Majik.TestSupport;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class AwaitedDepartureReturnsInAGameTests
{
    private static readonly string[] Plains = ["Plains", "Plains", "Plains", "Plains", "Plains", "Plains"];

    [Theory]
    [InlineData("Disenchant", false)]
    [InlineData("Disenchant", true)]
    [InlineData("Generous Gift", false)]
    [InlineData("Beast Within", false)]
    [InlineData("Get Lost", false)]
    public async Task Resolution_AsksTheOwnerBeforeReturningAndBeforeTheNextInstruction(string removal, bool concedeDuringChoice)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: ["Plains", "Plains", "Plains"]),
            new Seat(Hand: [removal], Battlefield: ["Plains", "Plains", removal == "Beast Within" ? "Forest" : "Plains"]),
            new Seat(Battlefield: ["Plague Engineer"]),
            new Seat());
        var light = table.In(table.Alice, ZoneType.Hand, "Banishing Light");
        var engineer = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        var spell = table.In(table.Bob, ZoneType.Hand, removal);
        var trace = new List<string>();
        var recipients = new List<(Guid Seat, ZoneType Zone)>();

        table.PreferTargets.Add(engineer.InstanceId);
        table.PreferNames.Add("Elephant");
        Task? concession = null;
        table.CancelPrompt = prompt =>
        {
            if (!concedeDuringChoice || concession is not null || prompt.PlayerId != table.Carol.Id
                || prompt.ChoiceOptions?.Any(option => option.Label == "Elephant") != true) return false;
            concession = table.Facade.ConcedeAsync(table.Facade.Seats[3].Id);
            return true;
        };
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceOptions?.FirstOrDefault(o => o.Label == "Elephant") is not { } option)
                return null;
            recipients.Add((prompt.PlayerId, engineer.Zone));
            trace.Add("choose");
            return new ChoiceCommand(prompt.ChoiceView!.Kind, [option.Id]);
        };
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (ReferenceEquals(move.Card, engineer) && move.ToZone == ZoneType.Battlefield)
                trace.Add("return");
            if (move.Card.Name is "Elephant" or "Beast" or "Map" && move.ToZone == ZoneType.Battlefield)
                trace.Add("create token");
        });

        await table.RunAsync(table.InMain(() => LiveTable.Cast(light)), prompt =>
        {
            if (prompt.PlayerId != table.Bob.Id || spell.Zone != ZoneType.Hand
                || engineer.Zone != ZoneType.Exile || table.StackCount != 0)
                return null;
            table.PreferTargets.Clear();
            table.PreferTargets.Add(light.InstanceId);
            return LiveTable.Cast(spell);
        });

        if (concedeDuringChoice)
        {
            concession.Should().NotBeNull();
            await concession!.WaitAsync(HangGuard.Bound);
            table.Facade.Seats[3].HasLost.Should().BeTrue();
        }

        table.Problems.Should().BeEmpty();
        light.Zone.Should().Be(ZoneType.Graveyard);
        engineer.Zone.Should().Be(ZoneType.Battlefield);
        recipients.Should().Equal((table.Carol.Id, ZoneType.Exile));
        trace.Should().Equal(removal switch
        {
            "Disenchant" => ["choose", "return"],
            "Get Lost" => ["choose", "return", "create token", "create token"],
            _ => new[] { "choose", "return", "create token" },
        });
    }

    [Theory]
    [InlineData("state-based actions")]
    [InlineData("combat")]
    [InlineData("first strike")]
    [InlineData("cost")]
    [InlineData("mana")]
    [InlineData("concession")]
    public async Task TheReturnPromptsTheSurvivingOwner(string producer)
    {
        var source = producer switch
        {
            "cost" => "Viscera Seer",
            "mana" => "Phyrexian Altar",
            _ => null,
        };
        var table = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: source is null ? Plains : [.. Plains, source]),
            new Seat(Battlefield: [producer == "first strike" ? "Youthful Knight" : "Grizzly Bears"]),
            new Seat(Battlefield: ["Plague Engineer"]),
            new Seat());
        var light = (Permanent)table.In(table.Alice, ZoneType.Hand, "Banishing Light");
        var engineer = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        Task? concession = null;
        var recipients = new List<(Guid Seat, ZoneType Zone)>();
        table.PreferTargets.Add(engineer.InstanceId);
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.Label?.Contains("choose a creature type") != true) return null;
            if (producer == "concession") concession!.IsCompleted.Should().BeFalse();
            recipients.Add((prompt.PlayerId, engineer.Zone));
            var choice = prompt.ChoiceOptions!.First(option => option.Label == "Elf");
            return new ChoiceCommand(prompt.ChoiceView!.Kind, [choice.Id]);
        };

        var cast = false;
        var acted = false;
        var animated = false;
        table.Observe = prompt =>
        {
            if (producer is not ("combat" or "first strike") || prompt.PlayerId != table.Alice.Id
                || !prompt.ExpectedKinds.Contains(nameof(DeclareAttackersCommand))) return;
            table.Attack.Clear();
            if (acted && light.Zone == ZoneType.Battlefield && !light.HasSummoningSickness)
                table.Attack.Add(light.InstanceId);
        };
        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (!cast)
            {
                cast = true;
                return LiveTable.Cast(light);
            }
            if (acted || engineer.Zone != ZoneType.Exile || producer == "concession") return null;
            if (!animated)
            {
                animated = true;
                var effects = table.Facade.Game.Services.Effects;
                effects.Register(TypeEffects.AddType(light, CardType.Creature));
                if (producer == "state-based actions")
                {
                    acted = true;
                    return null;
                }
                effects.Register(PtEffects.AnimatedBasePt(light, 1, 1, untilEndOfTurn: false));
                if (producer == "mana") return null;
            }
            acted = true;
            if (producer is "combat" or "first strike")
            {
                var blocker = table.Bob.Zones.Battlefield.GetCards().Single();
                table.Blocks.Add((blocker.InstanceId, light.InstanceId));
                return null;
            }
            var sacrifice = table.In(table.Alice, ZoneType.Battlefield, source!);
            table.PreferTargets.Clear();
            table.PreferTargets.Add(light.InstanceId);
            return producer == "mana" ? new ActivateManaAbilityCommand(sacrifice.InstanceId, "R")
                : new ActivateAbilityCommand(sacrifice.InstanceId, prompt.LegalActions!.ActivatableAbilities
                    .Single(ability => ability.PermanentInstanceId == sacrifice.InstanceId).AbilityId);
        }, prompt =>
        {
            if (producer == "concession" && prompt.PlayerId == table.Bob.Id && concession is null
                && engineer.Zone == ZoneType.Exile && table.StackCount == 0)
                concession = table.Facade.ConcedeAsync(table.Alice.Id);
            return null;
        }, maxTurns: producer is "combat" or "first strike" ? 6 : 1);

        table.Problems.Should().BeEmpty();
        light.Zone.Should().NotBe(ZoneType.Battlefield);
        if (producer == "concession")
        {
            concession.Should().NotBeNull();
            await concession!.WaitAsync(HangGuard.Bound);
        }
        recipients.Should().Equal((table.Carol.Id, ZoneType.Exile));
        engineer.Zone.Should().Be(ZoneType.Battlefield);
        table.ChoiceSkips.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleReturnsRespectTheDepartureEvents(bool nested)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Banishing Light", "Banishing Light", "Disenchant", "Day of Judgment"],
                Battlefield: [.. Plains, .. Plains]),
            new Seat(Battlefield: ["Darksteel Myr", "Darksteel Colossus"]),
            new Seat(Battlefield: ["Phyrexian Metamorph"]),
            new Seat(Battlefield: ["Phyrexian Metamorph"]));
        var dan = table.Facade.Seats[3];
        var later = (Permanent)table.In(dan, ZoneType.Battlefield, "Phyrexian Metamorph");
        var earlier = (Permanent)table.In(table.Carol, ZoneType.Battlefield, "Phyrexian Metamorph");
        var lights = table.Alice.Zones.Hand.CardsView.Where(card => card.Name == "Banishing Light").ToArray();
        var myr = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Darksteel Myr");
        var colossus = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Darksteel Colossus");
        var effects = table.Facade.Game.Services.Effects;
        CopyEffects.RegisterCopy(effects, later, myr);
        CopyEffects.RegisterCopy(effects, earlier, colossus);
        var sweep = table.In(table.Alice, ZoneType.Hand, "Day of Judgment");
        var disenchant = table.In(table.Alice, ZoneType.Hand, "Disenchant");
        table.TargetOrder.Enqueue(later.InstanceId);
        table.TargetOrder.Enqueue(earlier.InstanceId);

        var asked = new List<Guid>();
        var returned = new List<CardMovedEvent>();
        var publishingNestedDeparture = false;
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.Label?.Contains("enter as a copy") != true) return null;
            publishingNestedDeparture.Should().BeFalse();
            if (!nested)
            {
                returned.Should().BeEmpty();
                if (prompt.PlayerId == dan.Id) prompt.Label.Should().Contain(colossus.Name);
                else prompt.Label.Should().NotContain("Earlier choices");
                prompt.Candidates!.Should().NotContain(card =>
                    card.InstanceId == earlier.InstanceId || card.InstanceId == later.InstanceId);
            }
            asked.Add(prompt.PlayerId);
            var target = prompt.PlayerId == dan.Id ? myr : colossus;
            return new ChoiceCommand(prompt.ChoiceView!.Kind,
                [prompt.ChoiceOptions!.Single(option => option.Id == target.InstanceId).Id]);
        };
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.FromZone != ZoneType.Exile || move.ToZone != ZoneType.Battlefield
                || !ReferenceEquals(move.Card, earlier) && !ReferenceEquals(move.Card, later)) return;
            returned.Add(move);
            if (!nested || !ReferenceEquals(move.Card, later)) return;
            publishingNestedDeparture = true;
            table.Facade.Zones.MoveCard(lights[1], ZoneType.Battlefield, ZoneType.Graveyard);
            publishingNestedDeparture = false;
        });

        var cast = 0;
        var departed = false;
        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (cast < lights.Length) return LiveTable.Cast(lights[cast++]);
            if (departed || earlier.Zone != ZoneType.Exile || later.Zone != ZoneType.Exile) return null;
            departed = true;
            if (nested)
            {
                table.PreferTargets.Add(lights[0].InstanceId);
                return LiveTable.Cast(disenchant);
            }
            foreach (var light in lights.Cast<Permanent>())
            {
                effects.Register(TypeEffects.AddType(light, CardType.Creature));
                effects.Register(PtEffects.AnimatedBasePt(light, 1, 1, untilEndOfTurn: false));
            }
            return LiveTable.Cast(sweep);
        });

        table.Problems.Should().BeEmpty();
        departed.Should().BeTrue();
        asked.Should().Equal(nested ? [dan.Id, table.Carol.Id] : new[] { table.Carol.Id, dan.Id });
        returned.Should().HaveCount(2);
        if (!nested)
        {
            returned[0].Simultaneous.Should().NotBeNull();
            returned[1].Simultaneous.Should().BeSameAs(returned[0].Simultaneous);
        }
    }
}
