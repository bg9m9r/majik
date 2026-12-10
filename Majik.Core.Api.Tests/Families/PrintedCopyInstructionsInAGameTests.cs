using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Keywords;
using Majik.Core.CardData.Factories;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

public sealed class PrintedCopyInstructionsInAGameTests
{
    [Fact]
    public async Task CopyingReliquaryTowerRemovesTheCopiersHandSizeLimit()
    {
        using var game = new TestGame();
        var tower = game.Place(game.Bob, "Reliquary Tower");
        var stage = game.Place(game.Alice, "Thespian's Stage");
        var ability = stage.Abilities.OfType<ActivatedAbility>().Single();
        game.AddMana(game.Alice, "2");
        (await game.ActivateAsync(game.Alice, ability, tower)).Should().BeTrue();
        await game.ResolveAsync();
        ((Permanent)stage).GetEffectiveName().Should().Be("Reliquary Tower");
        Majik.Core.Rules.MaximumHandSize.For(game.Alice, game.Players).Should().BeNull();
    }

    [Fact]
    public async Task TransformingACopiedIncubatorChangesWhatItsDescendantCopies()
    {
        using var game = new TestGame();
        var original = TokenFactory.CreatePredefined(PredefinedToken.Incubator, game.Bob).Single();
        var copy = TokenFactory.CreateCopies(original, game.Alice, except: new CopyExceptions(AddKeywords: ["Haste"])).Single();
        copy.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 1);
        game.AddMana(game.Alice, "2");
        (await game.ActivateAsync(game.Alice, copy.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();

        copy.GetEffectiveName().Should().Be("Phyrexian Token");
        CurrentTypes.HasType(copy, CardType.Creature).Should().BeTrue();
        copy.GetEffectivePower().Should().Be(1);
        copy.Abilities.OfType<ActivatedAbility>().Should().BeEmpty();
        var descendant = TokenFactory.CreateCopies(copy, game.Bob).Single();
        descendant.UpBackFace.Should().NotBeNull();
        descendant.GetEffectiveName().Should().Be(copy.GetEffectiveName());
        descendant.HasEffectiveKeyword("Haste").Should().BeTrue();
        descendant.MdfcState!.Transform();
        descendant.GetEffectiveName().Should().Be(original.GetEffectiveName());
        descendant.HasEffectiveKeyword("Haste").Should().BeTrue();
        descendant.Abilities.OfType<ActivatedAbility>().Should().ContainSingle();
        original.UpBackFace.Should().BeNull();
    }

    [Fact]
    public void TheObjectBeingCopiedDeterminesWhetherItsTokenHasTwoFaces()
    {
        using var game = new TestGame();
        var incubator = TokenFactory.CreatePredefined(PredefinedToken.Incubator, game.Alice).Single();
        var artifact = (Permanent)game.Place(game.Bob, "Mind Stone");
        CopyEffects.RegisterCopy(game.Services.Effects, artifact, incubator);
        TokenFactory.CreateCopies(artifact, game.Alice).Single().MdfcState.Should().BeNull();

        var treasure = TokenFactory.CreatePredefined(PredefinedToken.Treasure, game.Bob).Single();
        CopyEffects.RegisterCopy(game.Services.Effects, incubator, treasure);
        var token = TokenFactory.CreateCopies(incubator, game.Bob).Single();
        token.MdfcState.Should().NotBeNull();
        token.MdfcState!.Transform();
        token.GetEffectiveName().Should().Be(treasure.GetEffectiveName());
        token.Abilities.OfType<IManaAbility>().Should().HaveCount(treasure.Abilities.OfType<IManaAbility>().Count());
    }

    [Theory]
    [InlineData("Sacred Cat", "Embalm", "W", ManaColor.White, 1)]
    [InlineData("Proven Combatant", "Eternalize", "4UU", ManaColor.Black, 4)]
    public async Task GraveyardActivationCreatesACopiableZombie(string name, string keyword, string mana, ManaColor color, int power)
    {
        using var game = new TestGame();
        var card = (Permanent)game.Place(game.Alice, name);
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        CopyEffects.RegisterCopy(game.Services.Effects, card, bears);
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);
        game.AddMana(game.Alice, mana);
        (await game.ActivateAsync(game.Alice, ZoneKeywords.AbilityOf(card, keyword)!)).Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Exile);
        // The exiled card becomes a different permanent before the original ability resolves.
        game.Services.Zones.MoveCard(card, ZoneType.Exile, ZoneType.Battlefield);
        CopyEffects.RegisterCopy(game.Services.Effects, card, bears);
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        var next = TokenFactory.CreateCopies(token, game.Bob).Single();
        foreach (var copy in new Permanent[] { token, next })
        {
            var values = game.Services.Effects.Compute(copy);
            values.Name.Should().Be(name);
            values.ManaCost.Should().BeEmpty();
            values.Colors.Should().Equal(color);
            values.Subtypes.Should().Contain(CardSubtype.Zombie);
            copy.GetEffectivePower().Should().Be(power);
            copy.HasEffectiveKeyword("Lifelink").Should().Be(name == "Sacred Cat");
        }
    }

    [Fact]
    public async Task ScuteLandfallCopiesTheDepartedSevenSevenGargantuan()
    {
        using var game = new TestGame();
        var scute = game.Place(game.Bob, "Scute Swarm");
        for (var i = 0; i < 5; i++) game.Place(game.Alice, "Forest");
        game.Script(game.Alice).QueueFromPile(scute);
        var giant = (Creature)await game.EnterAsync(game.Alice, "Quicksilver Gargantuan");
        await game.EnterAsync(game.Alice, "Forest");
        giant.Counters.Add(Majik.Core.Counters.CounterType.PlusOnePlusOne, 2);
        giant.Power.Should().Be(9);
        game.Services.Zones.MoveCard(giant, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        token.GetEffectiveName().Should().Be("Scute Swarm");
        (token.Power, token.Toughness).Should().Be((7, 7));
        await game.EnterAsync(game.Alice, "Forest");
        await game.ResolveAsync();
        game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Where(c => c.IsToken)
            .Should().HaveCount(2).And.OnlyContain(c => c.Power == 7);
    }

    [Fact]
    public async Task VaultbornDeathCopiesTheObjectThatDiedAndTheArtifactTokenCannotReplaceItself()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Mountain", "Forest", "Island"]), new TestSeat());
        var tyrant = game.Place(game.Bob, "Vaultborn Tyrant");
        game.Script(game.Alice).QueueFromPile(tyrant);
        var giant = (Creature)await game.EnterAsync(game.Alice, "Quicksilver Gargantuan");
        await game.ResolveAsync();
        game.Services.Zones.MoveCard(giant, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        token.GetEffectiveName().Should().Be("Vaultborn Tyrant");
        (token.Power, token.Toughness).Should().Be((7, 7));
        CurrentTypes.HasType(token, CardType.Artifact).Should().BeTrue();
        game.Alice.LifeTotal.Should().Be(26, "both the Gargantuan and the token triggered on their own entry");
        game.Services.Zones.MoveCard(token, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    [Fact]
    public async Task PaidOffspringUsesTheDepartedParentsLastCopiableDefinition()
    {
        using var game = new TestGame();
        // Start with the paid Mouse spell on the stack. Its move, waiting trigger, copy effect,
        // departure and the offspring's activation all run in the same game.
        var mouse = (Creature)game.Place(game.Alice, "Manifold Mouse", ZoneType.Stack);
        ManifoldMouseFactory.BuildOffspringCost(mouse).Pay(game.Alice).Should().BeTrue();
        game.Services.Zones.MoveCard(mouse, ZoneType.Stack, ZoneType.Battlefield);
        var definition = CardDefinition.Creature("Unregistered parent", "{R}", 3, 3)
            .Activated(static costs => costs.Mana("{R}"), static _ => { },
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(3), QuantityDef.Of(0))).Build();
        var donor = game.Place(game.Bob, (Creature)DefinitionBuild.Build(definition, game.Bob));
        CopyEffects.RegisterCopy(game.Services.Effects, mouse, donor);
        var parentObject = mouse.Ref;
        game.Services.Zones.MoveCard(mouse, ZoneType.Battlefield, ZoneType.Graveyard);
        game.Services.Zones.MoveCard(mouse, ZoneType.Graveyard, ZoneType.Hand);
        var sim = Majik.Core.Simulation.GameStateCloner.Clone(game.Players);
        var alice = sim.PlayerFor(game.Alice);
        using (alice.Game!.EnterScope())
        {
            var simulatedMouse = (Permanent)sim.CardMap[mouse.InstanceId];
            var simulatedCopy = TokenFactory.CreateCopies(simulatedMouse, alice, sourceObject: parentObject).Single();
            simulatedCopy.Definition.Should().BeSameAs(definition);
            simulatedCopy.Abilities.OfType<ActivatedAbility>().Single().Source.Should().BeSameAs(simulatedCopy);
        }
        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        token.Definition.Should().BeSameAs(definition);
        (token.Power, token.Toughness).Should().Be((1, 1));
        game.AddMana(game.Alice, "R");
        (await game.ActivateAsync(game.Alice, token.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();
        (token.Power, donor.Power).Should().Be((4, 3));
    }
}
