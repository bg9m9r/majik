using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4589 — the engine's type and colour effects are data. The legacy service,
/// which still answers the game, applies the same changes to its own working set
/// (<c>LiveDefinition</c>), so the two applications are held to each other here
/// until the switch (6.10, #4592). The filters are compared in
/// <see cref="PtEffectsAsDataTests"/>.
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class TypeAndColorEffectsAsDataTests
{
    private static readonly TypeChange[] TypeChanges =
    [
        TypeChange.Add(types: [CardType.Artifact], subtypes: [CardSubtype.Elf], supertypes: [CardSupertype.Snow]),
        TypeChange.Remove(types: [CardType.Creature], subtypes: [CardSubtype.Forest], supertypes: [CardSupertype.Legendary]),
        TypeChange.SetLandTypes(CardSubtype.Mountain),
        TypeChange.Remove(subtypes: CreatureTypes.AllSubtypes),
    ];

    private static readonly ColorChange[] ColorChanges =
    [
        ColorChange.Set(ManaColor.Blue),
        ColorChange.Set(),
        ColorChange.Add(ManaColor.Blue, ManaColor.Green),
    ];

    /// <summary>A land creature with a supertype, a creature type, a land type
    /// and a colour: every change has something to change.</summary>
    private static readonly ObjectCharacteristics Row = ObjectCharacteristics.Blank with
    {
        Types = [CardType.Land, CardType.Creature],
        Subtypes = [CardSubtype.Forest, CardSubtype.Dryad],
        Supertypes = [CardSupertype.Legendary],
        Colors = [ManaColor.Green],
    };

    [Fact]
    public void EveryTypeAndColourChange_DoesTheSameToTheWorkingSetAsToTheRow()
    {
        foreach (var change in TypeChanges)
        {
            var chars = WorkingSet(Row);
            LiveDefinition.Apply(change, chars);
            Same(chars, change.Apply(Row), change);
        }
        foreach (var change in ColorChanges)
        {
            var chars = WorkingSet(Row);
            LiveDefinition.Apply(change, chars);
            Same(chars, change.Apply(Row), change);
        }

        static void Same(PermanentCharacteristics chars, ObjectCharacteristics row, object change)
        {
            chars.Types.Should().BeEquivalentTo(row.Types, change.ToString());
            chars.Subtypes.Should().BeEquivalentTo(row.Subtypes, change.ToString());
            chars.Supertypes.Should().BeEquivalentTo(row.Supertypes, change.ToString());
            chars.Colors.Should().BeEquivalentTo(row.Colors, change.ToString());
        }
    }

    /// <summary>A kind added without a case above is not held to anything.</summary>
    [Fact]
    public void EveryKindOfTypeAndColourChange_IsComparedAbove()
    {
        var seen = TypeChanges.Select(c => c.GetType()).Concat(ColorChanges.Select(c => c.GetType())).ToHashSet();

        Kinds(typeof(TypeChange)).Concat(Kinds(typeof(ColorChange))).Should().BeSubsetOf(seen);

        static IEnumerable<Type> Kinds(Type closed) =>
            closed.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Where(t => t.IsSubclassOf(closed));
    }

    /// <summary>CR 702.73a, 205.1a — "loses all creature types" takes the ones
    /// changeling defines, which apply first in layer 4 (CR 613.3).</summary>
    [Fact]
    public void Rule702_73_AChangelingLosesEveryCreatureType()
    {
        using var game = new TestGame();
        var changeling = (Permanent)game.Place(game.Alice, "Mutable Explorer");
        CurrentTypes.HasSubtype(changeling, CardSubtype.Goblin).Should().BeTrue("changeling");

        using var scope = game.Game.EnterScope();
        game.Services.Effects.Register(TypeEffects.LoseAllCreatureTypesUntilEndOfTurn(changeling));

        CurrentTypes.Subtypes(changeling).Should().NotContain(s => CreatureTypes.IsCreatureType(s));
        var view = LegacyBoard.Capture(game.Game).Compute();
        view[changeling.Ref].Subtypes.Should().NotContain(s => CreatureTypes.IsCreatureType(s));
    }

    /// <summary>The next type or colour effect of the engine is data: no class of
    /// the engine's own is in layer 4 or 5. A card factory's own classes are
    /// ported by step 6.9 (#4591).</summary>
    [Fact]
    public void NoEngineClass_IsATypeOrColourEffect()
    {
        var declares = new Regex(@"override\s+Layer\s+Layer\b[^;{]*(=>|\{)[^;]*Layer\.(Type|Color)\b");
        var offenders = Ratchet.Working.Files("Majik.Core")
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !f.Contains("/CardData/Factories/", StringComparison.Ordinal))
            .Where(f => declares.IsMatch(Ratchet.Working.Read(f) ?? string.Empty))
            .ToList();

        offenders.Should().BeEmpty("write the effect with TypeEffects or ColorEffects, which make data the layer engine reads");
        declares.IsMatch("public override Layer Layer => Layer.Type;").Should().BeTrue("the scan finds one");
        declares.IsMatch("public override Layer Layer => Layer.Color;").Should().BeTrue("the scan finds one");
    }

    private static PermanentCharacteristics WorkingSet(ObjectCharacteristics row)
    {
        var chars = new PermanentCharacteristics();
        chars.Types.UnionWith(row.Types);
        chars.Subtypes.UnionWith(row.Subtypes);
        chars.Supertypes.UnionWith(row.Supertypes);
        chars.Colors.UnionWith(row.Colors);
        return chars;
    }
}
