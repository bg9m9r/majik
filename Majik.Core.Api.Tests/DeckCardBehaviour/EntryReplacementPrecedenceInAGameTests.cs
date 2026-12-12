using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Simulation;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class EntryReplacementPrecedenceInAGameTests
{
    [Theory]
    [InlineData("Springleaf Drum", false, true)]
    [InlineData("Grizzly Bears", false, false)]
    [InlineData(null, false, false)]
    [InlineData("Springleaf Drum", true, false)]
    [InlineData("Whispersilk Cloak", false, true)]
    [InlineData("Whispersilk Cloak", true, false)]
    public async Task AwaitedEntry_AppliesTheCopyBeforeContainmentPriest(string? returnCopy, bool animate, bool enters)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Flickerwisp"],
                Battlefield: ["Island", "Island", "Island", "Island", "Plains", "Plains", "Plains"]),
            new Seat(Battlefield: animate
                ? ["Containment Priest", "Springleaf Drum", "Grizzly Bears", "Whispersilk Cloak", "March of the Machines"]
                : ["Containment Priest", "Springleaf Drum", "Grizzly Bears", "Whispersilk Cloak"]));
        var metamorph = (Permanent)table.Facade.Game.CreateCard(table.Alice, "Phyrexian Metamorph");
        table.StartInHand(table.Alice, metamorph);
        var drum = table.In(table.Bob, ZoneType.Battlefield, "Springleaf Drum");
        table.PreferTargets.Add(metamorph.InstanceId);
        var wisp = table.In(table.Alice, ZoneType.Hand, "Flickerwisp");
        var liveEffects = table.Facade.Game.Services.Effects;
        if (animate)
        {
            var march = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "March of the Machines");
            // March's printed animation, which is not bound on main. The artifacts in
            // this position have mana value one once Metamorph copies the Drum.
            var targets = Selector.Permanents(ObjectFilter.Is(CardType.Artifact) & !ObjectFilter.Is(CardType.Creature));
            var effects = table.Facade.Game.Services.Effects;
            effects.Register(new DefinedStaticEffect(
                ContinuousEffectDef.Of(targets, new LayerPart.Type(TypeChange.Add(types: [CardType.Creature]))),
                Layer.Type, march));
            effects.Register(new DefinedStaticEffect(
                ContinuousEffectDef.Of(Selector.Permanents(ObjectFilter.Is(CardType.Artifact)),
                    new LayerPart.PtSet(new PtFormula(1, 1))), Layer.PT_SetBase, march));
        }

        var copies = new List<ZoneType>();
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.Label?.Contains("enter as a copy") != true) return null;
            CountRules(liveEffects, metamorph).Should().Be(0, "the choice is still pending");
            copies.Add(metamorph.Zone);
            var optionName = metamorph.Zone == ZoneType.Exile ? returnCopy : drum.Name;
            var choices = optionName is null ? Array.Empty<Guid>() :
                new[] { prompt.ChoiceOptions!.Single(option => option.Label == optionName).Id };
            return new ChoiceCommand(prompt.ChoiceView!.Kind, choices);
        };
        var exileMoves = new List<CardMovedEvent>();
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (ReferenceEquals(move.Card, metamorph) && move.ToZone == ZoneType.Exile)
                exileMoves.Add(move);
        });

        await table.RunAsync(prompt =>
        {
            if (!table.AliceTurn || !table.IsMain || table.StackCount != 0) return null;
            if (metamorph.Zone == ZoneType.Hand) return LiveTable.Cast(metamorph);
            if (metamorph.Zone == ZoneType.Battlefield && wisp.Zone == ZoneType.Hand)
                return LiveTable.Cast(wisp);
            return null;
        });

        wisp.Zone.Should().Be(ZoneType.Battlefield);
        copies.Should().HaveCount(2, "both casting and the delayed return ask");
        copies[1].Should().Be(ZoneType.Exile);
        metamorph.Zone.Should().Be(enters ? ZoneType.Battlefield : ZoneType.Exile);
        exileMoves.Should().ContainSingle().Which.FromZone.Should().Be(ZoneType.Battlefield);
        if (enters) CurrentTypes.HasType(metamorph, CardType.Creature).Should().BeFalse();
        table.Problems.Should().BeEmpty();

        if (returnCopy == "Whispersilk Cloak")
        {
            CountRules(liveEffects, metamorph).Should().Be(enters ? 1 : 0);
            if (!enters) return;
            var host = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
            var fork = GameStateCloner.Clone(table.Facade.Seats);
            var forkHost = (Permanent)fork.CardMap[host.InstanceId];
            var forkCloak = (Permanent)fork.CardMap[metamorph.InstanceId];
            var forkGame = fork.Players[0].Game!;
            using var scope = forkGame.EnterScope();
            forkCloak.AttachTo(forkHost);
            fork.Effects!.HasRestriction(forkHost, CombatRestriction.CannotBeBlocked).Should().BeTrue();
            CountRules(fork.Effects, forkCloak).Should().Be(1);
            metamorph.AttachedTo.Should().BeNull();
            liveEffects.HasRestriction(host, CombatRestriction.CannotBeBlocked).Should().BeFalse();
            forkGame.Services.Zones.MoveCard(forkCloak, ZoneType.Battlefield, ZoneType.Exile);
            fork.Effects.HasRestriction(forkHost, CombatRestriction.CannotBeBlocked).Should().BeFalse();
            CountRules(fork.Effects, forkCloak).Should().Be(0);
            CountRules(liveEffects, metamorph).Should().Be(1);
        }

        static int CountRules(ContinuousEffectsService effects, Permanent source) =>
            effects.RegisteredEffects.OfType<DefinedStaticEffect>()
                .Count(e => e.Layer == Layer.Rules && ReferenceEquals(e.Anchor, source));
    }
}
