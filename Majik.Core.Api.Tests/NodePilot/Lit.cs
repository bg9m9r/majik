using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>What an object the proofs build is, as data: the traits a filter or a target phrase asks about. The test side's own
/// model, independent of the engine's filter evaluation (line-shape proof design 4.2: a filter's proof builds an object that
/// matches and a near miss for each word, and the engine is asked about them).</summary>
public sealed record Traits
{
    public CardType Type { get; init; } = CardType.Creature;

    /// <summary>A word asked for <see cref="Type"/>. Until one does, the object is a creature for want of a word, and "artifact" makes it
    /// an artifact that is no creature.</summary>
    public bool TypeAsked { get; init; }
    public IReadOnlySet<CardType> Extra { get; init; } = new HashSet<CardType>();
    public IReadOnlySet<ManaColor> Colors { get; init; } = new HashSet<ManaColor>();
    public IReadOnlySet<CardSubtype> Subtypes { get; init; } = new HashSet<CardSubtype>();
    public IReadOnlySet<CardSupertype> Supertypes { get; init; } = new HashSet<CardSupertype>();
    public bool Token { get; init; }
    public bool Mine { get; init; } = true;
    public bool IsSource { get; init; }
    public bool Attacking { get; init; }
    public bool Blocking { get; init; }

    /// <summary>An attacking creature that a creature was declared to block (CR 509.1h).</summary>
    public bool Blocked { get; init; }

    /// <summary>The attacker it is declared to block, for one that is there to make that creature blocked.</summary>
    public Majik.Core.Cards.Permanent? Blocks { get; init; }

    /// <summary>The name it must have; null for a name of its own.</summary>
    public string? Name { get; init; }

    /// <summary>It has the ability's source's name.</summary>
    public bool SameName { get; init; }

    /// <summary>The types of what is attached to it ("equipped").</summary>
    public IReadOnlySet<CardSubtype> Attached { get; init; } = new HashSet<CardSubtype>();
    public bool AttackingAlone { get; init; }
    public bool BlocksSource { get; init; }
    public bool Commander { get; init; }
    public string? Keyword { get; init; }
    public IReadOnlySet<string> PrintedKeywords { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool Tapped { get; init; }

    /// <summary>The kinds of counter on it ("+1/+1", "-1/-1").</summary>
    public IReadOnlySet<string> Counters { get; init; } = new HashSet<string>();

    /// <summary>It is what the source is attached to ("enchanted creature").</summary>
    public bool IsHost { get; init; }

    /// <summary>It shares a creature type with what the source is attached to.</summary>
    public bool SharesHost { get; init; }
    public int Power { get; init; } = 2;
    public int Toughness { get; init; } = 9;

    public bool Is(CardType type) => Type == type || Extra.Contains(type);
}

/// <summary>One word of a filter or a target phrase, with what it takes for an object to match it (<see cref="Eval"/>), to be built
/// to match (<see cref="Satisfy"/>) and to be built to miss exactly this word (<see cref="Violate"/>).</summary>
public abstract record Lit
{
    public abstract bool Eval(Traits t);

    public abstract Traits Satisfy(Traits t);

    public abstract Traits Violate(Traits t);

    protected static IReadOnlySet<T> With<T>(IReadOnlySet<T> set, T item) => new HashSet<T>(set) { item };

    protected static IReadOnlySet<T> Without<T>(IReadOnlySet<T> set, T item)
    {
        var copy = new HashSet<T>(set);
        copy.Remove(item);
        return copy;
    }

    public sealed record OfType(CardType Type) : Lit
    {
        public override bool Eval(Traits t) => t.Is(Type);

        public override Traits Satisfy(Traits t) =>
            !t.TypeAsked ? t with { Type = Type, TypeAsked = true }
            : t.Is(Type) ? t
            : t.Type == CardType.Creature || Type == CardType.Creature
                ? Type == CardType.Creature ? t with { Type = Type, Extra = With(t.Extra, t.Type) } : t with { Extra = With(t.Extra, Type) }
                : t with { Type = Type };

        public override Traits Violate(Traits t)
        {
            if (!t.Is(Type)) return t;
            if (t.Extra.Contains(Type)) return t with { Extra = Without(t.Extra, Type) };
            // The base type is the one to lose: another one stands in.
            var other = new[] { CardType.Artifact, CardType.Enchantment, CardType.Land }.First(x => x != Type && !t.Extra.Contains(x));
            return t with { Type = other };
        }
    }

