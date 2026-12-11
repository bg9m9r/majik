using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Factories;

[CardName("Drana, Kalastria Bloodchief")]
public static partial class DranaKalastriaBloodchiefDefinition
{
    public const string Name = "Drana, Kalastria Bloodchief";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(Name, "{3}{B}{B}", 4, 4)
        .WithSupertype(CardSupertype.Legendary)
        .WithSubtypes(CardSubtype.Vampire, CardSubtype.Shaman)
        .WithKeyword("Flying")
        .Activated(static c => c.Mana("{X}{B}{B}"), static t => t.Target("target creature"),
            new EffectDef.Sequence(Seq.Of(
                // The two subjects share the announced X (CR 107.3a, 608.2c).
                EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(0), new QuantityDef.Negated(QuantityDef.AnnouncedX)),
                EffectDef.Pump(new Affected.ThisObject("Drana"), QuantityDef.AnnouncedX, QuantityDef.Of(0)))));
}
