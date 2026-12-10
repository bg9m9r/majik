using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Layers;

namespace Majik.Core.CardData.Factories;

/// <summary>Rule 709.5. Both doors start locked on an uncast Room.</summary>
[CardName("Bottomless Pool // Locker Room")]
public static class BottomlessPoolFactory
{
    public static Seq<Seq<AbilityDef>> FaceFrames { get; } = Seq.Of(
        Seq.Of<AbilityDef>(new UnlockBounceDef(0)), Seq.Of<AbilityDef>(new CombatHitDrawDef(1)));

    public static Enchantment Create(Players.Player owner) => Create(new CardBuildContext(owner,
        EmbeddedCardRepository.Shared.GetByName("Bottomless Pool // Locker Room"),
        owner.Game?.Services ?? Game.GameBuilder.BuildDetached().Services));

    public static Enchantment Create(CardBuildContext context)
    {
        var print = context.Entity!.Print;
        var face = print.Faces[0].Printed;
        var room = new Enchantment(print.Name, face.ManaCost, face.Supertypes, face.Subtypes);
        room.SetOwner(context.Owner);
        room.SetController(context.Owner);
        room.PrintedDefinition = print;
        for (var ordinal = 0; ordinal < print.Faces.Count; ordinal++)
            DefinitionBuild.MaterializeFace(print, print.Faces[ordinal],
                new FrameBuildContext(room, context, ordinal), context.Owner, markers: true);
        return room;
    }
}