    public sealed record OfSubtype(CardSubtype Subtype) : Lit
    {
        public override bool Eval(Traits t) => t.Subtypes.Contains(Subtype);

        // Equipment is an artifact type (CR 205.3g): an object asked for it and nothing else is an artifact that is no creature.
        public override Traits Satisfy(Traits t) =>
            Subtype == CardSubtype.Equipment && !t.TypeAsked
                ? t with { Type = CardType.Artifact, TypeAsked = true, Subtypes = With(t.Subtypes, Subtype) }
                : t with { Subtypes = With(t.Subtypes, Subtype) };

        public override Traits Violate(Traits t) => t with { Subtypes = Without(t.Subtypes, Subtype) };
    }

    public sealed record OfColor(ManaColor Color) : Lit
    {
        public override bool Eval(Traits t) => t.Colors.Contains(Color);

        public override Traits Satisfy(Traits t) => t with { Colors = With(t.Colors, Color) };

        public override Traits Violate(Traits t) => t with { Colors = Without(t.Colors, Color) };
    }

    public sealed record Colorless : Lit
    {
        public override bool Eval(Traits t) => t.Colors.Count == 0;

        public override Traits Satisfy(Traits t) => t with { Colors = new HashSet<ManaColor>() };

        public override Traits Violate(Traits t) => t with { Colors = With(t.Colors, ManaColor.Green) };
    }

    public sealed record OfSupertype(CardSupertype Supertype) : Lit
    {
        public override bool Eval(Traits t) => t.Supertypes.Contains(Supertype);

        public override Traits Satisfy(Traits t) => t with { Supertypes = With(t.Supertypes, Supertype) };

        public override Traits Violate(Traits t) => t with { Supertypes = Without(t.Supertypes, Supertype) };
    }

    public sealed record IsToken : Lit
    {
        public override bool Eval(Traits t) => t.Token;

        public override Traits Satisfy(Traits t) => t with { Token = true };

        public override Traits Violate(Traits t) => t with { Token = false };
    }

    /// <summary>"Another": the object is not the ability's source.</summary>
    public sealed record IsSource : Lit
    {
        public override bool Eval(Traits t) => t.IsSource;

        public override Traits Satisfy(Traits t) => t with { IsSource = true };

        public override Traits Violate(Traits t) => t with { IsSource = false };
    }

    /// <summary>"You control" (the ability's controller).</summary>
    public sealed record YouControl : Lit
    {
        public override bool Eval(Traits t) => t.Mine;

        public override Traits Satisfy(Traits t) => t with { Mine = true };

        public override Traits Violate(Traits t) => t with { Mine = false };
    }

    public sealed record IsAttacking : Lit
    {
        public override bool Eval(Traits t) => t.Attacking;

        public override Traits Satisfy(Traits t) => t with { Attacking = true };

        public override Traits Violate(Traits t) => t with { Attacking = false };
    }

    public sealed record IsBlocking : Lit
    {
        public override bool Eval(Traits t) => t.Blocking;

        public override Traits Satisfy(Traits t) => t with { Blocking = true };

        public override Traits Violate(Traits t) => t with { Blocking = false };
    }

    /// <summary>"Blocked": the near miss is an attacking creature nothing blocked.</summary>
    public sealed record IsBlocked : Lit
    {
        public override bool Eval(Traits t) => t.Blocked;

        public override Traits Satisfy(Traits t) => t with { Attacking = true, Blocked = true };

        public override Traits Violate(Traits t) => t with { Attacking = true, Blocked = false };
    }

    public sealed record IsNamed(string Name) : Lit
    {
        public override bool Eval(Traits t) => t.Name == Name;

        public override Traits Satisfy(Traits t) => t with { Name = Name };

        public override Traits Violate(Traits t) => t with { Name = null };
    }

    /// <summary>"With the same name as it", "it" being the source.</summary>
    public sealed record HasSourcesName : Lit
    {
        public override bool Eval(Traits t) => t.SameName;

        public override Traits Satisfy(Traits t) => t with { SameName = true };

        public override Traits Violate(Traits t) => t with { SameName = false };
    }

    /// <summary>"Equipped": something of the type is attached to it.</summary>
    public sealed record HasAttached(CardSubtype Subtype) : Lit
    {
        public override bool Eval(Traits t) => t.Attached.Contains(Subtype);

        public override Traits Satisfy(Traits t) => t with { Attached = With(t.Attached, Subtype) };

