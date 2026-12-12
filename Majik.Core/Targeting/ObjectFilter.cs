using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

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

    /// <summary>The characteristics of <c>now</c> the answer depends on: with every one of
    /// them the same, the answer is the same. <see cref="LayerEngine"/> uses it to know that
    /// an effect which changes none of them cannot change what this filter picks (CR 613.8a).
    /// The source and "you" are not characteristics of the object asked about.</summary>
    internal abstract CharacteristicSet Reads { get; }

    /// <summary>Every object.</summary>
    public static ObjectFilter Any { get; } = new AnyObject();

    public static ObjectFilter Is(CardType type) => new HasCardType(type);

    public static ObjectFilter Is(CardSubtype subtype) => new HasCardSubtype(subtype);

    public static ObjectFilter Is(CardSupertype supertype) => new HasCardSupertype(supertype);

    public static ObjectFilter Is(ManaColor color) => new HasColor(color);

    /// <summary>"With flying".</summary>
    public static ObjectFilter HasKeyword(string keyword) => new WithKeyword(keyword);

    /// <summary>"With power 5 or greater" (CR 208.1): the object's power, through the layers, is at least <paramref name="value"/>.</summary>
    public static ObjectFilter PowerAtLeast(int value) => new PowerCompared(value, AtLeast: true);

    /// <summary>"With power 2 or less" (CR 208.1): the object's power, through the layers, is at most <paramref name="value"/>.</summary>
    public static ObjectFilter PowerAtMost(int value) => new PowerCompared(value, AtLeast: false);

    /// <summary>"You control": the object's controller is the effect's.</summary>
    public static ObjectFilter YouControl { get; } = new ControlledByYou();

    /// <summary>"An opponent controls".</summary>
    public static ObjectFilter OpponentControls { get; } = new Not(new ControlledByYou());

    /// <summary>"Other": not the effect's source.</summary>
    public static ObjectFilter Other { get; } = new NotTheSource();

    /// <summary>"Tokens" (CR 111.1).</summary>
    public static ObjectFilter Token { get; } = new IsAToken();

    /// <summary>The creature type linked to the source's own choice (CR 607.5a).</summary>
    public static ObjectFilter OfChosenCreatureType { get; } = new HasChosenCreatureType();

    /// <summary>The suspected designation (CR 701.60).</summary>
    public static ObjectFilter Suspected { get; } = new IsSuspected();

    /// <summary>"Tapped".</summary>
    public static ObjectFilter Tapped { get; } = new IsTappedNow();

    /// <summary>"Monstrous" (CR 701.37b).</summary>
    public static ObjectFilter Monstrous { get; } = new IsMonstrous();

    /// <summary>"Attacking" (CR 508.1k).</summary>
    public static ObjectFilter Attacking { get; } = new IsAttackingNow();

    /// <summary>"Blocked" (CR 509.1h): an attacking creature a creature was declared as a blocker for, whatever happened to that
    /// blocker since.</summary>
    public static ObjectFilter Blocked { get; } = new IsBlockedNow();

    /// <summary>"Named [name]": one of the object's names now is <paramref name="name"/> (CR 201.2a). An object with no name
    /// has no name in common with anything.</summary>
    public static ObjectFilter Named(string name) => new HasName(name);

    /// <summary>"With the same name as it", "it" being the effect's source: they have a name in common now (CR 201.2a), the
    /// source's last known one once it has left (CR 608.2h). A nameless object shares none.</summary>
    public static ObjectFilter SharesNameWithSource { get; } = new SharesTheSourcesName();

    /// <summary>"Equipped", "enchanted": something that matches <paramref name="attachment"/> is attached to the object
    /// (CR 301.5, 303.4).</summary>
    public static ObjectFilter HasAttached(ObjectFilter attachment) => new WithAttached(attachment);

    // CR 303.4b: an enchanted permanent has an Aura attached to it.
    internal static ObjectFilter Enchanted { get; } = HasAttached(Is(CardSubtype.Aura));

    /// <summary>"During your turn": the active player is the effect's controller.</summary>
    public static ObjectFilter DuringYourTurn { get; } = new InYourTurn();

    /// <summary>"… as long as you haven't cast a spell this turn" (CR 601).</summary>
    public static ObjectFilter YouHaveCastNoSpellThisTurn { get; } = new NoSpellCastByYouThisTurn();

    /// <summary>"Your" card of a zone with no controller ("in your graveyard"): you own it.</summary>
    public static ObjectFilter OwnedByYou { get; } = new OwnedByTheController();

    /// <summary>The source has from <paramref name="min"/> to <paramref name="max"/> counters of
    /// <paramref name="kind"/> (a level band, CR 711.2).</summary>
    public static ObjectFilter SourceHasCounters(CounterType kind, int min, int max = int.MaxValue) =>
        new SourceCounters(kind, min, max);

    /// <summary>The object has a counter of <paramref name="kind"/> on it, or any
    /// counter when no kind is given ("creatures you control with +1/+1 counters
    /// on them").</summary>
    public static ObjectFilter HasCounters(CounterType? kind = null) => new WithCounters(kind);

    /// <summary>The object the source is attached to ("equipped creature").</summary>
    public static ObjectFilter AttachedHost { get; } = new IsTheAttachedHost();

    /// <summary>"Shares a creature type with" the object the source is attached to.</summary>
    public static ObjectFilter SharesCreatureTypeWithAttachedHost { get; } = new SharesTypeWithHost();

    /// <summary>The effect's source is attached to something ("as long as this
    /// is an Aura", CR 702.103b).</summary>
    public static ObjectFilter SourceAttached { get; } = new SourceIsAttached();

    /// <summary>"As long as your devotion to [colours] is less than n" (CR 700.5):
    /// the mana symbols of those colours among the costs of the permanents you control.</summary>
    public static ObjectFilter YourDevotionBelow(int threshold, params ManaColor[] colors) =>
        new DevotionBelow(threshold, [.. colors]);

    /// <summary>True while you control a permanent that matches
    /// <paramref name="matching"/> ("as long as you control a Forest"), whatever
    /// object is asked about: a condition on the effect's source.</summary>
    public static ObjectFilter YouControlA(ObjectFilter matching) => new YouControlOne(matching);

    /// <summary>The objects attached to the source ("for each Aura attached to
    /// it", CR 303.4, 301.5).</summary>
    public static ObjectFilter AttachedToSource { get; } = new IsAttachedToTheSource();

    public static ObjectFilter operator &(ObjectFilter a, ObjectFilter b) => new And(a, b);

    public static ObjectFilter operator |(ObjectFilter a, ObjectFilter b) => new Or(a, b);

    public static ObjectFilter operator !(ObjectFilter a) => new Not(a);

    internal sealed record AnyObject : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => true;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record HasCardType(CardType Type) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Types.Contains(Type);
        internal override CharacteristicSet Reads => CharacteristicSet.Types;
    }

    internal sealed record HasChosenCreatureType : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            scope.View.Board.IndexOf(scope.Source) is var index and >= 0
            && scope.View.Board.Objects[index].ChosenCreatureType is { } type && now.Subtypes.Contains(type);
        internal override CharacteristicSet Reads => CharacteristicSet.Subtypes;
    }

    internal sealed record IsSuspected : ObjectFilter
    {
        internal static NotSupportedException Unsupported() =>
            new("A filter that requires the suspected designation is unsupported (CR 701.60, #5560).");

        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => throw Unsupported();
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record HasCardSubtype(CardSubtype Subtype) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Subtypes.Contains(Subtype);
        internal override CharacteristicSet Reads => CharacteristicSet.Subtypes;
    }

    internal sealed record HasCardSupertype(CardSupertype Supertype) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Supertypes.Contains(Supertype);
        internal override CharacteristicSet Reads => CharacteristicSet.Supertypes;
    }

    internal sealed record HasColor(ManaColor Color) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Colors.Contains(Color);
        internal override CharacteristicSet Reads => CharacteristicSet.Colors;
    }

    internal sealed record WithKeyword(string Keyword) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.HasKeyword(Keyword);
        internal override CharacteristicSet Reads => CharacteristicSet.Abilities;
    }

    internal sealed record PowerCompared(int Value, bool AtLeast) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            (obj.Zone != ZoneType.Battlefield || now.Types.Contains(CardType.Creature))
            && now.Power is { } power && (AtLeast ? power >= Value : power <= Value);

        // CR 208.3: a noncreature permanent has no power, even if its printed card does.
        internal override CharacteristicSet Reads => CharacteristicSet.Types | CharacteristicSet.Power;
    }

    internal sealed record ControlledByYou : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Controller == scope.You;
        internal override CharacteristicSet Reads => CharacteristicSet.Controller;
    }

    internal sealed record NotTheSource : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Ref != scope.Source;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record And(ObjectFilter A, ObjectFilter B) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            A.Matches(scope, obj, now) && B.Matches(scope, obj, now);
        internal override CharacteristicSet Reads => A.Reads | B.Reads;
    }

    internal sealed record Or(ObjectFilter A, ObjectFilter B) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            A.Matches(scope, obj, now) || B.Matches(scope, obj, now);
        internal override CharacteristicSet Reads => A.Reads | B.Reads;
    }

    internal sealed record Not(ObjectFilter A) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => !A.Matches(scope, obj, now);
        internal override CharacteristicSet Reads => A.Reads;
    }

    internal sealed record IsAToken : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.IsToken;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsMonstrous : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Monstrous;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsTappedNow : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Tapped;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsAttackingNow : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Attacking;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record Blocking : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Blocking;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsAttackingAlone : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.AttackingAlone;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record BlocksSource : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            obj.BlockedAttackers.Contains(scope.Source);
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsCommander : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Commander;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsBlockedNow : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Blocked;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record HasName(string Name) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => now.Names.Has(Name);
        internal override CharacteristicSet Reads => CharacteristicSet.Name;
    }

    internal sealed record SharesTheSourcesName : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            now.Names.Shares(scope.View.NamesOf(scope.Source));

        internal override CharacteristicSet Reads => CharacteristicSet.Name;
    }

    internal sealed record WithAttached(ObjectFilter Attachment) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now)
        {
            foreach (var index in scope.View.Board.IndexesIn(ZoneType.Battlefield))
            {
                var attached = scope.View.Board.Objects[index];
                if (attached.AttachedTo == obj.Ref && Attachment.Matches(scope, attached, scope.View.Row(index))) return true;
            }
            return false;
        }

        // What it reads is read of the attachments: an effect that changes one of those may change the answer (CR 613.8a).
        internal override CharacteristicSet Reads => Attachment.Reads;
    }

    internal sealed record ExactPt(int Power, int Toughness) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            now.Types.Contains(CardType.Creature) && now.Power == Power && now.Toughness == Toughness;
        internal override CharacteristicSet Reads => CharacteristicSet.Types | CharacteristicSet.Power | CharacteristicSet.Toughness;
    }

    internal sealed record InYourTurn : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            scope.View.Board.ActivePlayer is { } active && active == scope.You;

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record NoSpellCastByYouThisTurn : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            scope.View.Board.Find(scope.You) is { SpellsCastThisTurn: 0 };

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record OwnedByTheController : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) => obj.Owner == scope.You;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record SourceCounters(CounterType Kind, int Min, int Max) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now)
        {
            var count = scope.View.Board.Find(scope.Source)?.CountOf(Kind) ?? 0;
            return count >= Min && count <= Max;
        }

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record WithCounters(CounterType? Kind) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            Kind is { } kind ? obj.CountOf(kind) > 0 : !obj.Counters.IsDefaultOrEmpty;

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record IsTheAttachedHost : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            scope.View.Board.Find(scope.Source)?.AttachedTo == obj.Ref;

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record SharesTypeWithHost : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now)
        {
            if (scope.View.Board.Find(scope.Source)?.AttachedTo is not { } host || scope.View.Board.Find(host) is null) return false;
            var theirs = scope.View[host].Subtypes;
            foreach (var subtype in now.Subtypes)
                if (theirs.Contains(subtype) && Majik.Core.Effects.CreatureTypes.IsCreatureType(subtype)) return true;
            return false;
        }

        internal override CharacteristicSet Reads => CharacteristicSet.Subtypes;
    }

    internal sealed record SourceIsAttached : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            scope.View.Board.Find(scope.Source)?.AttachedTo is not null;

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record YouControlOne(ObjectFilter Matching) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now)
        {
            foreach (var index in scope.View.Board.IndexesIn(ZoneType.Battlefield))
            {
                var row = scope.View.Row(index);
                if (row.Controller == scope.You && Matching.Matches(scope, scope.View.Board.Objects[index], row)) return true;
            }
            return false;
        }

        internal override CharacteristicSet Reads => Matching.Reads | CharacteristicSet.Controller;
    }

    internal sealed record IsAttachedToTheSource : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            obj.AttachedTo == scope.Source;

        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal static ObjectFilter UnspentBelow(ManaColor? color, int threshold, ManaColor? relativeTo = null) =>
        new UnspentManaBelow(new Quantity.UnspentMana(color), threshold,
            relativeTo is { } other ? new Quantity.UnspentMana(other) : null);

    internal sealed record UnspentManaBelow(Quantity.UnspentMana Amount, int Threshold, Quantity.UnspentMana? Relative) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now) =>
            (long)Amount.Evaluate(scope, obj.Ref) - (Relative?.Evaluate(scope, obj.Ref) ?? 0) < Threshold;
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }

    internal sealed record DevotionBelow(int Threshold, ImmutableArray<ManaColor> Colors) : ObjectFilter
    {
        public override bool Matches(EffectScope scope, BoardObject obj, ObjectCharacteristics now)
        {
            var devotion = 0;
            foreach (var index in scope.View.Board.IndexesIn(ZoneType.Battlefield))
            {
                var row = scope.View.Row(index);
                if (row.Controller != scope.You || string.IsNullOrEmpty(row.ManaCost)) continue;
                devotion += Game.Devotion.Symbols(ManaCost.Parse(row.ManaCost), Colors.AsSpan());
            }
            return devotion < Threshold;
        }

        internal override CharacteristicSet Reads => CharacteristicSet.ManaCost | CharacteristicSet.Controller;
    }
}
