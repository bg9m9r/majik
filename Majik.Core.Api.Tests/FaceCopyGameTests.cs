using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class FaceCopyGameTests
{
    [Fact]
    public async Task ACopiedAuraSpellEntersAttachedToItsTarget()
    {
        var t = LiveTable.Create(new Seat(Hand: ["All That Glitters"], Battlefield: ["Plains", "Plains"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var target = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(target.InstanceId);
        bool copied = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "All That Glitters"))), _ =>
        {
            var stack = t.Bob.Game!.Services.Stack;
            if (!copied && stack.GetAll().OfType<Spell>().SingleOrDefault() is { } aura)
            {
                SpellCopier.PushCopyOfTopSpell(stack, aura, t.Bob);
                copied = true;
            }
            return null;
        });
        t.Problems.Should().BeEmpty();
        var token = t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        token.Enchanted.Should().BeSameAs(target);
    }

    [Theory]
    [InlineData("Silundi Vision // Silundi Isle", "Silundi Isle", false)]
    [InlineData("Birgi, God of Storytelling // Harnfel, Horn of Bounty", "Harnfel, Horn of Bounty", true)]
    public async Task TheTokenAndOriginalUseTheirOwnOppositeFace(string full, string back, bool canTurn)
    {
        var t = LiveTable.Create(new Seat(Hand: [full], Battlefield: [.. Enumerable.Repeat("Mountain", 5)]), new Seat());
        var original = t.Alice.Zones.Hand.GetCards().Single();
        var turned = new List<PermanentFaceChanged>();
        t.Alice.Game!.Services.EventBus.Subscribe<PermanentFaceChanged>(turned.Add);
        Permanent? token = null;
        bool played = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (!played)
            {
                var way = p.LegalActions!.CastOptions!.Single(o => o.CardInstanceId == original.InstanceId && o.FaceSelection!.SequenceEqual(new[] { 1 }));
                played = true;
                return new CastSpellCommand(original.InstanceId, [], null, null, way.Id);
            }
            if (token is not null || t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
                .FirstOrDefault(card => card.Name == back) is not { } landOrArtifact) return null;
            landOrArtifact.Name.Should().Be(back);
            token = TokenFactory.CreateCopies(landOrArtifact, t.Bob).Single();
            var context = ResolutionContext.For(t.Bob, null, null, null);
            foreach (var card in new[] { landOrArtifact, token })
            {
                card.PrintedDefinition!.Faces.Count.Should().Be(2);
                var physical = card.Ref;
                var stamp = card.Timestamp;
                var count = card.MdfcState!.TransformCount;
                card.MdfcState.IsBackFace.Should().BeTrue();
                Transforming.Transform(context, card).Should().Be(canTurn);
                card.MdfcState.IsBackFace.Should().Be(!canTurn);
                Transforming.Convert(context, card).Should().Be(canTurn);
                card.MdfcState.IsBackFace.Should().BeTrue();
                card.Ref.Should().Be(physical);
                card.MdfcState.TransformCount.Should().Be(count + (canTurn ? 2 : 0));
                if (!canTurn) card.Timestamp.Should().Be(stamp);
                else card.Timestamp.Should().NotBe(stamp);
                card.Name.Should().Be(back);
            }
            return null;
        });
        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull();
        turned.Should().HaveCount(canTurn ? 4 : 0);
        var visible = t.Facade.GetStateFor(t.Alice.Id)!.Players[1].Battlefield.Cards.Single(c => c.InstanceId == token!.InstanceId);
        visible.Name.Should().Be(back);
        visible.FaceStatus!.UpFaceOrdinal.Should().Be(1);
        if (!canTurn) visible.ProducedManaColors.Should().Be("U");
    }

    [Fact]
    public async Task ACopyOfTheBackPermanentSpellResolvesForItsOwnController()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Birgi, God of Storytelling // Harnfel, Horn of Bounty"],
            Battlefield: [.. Enumerable.Repeat("Mountain", 5)]), new Seat());
        var id = t.Alice.Zones.Hand.GetCards().Single().InstanceId;
        bool cast = false, copied = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.IsMain || !t.AliceTurn) return null;
            cast = true;
            var way = p.LegalActions!.CastOptions!.Single(o => o.CardInstanceId == id && o.FaceSelection!.SequenceEqual(new[] { 1 }));
            return new CastSpellCommand(id, [], null, null, way.Id);
        }, _ =>
        {
            var stack = t.Bob.Game!.Services.Stack;
            if (copied || stack.GetAll().OfType<Spell>().SingleOrDefault() is not { } spell) return null;
            copied = true;
            SpellCopier.PushCopyOfTopSpell(stack, spell, t.Bob);
            return null;
        });
        t.Problems.Should().BeEmpty();
        copied.Should().BeTrue();
        var card = t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.IsToken);
        card.InstanceId.Should().NotBe(id);
        card.MdfcState!.IsBackFace.Should().BeTrue();
        var visible = t.Facade.GetStateFor(t.Alice.Id)!.Players[1].Battlefield.Cards.Single(c => c.InstanceId == card.InstanceId);
        visible.Name.Should().Be("Harnfel, Horn of Bounty");
        visible.PrintedFaces.Should().HaveCount(2);
        visible.Abilities.Should().Contain(a => a.Kind == "Activated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyingThePhysicalDelverAndCopyingCloneProduceDifferentTokens(bool throughClone)
    {
        var t = LiveTable.Create(new Seat(Hand: throughClone ? ["Clone"] : [], Battlefield:
            ["Delver of Secrets", .. Enumerable.Repeat("Island", 4)], Library: [.. Enumerable.Repeat("Lightning Bolt", 12)], Wastes: 0), new Seat());
        var donor = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Delver of Secrets");
        var clone = throughClone ? (Permanent)t.In(t.Alice, ZoneType.Hand, "Clone") : null;
        t.PreferTargets.Add(donor.InstanceId);
        t.PreferNames.Add("Insectile Aberration");
        Permanent? token = null;
        bool cast = false;
        await t.RunAsync(_ =>
        {
            if (token is not null || !t.IsMain || !t.AliceTurn || donor.MdfcState?.IsBackFace != true) return null;
            if (clone is not null && !cast) { cast = true; return LiveTable.Cast(clone); }
            if (clone is not null && clone.Zone != ZoneType.Battlefield) return null;
            token = TokenFactory.CreateCopies(clone ?? donor, t.Bob).Single();
            t.Alice.Game!.Services.Zones.MoveCard(donor, ZoneType.Battlefield, ZoneType.Graveyard, t.Alice);
            var face = StateSnapshotter.SnapshotCard(token, includeImprints: false, t.Alice);
            face.Name.Should().Be("Insectile Aberration");
            face.Keywords.Should().Contain("Flying");
            var before = token.Timestamp;
            var context = ResolutionContext.For(t.Bob, null, null, null);
            Transforming.Transform(context, token).Should().Be(!throughClone);
            if (throughClone)
            {
                token.Timestamp.Should().Be(before);
                face.PrintedFaces.Should().HaveCount(1);
                face.ManaValue.Should().Be(0);
            }
            else
            {
                face.PrintedFaces.Should().HaveCount(2);
                token.Name.Should().Be("Delver of Secrets");
            }
            return null;
        }, maxTurns: 3);
        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull();
    }
}