        public override Traits Violate(Traits t) => t with { Attached = Without(t.Attached, Subtype) };
    }

    public sealed record IsAttackingAlone : Lit
    {
        public override bool Eval(Traits t) => t.AttackingAlone;
        public override Traits Satisfy(Traits t) => t with { Attacking = true, AttackingAlone = true };
        public override Traits Violate(Traits t) => t with { Attacking = false, AttackingAlone = false };
    }

    public sealed record BlocksSource : Lit
    {
        public override bool Eval(Traits t) => t.BlocksSource;
        public override Traits Satisfy(Traits t) => t with { Blocking = true, BlocksSource = true, Mine = false };
        public override Traits Violate(Traits t) => t with { Blocking = true, BlocksSource = false, Mine = false };
    }

    public sealed record IsCommander : Lit
    {
        public override bool Eval(Traits t) => t.Commander;
        public override Traits Satisfy(Traits t) => t with { Commander = true };
        public override Traits Violate(Traits t) => t with { Commander = false };
    }

    public sealed record HasKeyword(string Keyword) : Lit
    {
        public override bool Eval(Traits t) => t.Keyword == Keyword || t.PrintedKeywords.Contains(Keyword);

        public override Traits Satisfy(Traits t) => t with { Keyword = Keyword };

        public override Traits Violate(Traits t) => t with { Keyword = null };
    }

    public sealed record IsTapped : Lit
    {
        public override bool Eval(Traits t) => t.Tapped;

        public override Traits Satisfy(Traits t) => t with { Tapped = true };

        public override Traits Violate(Traits t) => t with { Tapped = false };
    }

    /// <summary>"With a +1/+1 counter on it", or with a counter of any kind.</summary>
    public sealed record HasCounter(string? Kind) : Lit
    {
        public override bool Eval(Traits t) => Kind is null ? t.Counters.Count > 0 : t.Counters.Contains(Kind);

        public override Traits Satisfy(Traits t) => t with { Counters = With(t.Counters, Kind ?? "+1/+1") };

        // A counter of another kind is the near miss of a kind; none at all is that of "a counter".
        public override Traits Violate(Traits t) => t with { Counters = Kind is null ? new HashSet<string>() : new HashSet<string> { "-1/-1" } };
    }

    /// <summary>The permanent the source is attached to.</summary>
    public sealed record IsHost : Lit
    {
        public override bool Eval(Traits t) => t.IsHost;

        public override Traits Satisfy(Traits t) => t with { IsHost = true };

        public override Traits Violate(Traits t) => t with { IsHost = false };
    }

    /// <summary>"Shares a creature type with" the permanent the source is attached to; that permanent shares one with itself.</summary>
    public sealed record SharesHostType : Lit
    {
        public override bool Eval(Traits t) => t.SharesHost || t.IsHost;

        public override Traits Satisfy(Traits t) => t with { SharesHost = true };

        public override Traits Violate(Traits t) => t with { SharesHost = false, IsHost = false };
    }

    /// <summary>"Power N or greater" (or less).</summary>
    public sealed record PowerIs(int N, bool AtLeast) : Lit
    {
        public override bool Eval(Traits t) => AtLeast ? t.Power >= N : t.Power <= N;

        public override Traits Satisfy(Traits t) => t with { Power = AtLeast ? Math.Max(N, 2) : Math.Min(N, 2) };

        public override Traits Violate(Traits t) => t with { Power = AtLeast ? N - 1 : N + 1 };
    }

    /// <summary>"1/1".</summary>
    public sealed record ExactPt(int Power, int Toughness) : Lit
    {
        public override bool Eval(Traits t) => t.Power == Power && t.Toughness == Toughness;

        public override Traits Satisfy(Traits t) => t with { Power = Power, Toughness = Toughness };

        public override Traits Violate(Traits t) => t with { Power = Power + 1, Toughness = Toughness + 1 };
    }
}

/// <summary>A literal and its sign.</summary>
public sealed record Signed(Lit Lit, bool Positive)
{
    public bool Eval(Traits t) => Lit.Eval(t) == Positive;

    public Traits Satisfy(Traits t) => Positive ? Lit.Satisfy(t) : Lit.Violate(t);

    public Traits Violate(Traits t) => Positive ? Lit.Violate(t) : Lit.Satisfy(t);
}

/// <summary>A filter or a target phrase as alternatives (an "or") of conjunctions of words.</summary>
public sealed record Dnf(IReadOnlyList<IReadOnlyList<Signed>> Alternatives)
{
    public bool Eval(Traits t) => Alternatives.Any(a => a.All(l => l.Eval(t)));

