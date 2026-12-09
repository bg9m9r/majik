using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #5164 — CR 205.3d, 205.3m: only a creature or kindred object has creature
/// types. The type line is final once layer 4 has applied (CR 613.1d), so both
/// layer systems drop them there: the legacy service, which answers the game,
/// and the layer engine.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class CreatureTypesNeedACreatureTests
{
    private static readonly LayerPart NotACreature = new LayerPart.Type(TypeChange.Remove(types: [CardType.Creature]));

    private static LayerPart Adds(CardType[] types, params CardSubtype[] subtypes) =>
        new LayerPart.Type(TypeChange.Add(types: types, subtypes: subtypes));

    // ---- the layer engine, on data ----

    [Fact]
    public void Rule205_3d_APermanentThatStopsBeingACreature_LosesOnlyItsCreatureTypes()
    {
        var board = new LayerBoard();
        var arbor = board.Add(board.Alice, LayerBoard.Creature("Arbor", 1, 1, CardSubtype.Forest, CardSubtype.Dryad)
            with { Types = [CardType.Land, CardType.Creature] });
        board.ResolveOn(board.Alice, arbor, NotACreature);

        board.Compute()[arbor].Subtypes.Should().BeEquivalentTo([CardSubtype.Forest]);
    }

    [Fact]
    public void Rule205_3m_AKindredPermanentThatIsNoCreature_KeepsItsCreatureTypes()
    {
        var board = new LayerBoard();
        var kindred = board.Add(board.Alice, LayerBoard.Creature("Kindred", 1, 1, CardSubtype.Goblin)
            with { Types = [CardType.Kindred, CardType.Creature] });
        board.ResolveOn(board.Alice, kindred, NotACreature);

        board.Compute()[kindred].Subtypes.Should().BeEquivalentTo([CardSubtype.Goblin]);
    }

    /// <summary>CR 613.1d — the whole of layer 4 decides: a type added before the
    /// effect that makes the object a creature stays.</summary>
    [Fact]
    public void Rule613_1d_ACreatureTypeAddedBeforeTheAnimation_Stays()
    {
        var board = new LayerBoard();
        var land = board.Add(board.Alice, LayerBoard.Basic(CardSubtype.Forest));
        board.ResolveOn(board.Alice, land, Adds([], CardSubtype.Goblin));
        board.ResolveOn(board.Alice, land, Adds([CardType.Creature], CardSubtype.Elemental));

        board.Compute()[land].Subtypes.Should()
            .BeEquivalentTo([CardSubtype.Forest, CardSubtype.Goblin, CardSubtype.Elemental]);
    }

    [Fact]
    public void Rule205_3d_ANoncreatureCannotGainACreatureType()
    {
        var board = new LayerBoard();
        var land = board.Add(board.Alice, LayerBoard.Basic(CardSubtype.Forest));
        board.ResolveOn(board.Alice, land, Adds([], CardSubtype.Goblin));

        board.Compute()[land].Subtypes.Should().BeEquivalentTo([CardSubtype.Forest]);
    }

    // ---- the legacy service and the engine's view of a real game ----

    [Fact]
    public void Rule205_3d_CreatureTypesGoWithTheCreatureType_AndComeBackWithIt()
    {
        using var game = new TestGame();
        var god = game.Place(game.Alice, God(CardType.Enchantment));
        var strip = TypeEffects.NotACreature(god);

        using (game.Game.EnterScope()) game.Services.Effects.Register(strip);
        Subtypes(game, god).Should().BeEmpty("it is not a creature");

        using (game.Game.EnterScope()) game.Services.Effects.Unregister(strip);
        Subtypes(game, god).Should().BeEquivalentTo([CardSubtype.God]);
    }

    [Fact]
    public void Rule205_3m_AKindredCardThatStopsBeingACreature_StaysItsCreatureType()
    {
        using var game = new TestGame();
        var god = game.Place(game.Alice, God(CardType.Kindred));

        using (game.Game.EnterScope()) game.Services.Effects.Register(TypeEffects.NotACreature(god));

        Subtypes(game, god).Should().BeEquivalentTo([CardSubtype.God]);
    }

    /// <summary>CR 702.73a with 205.3d — changeling's creature types are the
    /// object's only while it is a creature (or kindred).</summary>
    [Fact]
    public void Rule702_73a_AChangelingThatIsNoCreature_HasNoCreatureTypes()
    {
        using var game = new TestGame();
        var changeling = (Permanent)game.Place(game.Alice, "Mutable Explorer");

        using (game.Game.EnterScope()) game.Services.Effects.Register(TypeEffects.NotACreature(changeling));

        Subtypes(game, changeling).Should().BeEmpty();
    }

    /// <summary>An animated land that reverts (CR 611.2a): the subtype the
    /// animation gave goes with it, and one added by another effect does too.</summary>
    [Fact]
    public void Rule205_3d_ALandHasACreatureTypeOnlyWhileItIsAnimated()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Forest");
        var animation = TypeEffects.Animation(land, [CardSubtype.Elemental]);

        using (game.Game.EnterScope())
        {
            game.Services.Effects.Register(TypeEffects.AddSubtype(land, CardSubtype.Goblin));
            game.Services.Effects.Register(animation);
        }
        Subtypes(game, land).Should().Contain([CardSubtype.Forest, CardSubtype.Elemental, CardSubtype.Goblin]);

        using (game.Game.EnterScope()) game.Services.Effects.Unregister(animation);
        Subtypes(game, land).Should().BeEquivalentTo([CardSubtype.Forest]);
    }

    private static Creature God(CardType also)
    {
        var god = new Creature("God-Test", "{1}{W}{W}", 5, 5, subtypes: [CardSubtype.God]);
        god.AddCardType(also);
        return god;
    }

    /// <summary>The subtypes both systems give, by both of the legacy reads: the
    /// layers 1-4 pass and the full one.</summary>
    private static IReadOnlyCollection<CardSubtype> Subtypes(TestGame game, Permanent permanent)
    {
        using var scope = game.Game.EnterScope();
        var typeLine = CurrentTypes.Subtypes(permanent).ToArray();
        game.Services.Effects.Compute(permanent).Subtypes.Should().BeEquivalentTo(typeLine, "the full pass");
        LegacyBoard.Capture(game.Game).Compute()[permanent.Ref].Subtypes.Should().BeEquivalentTo(typeLine, "the layer engine");
        return typeLine;
    }
}
