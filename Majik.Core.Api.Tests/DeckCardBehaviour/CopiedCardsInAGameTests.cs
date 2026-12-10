using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3703, CR 707.2, 614.12 — a token that is a copy of a card has the card's abilities of every kind, whether
/// the card is a definition or built by its factory: it is built as the card is, so it has what its build
/// registers and asks what it asks as it enters.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CopiedCardsInAGameTests
{
    private static Seat Counterpart(string copied, params string[] more) =>
        new(Hand: ["Cackling Counterpart"], Battlefield: [copied, "Island", "Island", "Island", .. more]);

    /// <summary>CR 707.2, 603.6a — a token copy of Thraben Inspector has its enters trigger: it investigates.</summary>
    [Fact]
    public async Task ATokenCopyOfThrabenInspector_Investigates_AsItEnters()
    {
        var t = LiveTable.Create(Counterpart("Thraben Inspector"), new Seat());
        var inspector = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Thraben Inspector");
        t.PreferTargets.Add(inspector.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")), () => null));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Thraben Inspector").Should().Be(2, "the original and its token copy");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Clue").Should().Be(1, "the copy's enters trigger investigated once");
    }

    /// <summary>CR 707.2, 614.12, 607.2d — a token that is a copy of Dauntless Bodyguard chooses another creature as
    /// it enters, and its sacrifice gives that creature indestructible.</summary>
    [Fact]
    public async Task ATokenCopyOfDauntlessBodyguard_ChoosesAsItEnters_AndItsSacrificeProtectsThatCreature()
    {
        var t = LiveTable.Create(Counterpart("Dauntless Bodyguard", "Grizzly Bears"), new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dauntless Bodyguard");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(original.InstanceId);
        var offered = new List<string>();
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            offered.AddRange(options.Select(o => o.Label));
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == "Grizzly Bears").Id]);
        };
        Creature? token = null;
        (bool Bears, bool Original) seen = default;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")),
            () =>
            {
                token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                return new ActivateAbilityCommand(token.InstanceId, token.Abilities.OfType<ActivatedAbility>().Single().Id);
            },
            () =>
            {
                seen = (bears.HasEffectiveKeyword("Indestructible"), original.HasEffectiveKeyword("Indestructible"));
                return null;
            }));

        t.Problems.Should().BeEmpty();
        offered.Should().BeEquivalentTo(["Dauntless Bodyguard", "Grizzly Bears"], "another creature Alice controls than the token");
        token!.Zone.Should().NotBe(ZoneType.Battlefield, "the token sacrificed itself");
        seen.Should().Be((true, false), "the creature the token chose, and only it, is indestructible");
    }

    /// <summary>CR 707.2 — a token copy of a factory-built card (Mishra's Self-Replicator) has its cast trigger.</summary>
    [Fact]
    public async Task ATokenCopyOfMishrasSelfReplicator_HasItsCastTrigger()
    {
        var t = LiveTable.Create(Counterpart("Mishra's Self-Replicator"), new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Mishra's Self-Replicator");
        t.PreferTargets.Add(original.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")), () => null));

        t.Problems.Should().BeEmpty();
        var token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        token.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    /// <summary>CR 707.3, 707.2 — a token that is a copy of a Clone that is a copy of Fiery Hellhound is a
    /// Fiery Hellhound: it has the ability, and "this creature" is the token.</summary>
    [Fact]
    public async Task ATokenCopyOfACloneOfFieryHellhound_PumpsItself()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Clone", "Cackling Counterpart"],
                Battlefield: ["Fiery Hellhound", "Island", "Island", "Island", "Island", "Island", "Island", "Island", "Mountain"]),
            new Seat());
        var image = (Creature)t.In(t.Alice, ZoneType.Hand, "Clone");
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == "Fiery Hellhound").Id]);
        };
        t.PreferTargets.Add(image.InstanceId);
        Creature? token = null;
        int power = 0;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(image),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")),
            () =>
            {
                token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                return new ActivateAbilityCommand(token.InstanceId, token.Abilities.OfType<ActivatedAbility>().Single().Id);
            },
            () => { power = t.Facade.ContinuousEffects.Compute(token!).Power; return null; }));

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull();
        token!.Name.Should().Be("Fiery Hellhound");
        power.Should().Be(3, "the token's own ability gave the token +1/+0");
    }
}
