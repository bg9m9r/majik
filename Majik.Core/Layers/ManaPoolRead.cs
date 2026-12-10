using Majik.Core.Targeting;

namespace Majik.Core.Layers;

// The leaves are the engine's actual quantity and comparison operands. Neither a card
// name nor an assertion about how often a loop ought to fire participates in the proof.
internal sealed record ManaPoolRead(Quantity.UnspentMana Amount, int? Threshold, Quantity.UnspentMana? Relative = null)
{
    internal static IEnumerable<ManaPoolRead> Of(object? expression) => expression switch
    {
        ContinuousEffectDef d => Of(d.Affects).Concat(d.Parts.SelectMany(p => Of(p))),
        SourceSelector s => Of(s.Filter),
        AttachedToSelector s => Of(s.Filter),
        ZoneSelector s => Of(s.Filter),
        ObjectFilter.UnspentManaBelow f => [new(f.Amount, f.Threshold, f.Relative)],
        ObjectFilter.YouControlOne f => Of(f.Matching),
        ObjectFilter.And f => Of(f.A).Concat(Of(f.B)),
        ObjectFilter.Or f => Of(f.A).Concat(Of(f.B)),
        ObjectFilter.Not f => Of(f.A),
        LayerPart.PtCda p => Of(p.Formula),
        LayerPart.PtSet p => Of(p.Formula),
        LayerPart.PtModify p => Of(p.Delta),
        PtFormula p => Of(p.Power).Concat(Of(p.Toughness)),
        Quantity.Sum q => Of(q.A).Concat(Of(q.B)),
        Quantity.Negated q => Of(q.A),
        Quantity.CountOf q => Of(q.Selector),
        Quantity.CardTypesOf q => Of(q.Selector),
        Quantity.UnspentMana q => [new(q, null)],
        _ => []
    };
}