    /// <summary>The traits of an object that matches the conjunction, from <paramref name="start"/>.</summary>
    public static Traits Build(IReadOnlyList<Signed> conjunction, Traits start) =>
        conjunction.Aggregate(start, (t, l) => l.Satisfy(t));

    /// <summary>The words of the filter, each one a near miss: the object matches the whole conjunction but this word.</summary>
    public IEnumerable<(string Why, Traits Traits)> NearMisses(Traits start)
    {
        foreach (var alternative in Alternatives)
        foreach (var word in alternative)
        {
            var t = alternative.Where(l => l != word).Aggregate(start, (acc, l) => l.Satisfy(acc));
            t = word.Violate(t);
            // The miss must miss only this word: every other alternative must also reject it. "Creature or artifact" is missed by neither.
            if (Eval(t) && word is { Positive: true, Lit: Lit.OfType })
                t = new[] { CardType.Enchantment, CardType.Land, CardType.Artifact, CardType.Creature }
                    .Select(type => t with { Type = type, Extra = new HashSet<CardType>(), TypeAsked = true })
                    .FirstOrDefault(other => !Eval(other) && alternative.All(l => l == word || l.Eval(other))) ?? t;
            if (!Eval(t)) yield return (word.Lit.GetType().Name + (word.Positive ? "" : " (negated)"), t);
        }
    }

    public static Dnf Of(params IReadOnlyList<Signed>[] alternatives) => new(alternatives);

    /// <summary>The words of an <see cref="ObjectFilter"/>: its structure, never its evaluation.</summary>
    public static Dnf Of(ObjectFilter filter) => new(Expand(filter, positive: true));

    private static IReadOnlyList<IReadOnlyList<Signed>> Expand(ObjectFilter filter, bool positive)
    {
        switch (filter)
        {
            case ObjectFilter.And conj when positive:
                return Product(Expand(conj.A, true), Expand(conj.B, true));
            case ObjectFilter.And conj:
                return [.. Expand(conj.A, false), .. Expand(conj.B, false)];
            case ObjectFilter.Or alt when positive:
                return [.. Expand(alt.A, true), .. Expand(alt.B, true)];
            case ObjectFilter.Or alt:
                return Product(Expand(alt.A, false), Expand(alt.B, false));
            case ObjectFilter.Not not:
                return Expand(not.A, !positive);
            case ObjectFilter.NotTheSource:
                // "Other": the object is not the source.
                return [[new Signed(new Lit.IsSource(), !positive)]];
            case ObjectFilter.AnyObject:
                // Every object: one conjunction that asks nothing; the negation of it matches nothing.
                return positive ? [[]] : [];
            default:
                return [[new Signed(Atom(filter), positive)]];
        }
    }

    private static IReadOnlyList<IReadOnlyList<Signed>> Product(IReadOnlyList<IReadOnlyList<Signed>> a, IReadOnlyList<IReadOnlyList<Signed>> b) =>
        [.. a.SelectMany(x => b.Select(y => (IReadOnlyList<Signed>)[.. x, .. y]))];

