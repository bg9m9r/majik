using Majik.Core.Targeting;

namespace Majik.Core.Layers;

// Summarize the expression once, when its definition is constructed. Repeated
// operands count each time they occur: a sum can use the same value twice.
internal readonly record struct ManaPoolRead(bool ReadsPool, long Constants)
{
    private static ManaPoolRead Number(long value) => new(false, Math.Abs(value));
    private static ManaPoolRead Upper(int max) => max == int.MaxValue ? default : Number(max);
    public static ManaPoolRead operator +(ManaPoolRead a, ManaPoolRead b) =>
        new(a.ReadsPool || b.ReadsPool, checked(a.Constants + b.Constants));

    internal static ManaPoolRead Of(object? expression) => expression switch
    {
        ContinuousEffectDef d => d.Parts.Aggregate(Of(d.Affects), (sum, p) => sum + Of(p)),
        SourceSelector s => Of(s.Filter),
        AttachedToSelector s => Of(s.Filter),
        ZoneSelector s => Of(s.Filter),
        ObjectFilter.UnspentManaBelow f => Of(f.Amount) + Of(f.Relative) + Number(f.Threshold),
        ObjectFilter.DevotionBelow f => Number(f.Threshold),
        ObjectFilter.SourceCounters f => Number(f.Min) + Upper(f.Max),
        ObjectFilter.YouControlOne f => Of(f.Matching),
        ObjectFilter.WithAttached f => Of(f.Attachment),
        ObjectFilter.And f => Of(f.A) + Of(f.B),
        ObjectFilter.Or f => Of(f.A) + Of(f.B),
        ObjectFilter.Not f => Of(f.A),
        LayerPart.PtCda p => Of(p.Formula),
        LayerPart.PtSet p => Of(p.Formula),
        LayerPart.PtModify p => Of(p.Delta),
        PtFormula p => Of(p.Power) + Of(p.Toughness),
        LayerPart.Abilities p when p.Change is AbilityChange.AddAbilities add =>
            add.Added.Aggregate(default(ManaPoolRead), (sum, a) => sum + Of(a)),
        LayerPart.Copy p => Of(p.Spec),
        CopySpec s => Number(s.Values.Power ?? 0) + Number(s.Values.Toughness ?? 0)
            + Number(s.BackFaceLoyalty ?? 0) + Number(ValueObjects.ManaCost.Parse(s.Values.ManaCost).TotalValue)
            + Number(s.KeywordValues.Sum(k => Math.Abs((long)k.Value)))
            + s.Values.Abilities.Aggregate(default(ManaPoolRead), (sum, a) => sum + Of(a.Def)),
        AbilityDef.Keyword k => Number(k.Value ?? 0),
        AbilityDef.Static s => s.Effect.ManaRead,
        Quantity.Sum q => Of(q.A) + Of(q.B),
        Quantity.Negated q => Of(q.A),
        Quantity.CountOf q => Of(q.Selector),
        Quantity.CardTypesOf q => Of(q.Selector),
        Quantity.Constant q => Number(q.Value),
        Quantity.BandedByCounters q => q.Bands.Aggregate(default(ManaPoolRead),
            (sum, b) => sum + Number(b.Min) + Upper(b.Max) + Number(b.Value)),
        Quantity.UnspentMana => new(true, 0),
        _ => default
    };
}
