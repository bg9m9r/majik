using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>A condition printed on a card, as data: what an "if" or a Case's "To solve" asks
/// (CR 603.4, 719.3a). It reads the game as it is when asked. A condition about a number compares a
/// <see cref="Quantity"/>, read by <see cref="LiveDefinition"/>: it counts nothing itself.</summary>
public abstract record ConditionDef : IDefinitionData
{
    private ConditionDef() { }

    internal abstract bool Holds(Permanent source, Player you);

    /// <summary>CR 702.179e. “You have max speed.”</summary>
    public sealed record MaxSpeed : ConditionDef
    {
        internal override bool Holds(Permanent source, Player you) => you.HasMaxSpeed;
    }

    /// <summary>"You control three or more artifacts."</summary>
    public sealed record YouControlAtLeast(int Count, ObjectFilter Filter) : ConditionDef
    {
        internal override bool Holds(Permanent source, Player you)
        {
            var controlled = Quantity.Count(Selector.Permanents(ObjectFilter.YouControl & Filter));
            return LiveDefinition.Evaluate(controlled, new LiveScope(source, you, source.ActiveEffects)) >= Count;
        }
    }
}
