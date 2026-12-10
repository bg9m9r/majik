using Majik.Core.Layers;

namespace Majik.Core.Definitions;

/// <summary>
/// One instruction of a spell or ability, as the printed words say it. The
/// behaviour is a member of the record, as in every closed data hierarchy of the
/// engine (<see cref="Layers.Quantity.Evaluate"/>, <see cref="Targeting.Selector.Select"/>):
/// the compiler holds each leaf to exactly one, and no file lists them. An effect
/// reads the game only through its <see cref="EffectContext"/> and changes it only
/// through the action API (<c>Fx</c> and the effect constructors).
/// </summary>
public abstract partial record EffectDef : IDefinitionData
{
    private protected EffectDef() { }

    /// <summary>"Gets +p/+t until end of turn."</summary>
    public static EffectDef Pump(Affected who, QuantityDef power, QuantityDef toughness) =>
        new ModifyPt(who, power, toughness, Layers.DurationDef.UntilEndOfTurn);

    /// <summary>"Gains [keywords] until end of turn", in the order given.</summary>
    public static EffectDef Grant(Affected who, params string[] keywords) =>
        new GrantKeywords(who, new Seq<AbilityDef.Keyword>(keywords.Select(name => new AbilityDef.Keyword(name))),
            Layers.DurationDef.UntilEndOfTurn);

    /// <summary>Do what the instruction says, as it resolves.</summary>
    internal abstract ValueTask Resolve(EffectContext context);

    /// <summary>The links this reads (CR 607.2d).</summary>
    internal virtual IEnumerable<LinkDef> Links => [];

    /// <summary>What the bot is told the instruction is for, when it is asked to choose its target.</summary>
    internal virtual Cards.BotIntent Intent => Cards.BotIntent.None;
}