    private static Lit Atom(ObjectFilter filter) => filter switch
    {
        ObjectFilter.HasCardType t => new Lit.OfType(t.Type),
        ObjectFilter.HasCardSubtype s => new Lit.OfSubtype(s.Subtype),
        ObjectFilter.HasCardSupertype s => new Lit.OfSupertype(s.Supertype),
        ObjectFilter.HasColor c => new Lit.OfColor(c.Color),
        ObjectFilter.IsAToken => new Lit.IsToken(),
        ObjectFilter.ControlledByYou => new Lit.YouControl(),
        ObjectFilter.IsAttackingNow => new Lit.IsAttacking(),
        ObjectFilter.WithKeyword k => new Lit.HasKeyword(k.Keyword),
        ObjectFilter.IsTappedNow => new Lit.IsTapped(),
        ObjectFilter.WithCounters c => new Lit.HasCounter(c.Kind is not { } kind ? null
            : kind == Majik.Core.Counters.CounterType.PlusOnePlusOne ? "+1/+1"
            : kind == Majik.Core.Counters.CounterType.MinusOneMinusOne ? "-1/-1"
            : throw new InvalidOperationException($"{kind} is a counter the pilot's proofs have no object for.")),
        ObjectFilter.PowerCompared p => new Lit.PowerIs(p.Value, p.AtLeast),
        ObjectFilter.Blocking => new Lit.IsBlocking(),
        ObjectFilter.IsBlockedNow => new Lit.IsBlocked(),
        ObjectFilter.IsAttackingAlone => new Lit.IsAttackingAlone(),
        ObjectFilter.BlocksSource => new Lit.BlocksSource(),
        ObjectFilter.IsCommander => new Lit.IsCommander(),
        ObjectFilter.ExactPt pt => new Lit.ExactPt(pt.Power, pt.Toughness),
        ObjectFilter.HasName n => new Lit.IsNamed(n.Name),
        ObjectFilter.SharesTheSourcesName => new Lit.HasSourcesName(),
        ObjectFilter.WithAttached { Attachment: ObjectFilter.HasCardSubtype s } => new Lit.HasAttached(s.Subtype),
        ObjectFilter.IsTheAttachedHost => new Lit.IsHost(),
        ObjectFilter.SharesTypeWithHost => new Lit.SharesHostType(),
        _ => throw new InvalidOperationException($"{filter.GetType().Name} is a word the pilot's proofs have no object for."),
    };
}

/// <summary>A target phrase's words ("target attacking Zombie", "another target creature you control", "target creature with power 5 or greater").
/// The test side's own table of meanings: a word it does not know fails the proof loudly.</summary>
public static partial class TargetWords
{
    private static readonly string[] ColorWords = ["white", "blue", "black", "red", "green"];

    [GeneratedRegex(@"^(?:(?:up to )?(?:one|two|three|four|five) |any number of )?(?<another>another |other )?target (?<body>.+)$")]
    private static partial Regex Printed();

    [GeneratedRegex(@" with power (?<n>\d+) or (?<dir>greater|less)$")]
    private static partial Regex PowerSuffix();

    [GeneratedRegex(@"^(?<p>\d+)/(?<t>\d+) (?<rest>.+)$")]
    private static partial Regex PtPrefix();

    public static Dnf Read(string phrase)
    {
        if (Printed().Match(phrase) is not { Success: true } m) throw new InvalidOperationException($"\"{phrase}\" is no target phrase.");
        var body = Regex.Replace(m.Groups["body"].Value, @"\bcreatures\b", "creature");
        var always = new List<Signed>();
        if (m.Groups["another"].Success) always.Add(new Signed(new Lit.IsSource(), false));

        foreach (var (rider, meaning, positive) in new (string, Lit, bool)[]
        {
            (" with toxic", new Lit.HasKeyword("toxic"), true),
            (" with flying", new Lit.HasKeyword("flying"), true),
            (" without flying", new Lit.HasKeyword("flying"), false),
            (" that's attacking alone", new Lit.IsAttackingAlone(), true),
            (" blocking this creature", new Lit.BlocksSource(), true),
        })
        {
            if (!body.EndsWith(rider, StringComparison.Ordinal)) continue;
            body = body[..^rider.Length];
            always.Add(new Signed(meaning, positive));
        }

        if (body.EndsWith(" with a +1/+1 counter on it", StringComparison.Ordinal))
        {
            always.Add(new Signed(new Lit.HasCounter("+1/+1"), true));
            body = body[..^" with a +1/+1 counter on it".Length];
        }
        else if (body.EndsWith(" with a counter on it", StringComparison.Ordinal))
        {
            always.Add(new Signed(new Lit.HasCounter(null), true));
            body = body[..^" with a counter on it".Length];
        }

        if (body.EndsWith(" you control", StringComparison.Ordinal))
        {
            always.Add(new Signed(new Lit.YouControl(), true));
            body = body[..^" you control".Length];
        }

        if (PowerSuffix().Match(body) is { Success: true } p)
        {
            always.Add(new Signed(new Lit.PowerIs(int.Parse(p.Groups["n"].Value), p.Groups["dir"].Value == "greater"), true));
            body = body[..p.Index];
        }

        if (PtPrefix().Match(body) is { Success: true } pt)
        {
            always.Add(new Signed(new Lit.ExactPt(int.Parse(pt.Groups["p"].Value), int.Parse(pt.Groups["t"].Value)), true));
            body = pt.Groups["rest"].Value;
        }

        if (body == "enchanted creature or enchantment creature")
        {
            var creature = new Signed(new Lit.OfType(CardType.Creature), true);
            return new Dnf([[.. always, creature, new Signed(new Lit.HasAttached(CardSubtype.Aura), true)],
                [.. always, creature, new Signed(new Lit.OfType(CardType.Enchantment), true)]]);
        }

        body = body.Replace("nonattacking, nonblocking ", "nonattacking nonblocking ", StringComparison.Ordinal)
            .Replace(", or ", " or ", StringComparison.Ordinal).Replace(", ", " or ", StringComparison.Ordinal);
        var words = body.Split(' ').ToList();
        var typeAlternatives = new List<Signed>();
        if (words.Count >= 2 && words[^2] == "creature" && words[^1] == "token")
        {
            always.Add(new Signed(new Lit.IsToken(), true));
            typeAlternatives.Add(new Signed(new Lit.OfType(CardType.Creature), true));
            words.RemoveRange(words.Count - 2, 2);
        }
        else if (words.Count >= 3 && words[^2] == "or" && TypeOf(words[^1]) is { } second && TypeOf(words[^3]) is { } first)
        {
            typeAlternatives = [new Signed(new Lit.OfType(first), true), new Signed(new Lit.OfType(second), true)];
            words.RemoveRange(words.Count - 3, 3);
        }
        else if (TypeOf(words[^1]) is { } type)
        {
            typeAlternatives.Add(new Signed(new Lit.OfType(type), true));
            words.RemoveAt(words.Count - 1);
        }
        else if (words[^1] == "permanent")
        {
            words.RemoveAt(words.Count - 1);
        }

        // The words left: runs joined by "or" are alternatives of one slot, runs side by side all apply ("attacking Zombie").
        var groups = new List<List<Signed>>();
        for (var i = 0; i < words.Count; i++)
        {
            var group = new List<Signed> { Word(words[i], phrase) };
            while (i + 2 < words.Count && words[i + 1] == "or")
            {
                group.Add(Word(words[i + 2], phrase));
                i += 2;
            }

            groups.Add(group);
        }

        if (typeAlternatives.Count > 0) groups.Add(typeAlternatives);
        IEnumerable<List<Signed>> terms = [always.ToList()];
        foreach (var group in groups) terms = terms.SelectMany(t => group.Select(l => (List<Signed>)[.. t, l]));
        return new Dnf([.. terms]);
    }

