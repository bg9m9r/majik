using FluentAssertions;
using Majik.Core.Api.Tests.Families;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// The rules the architect named for the node pilot (L11, spec 4.7), each played by the generated games of the family it belongs to
/// and named for the rule: the set a group affects is fixed as the effect resolves (CR 611.2c), a target that is illegal on resolution
/// is not affected (CR 608.2b), and "you control" of a group, a target phrase and a sacrifice cost is the controller of the ability,
/// not its owner (CR 109.5, 701.21a).
/// </summary>
[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class NodeRuleTests
{
    [Fact]
    public void TokenCopyOfAPrintedAura_EntersAttachedToALegalCreature_CR303_4f()
    {
        using var scene = new Scene();
        var game = scene.Game;
        var line = PilotSlice.Lines.First(l => l.Card.TypeLine.Contains("Aura", StringComparison.Ordinal)
            && Majik.Core.CardText.PrintedLines.Of(l.Card).Any(p => p.Text == "Enchant creature")
            && l.Printed.Contains(": Enchanted creature ", StringComparison.Ordinal));
        var host = (Majik.Core.Cards.Permanent)game.Place(game.Alice, "Grizzly Bears");
        var aura = (Majik.Core.Cards.Permanent)game.Place(game.Alice, line.Card.Name);
        aura.AttachTo(host);
        var newHost = (Majik.Core.Cards.Permanent)game.Place(game.Bob, "Grizzly Bears");
        game.Script(game.Bob).QueueFromPile(newHost);

        var copy = Assert.Single(Majik.Core.Tokens.TokenFactory.CreateCopies(aura, game.Bob, 1, game.Services.Zones));
        Assert.Same(newHost, copy.AttachedTo);
        Assert.Same(host, aura.AttachedTo);
    }

    /// <summary>"Enchanted creature and other creatures that share a creature type with it": the enchanted creature is one of them
    /// whether or not it has a creature type (an animated land has none).</summary>
    [Fact]
    public async Task TheEnchantedCreature_IsInItsOwnGroup_WithNoCreatureType_CR303_4()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var line = PilotSlice.Lines.Single(l => l.Card.Name == "Crown of Vigor");
        var tree = Majik.Core.CardText.Grammar.Engine.ReadLine<Majik.Core.Definitions.ActivatedAbilityDef>(line.Printed, line.Card, out _)!;
        var typeless = game.Place(game.Alice, new Majik.Core.Cards.Creature("Typeless", "{1}", 2, 9));
        var other = game.Place(game.Alice, new Majik.Core.Cards.Creature("Another typeless", "{1}", 2, 9));
        var aura = (Majik.Core.Cards.Permanent)Majik.Core.Definitions.DefinitionBuild.Build(
            Majik.Core.Definitions.CardDefinition.Enchantment(line.Card.Name, "").WithSubtypes(Majik.Core.Cards.Types.CardSubtype.Aura).WithAbility(tree).Build(), game.Alice);
        game.Place(game.Alice, aura);
        aura.AttachTo(typeless);

        Assert.True(await game.ActivateAsync(game.Alice, aura.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single()));
        await game.ResolveAsync();

        (typeless.GetEffectivePower(), typeless.GetEffectiveToughness()).Should().Be((3, 10));
        (other.GetEffectivePower(), other.GetEffectiveToughness()).Should().Be((2, 9), "it shares no creature type with the enchanted creature");
    }

    [Fact]
    public void AnAttachmentThatLeft_CannotAffectAReturnedHost_CR400_7()
    {
        using var scene = new Scene();
        var game = scene.Game;
        var zones = game.Services.Zones;
        var host = (Majik.Core.Cards.Permanent)game.Place(game.Alice, "Grizzly Bears");
        var equipment = (Majik.Core.Cards.Permanent)game.Place(game.Alice, "Bonesplitter");
        equipment.AttachTo(host);
        var state = equipment.LiveState;
        zones.MoveCard(equipment, Majik.Core.Zones.ZoneType.Battlefield, Majik.Core.Zones.ZoneType.Graveyard, game.Alice);
        Assert.Same(host, state.CurrentHost);
        zones.MoveCard(host, Majik.Core.Zones.ZoneType.Battlefield, Majik.Core.Zones.ZoneType.Exile, game.Alice);
        zones.MoveCard(host, Majik.Core.Zones.ZoneType.Exile, Majik.Core.Zones.ZoneType.Battlefield, game.Alice);
        Assert.Null(state.CurrentHost);
    }

    [Fact]
    public async Task TargetPermanent_AffectsALegalNoncreature_CR608_2b()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var tree = Majik.Core.CardText.Grammar.Engine.ReadLine<Majik.Core.Definitions.ActivatedAbilityDef>(
            "{0}: Target permanent you control gains indestructible until end of turn.", new Majik.Core.CardData.CardEntity { Name = "Probe", TypeLine = "Artifact" }, out _)!;
        var def = Majik.Core.Definitions.CardDefinition.Artifact("Probe", "").WithAbility(tree).Build();
        var source = (Majik.Core.Cards.Permanent)Majik.Core.Definitions.DefinitionBuild.Build(def, game.Alice);
        game.Place(game.Alice, source);
        var ability = Assert.Single(source.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>());
        Assert.True(await game.ActivateAsync(game.Alice, ability, source));
        await game.ResolveAsync();
        Assert.False(source.IsEffectivelyCreature());
        Assert.True(source.HasEffectiveKeyword("Indestructible"));
    }

    [Fact]
    public async Task APluralSubtypeIncludesANoncreatureKindredPermanent_CR109_2()
    {
        using var scene = new Scene();
        var card = new Majik.Core.CardData.CardEntity { Name = "Probe", TypeLine = "Creature" };
        var tree = Majik.Core.CardText.Grammar.Engine.ReadLine<Majik.Core.Definitions.ActivatedAbilityDef>(
            "{G}: Elves you control gain trample until end of turn.", card, out _)!;
        var run = AbilityRun.Arrange(scene, tree);
        var kindred = run.Zoo.Make(new Traits
        {
            Type = Majik.Core.Cards.Types.CardType.Artifact,
            Extra = new HashSet<Majik.Core.Cards.Types.CardType> { Majik.Core.Cards.Types.CardType.Kindred },
            Subtypes = new HashSet<Majik.Core.Cards.Types.CardSubtype> { Majik.Core.Cards.Types.CardSubtype.Elf },
        });
        await run.Play(tree);
        Assert.False(kindred.IsEffectivelyCreature());
        Assert.True(kindred.HasEffectiveKeyword("Trample"));
    }

    private static Majik.Core.Cards.Permanent Activator(Majik.TestSupport.TestGame game, string name, string subjectAndEffect)
    {
        var card = new Majik.Core.CardData.CardEntity { Name = name, TypeLine = "Creature" };
        var tree = Majik.Core.CardText.Grammar.Engine.ReadLine<Majik.Core.Definitions.ActivatedAbilityDef>(
            $"{{0}}: {subjectAndEffect} until end of turn.", card, out _)!;
        var source = (Majik.Core.Cards.Permanent)Majik.Core.Definitions.DefinitionBuild.Build(
            Majik.Core.Definitions.CardDefinition.Creature(name, "{1}", 2, 9).WithAbility(tree).Build(), game.Alice);
        game.Place(game.Alice, source);
        source.ClearSummoningSickness();
        return source;
    }

    private static async Task Activate(Majik.TestSupport.TestGame game, Majik.Core.Cards.Permanent source) =>
        Assert.True(await game.ActivateAsync(game.Alice, source.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single()));

    private static Majik.Core.Cards.Permanent Body(Majik.TestSupport.TestGame game, string name, string cost = "{1}", int power = 2, int toughness = 9) =>
        game.Place(game.Alice, new Majik.Core.Cards.Creature(name, cost, power, toughness));

    private static (int, int) Size(Majik.Core.Cards.Permanent p) => (p.GetEffectivePower(), p.GetEffectiveToughness());

    [Fact]
    public async Task ACreatureOfBothGroups_IsAffectedOnce_CR611_2c()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var source = Activator(game, "Probe", "Red creatures and white creatures you control get +1/+1");
        var both = Body(game, "Both", "{R}{W}");
        var red = Body(game, "Red", "{R}");
        var green = Body(game, "Green", "{G}");

        await Activate(game, source);
        await game.ResolveAsync();

        Size(both).Should().Be((3, 10), "a red and white creature is one object the union holds");
        Size(red).Should().Be((3, 10));
        Size(green).Should().Be((2, 9));
    }

    [Fact]
    public async Task ACardTypeAndASubtypePickOneUnionOfControlledPermanents_CR611_2c()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var source = Activator(game, "Probe", "Creatures and Vehicles you control get +1/+1 and gain trample");
        var creature = Body(game, "Creature");
        var overlap = Body(game, "Creature Vehicle");
        overlap.AddCardType(Majik.Core.Cards.Types.CardType.Artifact);
        overlap.AddSubtype(Majik.Core.Cards.Types.CardSubtype.Vehicle);
        var vehicle = (Majik.Core.Cards.Permanent)game.Place(game.Alice, "Smuggler's Copter");
        var opposingVehicle = (Majik.Core.Cards.Permanent)game.Place(game.Bob, "Smuggler's Copter");
        var unrelated = game.Place(game.Alice, new Majik.Core.Cards.Artifact("Unrelated", "{1}"));

        await Activate(game, source);
        await game.ResolveAsync();

        creature.HasEffectiveKeyword("Trample").Should().BeTrue();
        overlap.HasEffectiveKeyword("Trample").Should().BeTrue();
        Size(overlap).Should().Be((3, 10), "an object in both groups is affected once");
        vehicle.HasEffectiveKeyword("Trample").Should().BeTrue();
        opposingVehicle.HasEffectiveKeyword("Trample").Should().BeFalse();
        unrelated.HasEffectiveKeyword("Trample").Should().BeFalse();
    }

    [Fact]
    public async Task ASizeGroup_IsFixedOnce_ForEveryChangeMadeToIt_CR611_2c()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var source = Activator(game, "Probe", "Each 1/1 creature you control gets +1/+1 and gains trample");
        var small = Body(game, "Small", power: 1, toughness: 1);

        await Activate(game, source);
        await game.ResolveAsync();

        Size(small).Should().Be((2, 2));
        small.HasEffectiveKeyword("Trample").Should().BeTrue("it was a 1/1 as the ability resolved, and is in the group for both changes");
    }

    [Fact]
    public async Task ABlockedCreature_StaysBlocked_WhenItsBlockerHasLeft_CR509_1h()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var source = Activator(game, "Probe", "Each blocked creature gets +1/+0");
        var blocked = Body(game, "Blocked");
        var unblocked = Body(game, "Unblocked");
        var blocker = game.Place(game.Bob, new Majik.Core.Cards.Creature("Blocker", "{1}", 1, 1));
        Majik.TestSupport.LiveAttack.Declare(game.Alice, game.Bob, blocked, unblocked);
        Majik.TestSupport.LiveAttack.Block(blocker, blocked);
        game.Services.Zones.MoveCard(blocker, Majik.Core.Zones.ZoneType.Battlefield, Majik.Core.Zones.ZoneType.Graveyard, game.Bob);

        await Activate(game, source);
        await game.ResolveAsync();

        Size(blocked).Should().Be((3, 9));
        Size(unblocked).Should().Be((2, 9));
    }

    [Fact]
    public async Task NamesakesOfASourceThatLeft_AreFoundByItsLastName_AndItsReturnIsAnotherCreature_CR608_2h_CR400_7()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var source = Activator(game, "Twin", "This creature and each other creature with the same name as it get +3/+3");
        var twin = Body(game, "Twin");
        var stranger = Body(game, "Stranger");
        await Activate(game, source);
        var zones = game.Services.Zones;
        zones.MoveCard(source, Majik.Core.Zones.ZoneType.Battlefield, Majik.Core.Zones.ZoneType.Exile, game.Alice);
        zones.MoveCard(source, Majik.Core.Zones.ZoneType.Exile, Majik.Core.Zones.ZoneType.Battlefield, game.Alice);

        await game.ResolveAsync();

        Size(twin).Should().Be((5, 12));
        Size(source).Should().Be((5, 12), "the returned card is a new creature with that name, affected once as one of the others");
        Size(stranger).Should().Be((2, 9));
    }

    [Fact]
    public async Task ANamedGroup_HoldsNoNamelessCreature_CR201_2a()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var source = Activator(game, "Twin", "Creatures you control named Twin get +1/+0");
        var twin = Body(game, "Twin");
        var hidden = Body(game, "Twin");
        hidden.MarkFaceDown(); // CR 708.2a
        hidden.GetEffectiveName().Should().BeEmpty();
        var before = Size(hidden);

        await Activate(game, source);
        await game.ResolveAsync();

        Size(twin).Should().Be((3, 9));
        Size(hidden).Should().Be(before, "a face-down creature has no name (CR 708.2a)");
    }

    [Fact]
    public async Task AnEnchantedGroup_AndACounterGroup_HoldWhatHasThem_CR303_4_CR122()
    {
        using var scene = new Scene();
        var game = scene.Game;
        game.SetTurn(game.Alice);
        var enchanted = Activator(game, "Probe", "Enchanted creatures you control gain flying");
        var counted = Activator(game, "Other probe", "Each creature you control with a +1/+1 counter on it gains trample");
        var host = Body(game, "Host");
        var bare = Body(game, "Bare");
        var aura = (Majik.Core.Cards.Permanent)game.Place(game.Alice, "Holy Strength");
        aura.AttachTo(host);
        Majik.Core.Services.CountersService.Add(bare, Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);

        await Activate(game, enchanted);
        await game.ResolveAsync();
        await Activate(game, counted);
        await game.ResolveAsync();

        (host.HasEffectiveKeyword("Flying"), bare.HasEffectiveKeyword("Flying")).Should().Be((true, false));
        (host.HasEffectiveKeyword("Trample"), bare.HasEffectiveKeyword("Trample")).Should().Be((false, true));
    }

    [Fact]
    public Task Each_IsFixedOnResolution_ACreatureThatEntersLaterIsNotAffected_CR611_2c() =>
        NodeCells.Under(new AffectedGroupProof(), Variant.LateEntrant);

    [Fact]
    public Task EachPumpAndGrant_IsFixedOnResolution_ACreatureThatEntersLaterIsNotAffected_CR611_2c() =>
        NodeCells.Under(new PumpAndGrantEffectProof(), Variant.LateEntrant);

    [Fact]
    public Task Target_DoesNotAffectATargetThatIsIllegalOnResolution_CR608_2b() =>
        NodeCells.Under(new AffectedTargetProof(), Variant.TargetLeaves);

    [Fact]
    public Task YouControl_OfAGroup_IsTheControllerOfTheAbility_CR109_5() =>
        NodeCells.Under(new AffectedGroupProof(), Variant.ControlChange);

    [Fact]
    public Task YouControl_OfATargetPhrase_IsTheControllerOfTheAbility_CR109_5() =>
        NodeCells.Under(new TargetPhraseProof(), Variant.ControlChange);

    [Fact]
    public Task SacrificeAPermanent_IsOfWhatTheControllerOfTheAbilityControls_CR701_21a() =>
        NodeCells.Under(new SacrificeCostProof(), Variant.ControlChange);
}
