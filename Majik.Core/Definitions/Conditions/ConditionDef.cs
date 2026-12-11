using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>A condition printed on a card, as data: what an "if" or a Case's "To solve" asks
/// (CR 603.4, 719.3a). It reads the game as it is when asked.</summary>
public abstract record ConditionDef : IDefinitionData
{
    private ConditionDef() { }

    internal abstract bool Holds(Permanent source, Player you);

    /// <summary>"You control three or more artifacts."</summary>
    public sealed record YouControlAtLeast(int Count, ObjectFilter Filter) : ConditionDef
    {
        internal override bool Holds(Permanent source, Player you)
        {
            var scope = new LiveScope(source, you, source.ActiveEffects);
            return scope.Players
                .SelectMany(player => player.Zones.Battlefield.GetCards().OfType<Permanent>())
                .Count(p => ReferenceEquals(p.Controller, you) && LiveDefinition.Matches(Filter, scope, p)) >= Count;
        }
    }
}