    private static Signed Word(string word, string phrase)
    {
        if (word == "attacking") return new Signed(new Lit.IsAttacking(), true);
        if (word == "blocking") return new Signed(new Lit.IsBlocking(), true);
        if (word == "nonattacking") return new Signed(new Lit.IsAttacking(), false);
        if (word == "nonblocking") return new Signed(new Lit.IsBlocking(), false);
        if (word == "tapped") return new Signed(new Lit.IsTapped(), true);
        if (word == "untapped") return new Signed(new Lit.IsTapped(), false);
        if (word == "commander") return new Signed(new Lit.IsCommander(), true);
        if (word == "enchanted") return new Signed(new Lit.HasAttached(CardSubtype.Aura), true);
        if (word == "token") return new Signed(new Lit.IsToken(), true);
        if (ColorWords.Contains(word)) return new Signed(new Lit.OfColor(Enum.Parse<ManaColor>(word, ignoreCase: true)), true);
        if (word == "legendary") return new Signed(new Lit.OfSupertype(CardSupertype.Legendary), true);
        if (word == "snow") return new Signed(new Lit.OfSupertype(CardSupertype.Snow), true);
        if (word == "colorless") return new Signed(new Lit.Colorless(), true);
        if (word.StartsWith("non-", StringComparison.Ordinal) && SubtypeOf(word[4..]) is { } negated) return new Signed(new Lit.OfSubtype(negated), false);
        if (SubtypeOf(word) is { } subtype) return new Signed(new Lit.OfSubtype(subtype), true);
        if (TypeOf(word) is { } type) return new Signed(new Lit.OfType(type), true);
        throw new InvalidOperationException($"\"{word}\" of \"{phrase}\" is a word the pilot's proofs have no object for.");
    }

    private static CardType? TypeOf(string word) => word switch
    {
        "creature" => CardType.Creature,
        "artifact" => CardType.Artifact,
        "enchantment" => CardType.Enchantment,
        "land" => CardType.Land,
        "planeswalker" => CardType.Planeswalker,
        _ => null,
    };

    private static CardSubtype? SubtypeOf(string word)
    {
        var name = word.Replace("-", "");
        return char.IsUpper(word[0]) && Enum.TryParse<CardSubtype>(name, ignoreCase: false, out var s) && s.ToString() == name ? s : null;
    }
}
