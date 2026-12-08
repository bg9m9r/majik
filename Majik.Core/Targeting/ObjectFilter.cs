using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.ValueObjects;

namespace Majik.Core.Targeting;

/// <summary>
/// #4584 — a description of objects by their characteristics, as data: a small
/// expression tree ("other Merfolk creatures you control" is
/// <c>Is(Creature) &amp; Is(Merfolk) &amp; YouControl &amp; Other</c>). It
/// is evaluated against a characteristics view, so inside the layer engine it
/// reads the characteristics as the layers applied so far leave them
/// (CR 613.6, 613.8). Which zone is looked in is the selector's
/// (<see cref="Selector.Permanents"/>, <see cref="Selector.CardsIn"/>).
/// </summary>
public abstract record ObjectFilter
{
    private protected ObjectFilter() { }

    /// <param name="scope">The view, the effect's source and "you".</param>
    /// <param name="obj">The object asked about.</param>
    /// <param name="now">Its characteristics in the view.</param>
    public abstract bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now);

    /// <summary>Every object.</summary>
    public static ObjectFilter Any { get; } = new AnyObject();

    public static ObjectFilter Is(CardType type) => new HasCardType(type);

    public static ObjectFilter Is(CardSubtype subtype) => new HasCardSubtype(subtype);

    public static ObjectFilter Is(CardSupertype supertype) => new HasCardSupertype(supertype);

    public static ObjectFilter Is(ManaColor color) => new HasColor(color);

    /// <summary>"With flying".</summary>
    public static ObjectFilter HasKeyword(string keyword) => new WithKeyword(keyword);

    /// <summary>"You control": the object's controller is the effect's.</summary>
    public static ObjectFilter YouControl { get; } = new ControlledByYou();

    /// <summary>"An opponent controls".</summary>
    public static ObjectFilter OpponentControls { get; } = new Not(new ControlledByYou());

    /// <summary>"Other": not the effect's source.</summary>
    public static ObjectFilter Other { get; } = new NotTheSource();

    public static ObjectFilter operator &(ObjectFilter a, ObjectFilter b) => new And(a, b);

    public static ObjectFilter operator |(ObjectFilter a, ObjectFilter b) => new Or(a, b);

    public static ObjectFilter operator !(ObjectFilter a) => new Not(a);

    private sealed record AnyObject : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => true;
    }

    private sealed record HasCardType(CardType Type) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Types.Contains(Type);
    }

    private sealed record HasCardSubtype(CardSubtype Subtype) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Subtypes.Contains(Subtype);
    }

    private sealed record HasCardSupertype(CardSupertype Supertype) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Supertypes.Contains(Supertype);
    }

    private sealed record HasColor(ManaColor Color) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Colors.Contains(Color);
    }

    private sealed record WithKeyword(string Keyword) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.HasKeyword(Keyword);
    }

    private sealed record ControlledByYou : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Controller == scope.You;
    }

    private sealed record NotTheSource : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Ref != scope.Source;
    }

    private sealed record And(ObjectFilter A, ObjectFilter B) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            A.Matches(scope, obj, now) && B.Matches(scope, obj, now);
    }

    private sealed record Or(ObjectFilter A, ObjectFilter B) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            A.Matches(scope, obj, now) || B.Matches(scope, obj, now);
    }

    private sealed record Not(ObjectFilter A) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => !A.Matches(scope, obj, now);
    }
}
