using System.Collections.Immutable;

namespace Majik.Core.ValueObjects;

/// <summary>
/// Value object representing a mana cost.
/// Immutable and validated.
/// </summary>
public class ManaCost : IEquatable<ManaCost>
{
    /// <summary>
    /// Generic mana count (colorless).
    /// </summary>
    public int Generic { get; }

    /// <summary>
    /// White mana count.
    /// </summary>
    public int White { get; }

    /// <summary>
    /// Blue mana count.
    /// </summary>
    public int Blue { get; }

    /// <summary>
    /// Black mana count.
    /// </summary>
    public int Black { get; }

    /// <summary>
    /// Red mana count.
    /// </summary>
    public int Red { get; }

    /// <summary>
    /// Green mana count.
    /// </summary>
    public int Green { get; }

    /// <summary>
    /// CR 107.4c — colorless ({C}) pips. Tracked as a TAGGED SUBSET of
    /// <see cref="Generic"/>: a {C} pip still counts toward <see cref="Generic"/>
    /// and <see cref="TotalValue"/> (preserving the long-standing "{C} buckets
    /// as generic" invariant for mana-value / inspection), but this column says
    /// how many of those generic units are specifically the colorless TYPE.
    ///
    /// <para>The distinction matters at payment: as a COST a {C} pip can be paid
    /// <em>only</em> with colorless mana (CR 106.1b — colorless is a mana type,
    /// not a color; CR 601.2g), never colored or non-colorless generic mana, and
    /// a "spend as any color" permission doesn't help (it widens color, not
    /// type). Conversely colorless mana freely pays a generic {N} pip
    /// (CR 106.1c). As a produced-mana descriptor this marks the unit colorless
    /// (Eye of Ugin, Wastes, Karn's Bastion).</para>
    /// </summary>
    public int Colorless { get; }

    /// <summary>
    /// CR 107.4h — how many {S} symbols the cost has: each is paid with one
    /// mana of any type produced by a snow source. Like <see cref="Colorless"/>,
    /// a tagged subset of <see cref="Generic"/> (an {S} counts 1 toward the mana
    /// value), but it is not generic mana: only snow mana pays it, and nothing
    /// that reduces or replaces generic mana touches it. Code that asks how
    /// much generic mana a cost has reads <see cref="PlainGeneric"/>.
    /// </summary>
    public int Snow { get; }

    /// <summary>CR 107.4b — the generic mana any mana pays: <see cref="Generic"/>
    /// without its {C} and {S} symbols.</summary>
    public int PlainGeneric => Generic - Colorless - Snow;

    /// <summary>
    /// CR 107.3 — how many {X} symbols this cost has ({X}{X} has two). Each
    /// symbol is paid with the announced value of X (CR 107.3, 601.2f), so
    /// {X}{X} with X = 2 is four generic mana.
    /// </summary>
    public int XSymbols { get; }

    /// <summary>
    /// Whether this mana cost contains X (variable cost).
    /// </summary>
    public bool HasX => XSymbols > 0;

    /// <summary>
    /// CR 107.4e — hybrid pips like {R/G} or {2/W}. Each pip contributes 1
    /// to <see cref="TotalValue"/> except {2/W}-style where the higher
    /// generic alternative is used (CR 202.3f).
    /// </summary>
    public IReadOnlyList<HybridPip> HybridPips { get; } = Array.Empty<HybridPip>();

    /// <summary>
    /// CR 107.4f — Phyrexian pips like {U/P}. Each pip can be paid with
    /// one mana of the named colour OR 2 life. Each contributes 1 to
    /// <see cref="TotalValue"/>. A hybrid Phyrexian pip ({G/W/P}) is listed
    /// by its first colour, with its other colour in
    /// <see cref="PhyrexianPartners"/>: mana of either colour or 2 life pays it.
    /// </summary>
    public IReadOnlyList<ManaColor> PhyrexianPips { get; } = Array.Empty<ManaColor>();

    /// <summary>CR 107.4f — for each of <see cref="PhyrexianPips"/>, the other
    /// colour of a hybrid Phyrexian pip, or <see cref="ManaColor.Generic"/> for
    /// a pip of one colour. Empty when no pip is hybrid.</summary>
    public IReadOnlyList<ManaColor> PhyrexianPartners { get; } = Array.Empty<ManaColor>();

    private ManaColor PartnerOf(int pip) => pip < PhyrexianPartners.Count ? PhyrexianPartners[pip] : ManaColor.Generic;

    /// <summary>CR 107.4f — each of <see cref="PhyrexianPips"/> as it is
    /// printed, in the same order: "{U/P}", "{G/W/P}".</summary>
    public IReadOnlyList<string> PhyrexianSymbols() => PhyrexianPips.Select((color, i) =>
        PartnerOf(i) == ManaColor.Generic ? "{" + Letter(color) + "/P}"
            : "{" + Letter(color) + "/" + Letter(PartnerOf(i)) + "/P}").ToList();

    /// <summary>
    /// CR 601.2b, 601.2f — a minimum the total cost was raised to (Trinisphere:
    /// "costs at least three mana"), kept on a cost with Phyrexian pips so the
    /// total is determined after the Phyrexian choice is announced:
    /// <see cref="PayPhyrexian"/> raises the mana it leaves back to this
    /// minimum, since a pip paid with life is not mana. 0 when none applies.
    /// </summary>
    public int MinimumTotal { get; private init; }

    /// <summary>This cost, with the minimum its total was raised to kept for
    /// <see cref="PayPhyrexian"/> (#3885). Only a cost with Phyrexian pips
    /// keeps it; any other cost is returned unchanged.</summary>
    public ManaCost WithMinimumTotal(int minimum) =>
        PhyrexianPips.Count == 0 || minimum <= 0 ? this
            : new ManaCost(Generic, White, Blue, Black, Red, Green, XSymbols, HybridPips, PhyrexianPips, Colorless, Snow, PhyrexianPartners) { MinimumTotal = minimum };

    /// <summary>
    /// Total mana value (generic + colored + hybrid + phyrexian).
    /// For {2/W} hybrids, uses the generic alternative (higher value).
    /// </summary>
    public int TotalValue =>
        // Colorless is a subset of Generic — NOT added again (would double-count).
        Generic + White + Blue + Black + Red + Green
        + HybridPips.Sum(h => h.GenericAlternative > 0 ? h.GenericAlternative : 1)
        + PhyrexianPips.Count;

    /// <summary>
    /// Whether this is a zero mana cost.
    /// </summary>
    public bool IsZero => TotalValue == 0 && !HasX;

    private IReadOnlyList<ManaCost>? _hybridResolutions;

    /// <summary>
    /// CR 107.4e / 601.2g-h — the plain costs this cost can be paid as: every
    /// hybrid pip becomes one of its halves ({R/G} a {R} or a {G}; {2/W} a {W}
    /// or {2}; a {C} half a colorless pip). The cost itself when it has no
    /// hybrid pip. Every mana payment (the floating pool, auto-pay, named
    /// sources, the legal-action offer) pays one of these, so each hybrid pip
    /// is paid by one mana of a matching half.
    /// <para>Distinct and in a fixed order: coloured halves before a generic
    /// alternative, so a payer who can pay {2/W} with {W} does. X and the
    /// Phyrexian pips are kept as they are (Phyrexian pips are paid with their
    /// colour or 2 life, CR 107.4f, by the payment, #3885).</para>
    /// </summary>
    public IReadOnlyList<ManaCost> HybridResolutions() =>
        _hybridResolutions ??= ResolveSpendColors(ResolveHybrid());

    // A payment witness may use the expensive half of a two-brid pip. This bounds
    // units worth keeping during projection; affordability uses CheapestTotal.
    internal int MaximumManaPayment => Math.Max(MinimumTotal, TotalValue);

    internal bool HasSpendColors => SpendColors.Length != 0;
    private ImmutableArray<ManaColor> SpendColors { get; init; } = [];

    internal ManaCost ForPaymentBy(Players.Player player)
    {
        var bus = player.Game?.Services.Replacements;
        if (SpendColors.Length != 0 || bus == null || !bus.Has<Effects.ManaAddition>()) return this;
        var colors = bus.Registered<Effects.ManaAddition>().OfType<Effects.ReplaceColoredMana>()
            .Where(r => r.Controller == player).Select(r => r.Color).Distinct().ToImmutableArray();
        return colors.Length == 0 ? this : WithSpendColors(colors);
    }

    private ManaCost WithSpendColors(ImmutableArray<ManaColor> colors) =>
        new(Generic, White, Blue, Black, Red, Green, XSymbols, HybridPips, PhyrexianPips, Colorless, Snow, PhyrexianPartners)
        { MinimumTotal = MinimumTotal, SpendColors = colors };

    private IReadOnlyList<ManaCost> ResolveSpendColors(IReadOnlyList<ManaCost> ordinary)
    {
        if (SpendColors.Length == 0) return ordinary;
        var results = new HashSet<ManaCost>();
        foreach (var plain in ordinary)
        {
            var partial = new HashSet<ManaCost> { new(plain.Generic, 0, 0, 0, 0, 0, plain.XSymbols,
                [], plain.PhyrexianPips, plain.Colorless, plain.Snow, plain.PhyrexianPartners) };
            foreach (var (color, count) in new[] { (ManaColor.White, plain.White), (ManaColor.Blue, plain.Blue),
                         (ManaColor.Black, plain.Black), (ManaColor.Red, plain.Red), (ManaColor.Green, plain.Green) })
            {
                for (var i = 0; i < count; ++i)
                    partial = partial.SelectMany(p => SpendColors.Prepend(color).Distinct()
                        .Select(c => p.Combine(OneOf(c)))).ToHashSet();
            }
            results.UnionWith(partial);
        }
        return results.ToArray();
    }

    private IReadOnlyList<ManaCost> ResolveHybrid()
    {
        if (HybridPips.Count == 0) return new[] { this };
        var results = new List<ManaCost>();
        var seen = new HashSet<ManaCost>();
        Walk(0, Generic, White, Blue, Black, Red, Green, Colorless);
        return results;

        void Walk(int i, int generic, int w, int u, int b, int r, int g, int c)
        {
            if (i == HybridPips.Count)
            {
                var plain = new ManaCost(generic, w, u, b, r, g, XSymbols,
                    Array.Empty<HybridPip>(), PhyrexianPips, c, Snow, PhyrexianPartners);
                if (seen.Add(plain)) results.Add(plain);
                return;
            }
            var pip = HybridPips[i];
            // Coloured halves first, then the generic alternative ({2/W}'s {2}).
            foreach (var half in new[] { pip.Color1, pip.Color2 }.OrderBy(h => h == ManaColor.Generic ? 1 : 0))
            {
                switch (half)
                {
                    case ManaColor.White: Walk(i + 1, generic, w + 1, u, b, r, g, c); break;
                    case ManaColor.Blue: Walk(i + 1, generic, w, u + 1, b, r, g, c); break;
                    case ManaColor.Black: Walk(i + 1, generic, w, u, b + 1, r, g, c); break;
                    case ManaColor.Red: Walk(i + 1, generic, w, u, b, r + 1, g, c); break;
                    case ManaColor.Green: Walk(i + 1, generic, w, u, b, r, g + 1, c); break;
                    // CR 107.4c — a {C} half is paid only with colorless mana.
                    case ManaColor.Colorless: Walk(i + 1, generic + 1, w, u, b, r, g, c + 1); break;
                    default: Walk(i + 1, generic + Math.Max(1, pip.GenericAlternative), w, u, b, r, g, c); break;
                }
            }
        }
    }

    private ManaCost(int generic, int white, int blue, int black, int red, int green, int xSymbols,
        int colorless, int snow)
    {
        Snow = snow;
        Generic = generic;
        White = white;
        Blue = blue;
        Black = black;
        Red = red;
        Green = green;
        Colorless = colorless;
        XSymbols = xSymbols;
    }

    // Every argument is required: a copy of a cost that left one out would
    // drop its {S} (paid as generic) or a hybrid Phyrexian pip's other colour.
    private ManaCost(int generic, int white, int blue, int black, int red, int green, int xSymbols,
        IReadOnlyList<HybridPip> hybrid, IReadOnlyList<ManaColor> phyrexian, int colorless, int snow,
        IReadOnlyList<ManaColor> partners)
        : this(generic, white, blue, black, red, green, xSymbols, colorless, snow)
    {
        HybridPips = hybrid;
        PhyrexianPips = phyrexian;
        PhyrexianPartners = partners;
    }

    // ── Parse hot path (bot-search measured) ────────────────────────────────
    // Parse sits on the MCTS legality hot path (LegalActionEnumerator.ApproxCmc
    // calls it for every hand card at every priority window of every sandbox
    // sim — ~17% of all per-iteration allocations pre-fix). Two boring wins:
    //   1. the brace/digit regexes are static + compiled (Parse used to
    //      construct a brand-new Regex object per call);
    //   2. results are memoized per cost string — ManaCost is immutable and
    //      value-equal, so a shared instance is indistinguishable from a
    //      fresh one. The cache is capped (distinct cost strings are bounded
    //      by the card pool, but a cap removes any unbounded-growth concern).
    private static readonly System.Text.RegularExpressions.Regex BraceSymbolRegex =
        new(@"\{([^}]+)\}", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex LeadingDigitsRegex =
        new(@"^(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex AnyDigitsRegex =
        new(@"(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ManaCost>
        ParseCache = new(StringComparer.Ordinal);

    private const int ParseCacheCapacity = 4096;

    /// <summary>
    /// Create a mana cost from a string representation.
    /// Examples: "3", "2RR", "1WU", "X", "3XRR"
    /// </summary>
    public static ManaCost Parse(string manaCost)
    {
        if (string.IsNullOrWhiteSpace(manaCost))
        {
            return Zero;
        }

        if (ParseCache.TryGetValue(manaCost, out var cached))
        {
            return cached;
        }

        var parsed = ParseUncached(manaCost);
        // Soft cap: stop inserting once full (no eviction needed — the set of
        // distinct cost strings a process sees is small and stable).
        if (ParseCache.Count < ParseCacheCapacity)
        {
            ParseCache.TryAdd(manaCost, parsed);
        }
        return parsed;
    }

    private static ManaCost ParseUncached(string manaCost)
    {
        int generic = 0, white = 0, blue = 0, black = 0, red = 0, green = 0, colorless = 0, snow = 0;
        int xSymbols = 0;
        var hybrid = new List<HybridPip>();
        var phyrexian = new List<ManaColor>();
        var partners = new List<ManaColor>();

        // Extract braced symbols first: {R/G}, {2/W}, {U/P}, {W}, {2}, {X}.
        var stripped = BraceSymbolRegex.Replace(manaCost, m =>
        {
            var inner = m.Groups[1].Value.ToUpperInvariant();
            if (inner.Contains('/'))
            {
                var parts = inner.Split('/');
                if (parts.Length is 2 or 3 && parts[^1] == "P")
                {
                    phyrexian.Add(ParseColor(parts[0][0]));
                    partners.Add(parts.Length == 3 ? ParseColor(parts[1][0]) : ManaColor.Generic);
                }
                else if (parts.Length == 2)
                {
                    var c1 = ParseColorOrGeneric(parts[0]);
                    var c2 = ParseColorOrGeneric(parts[1]);
                    var genAlt = int.TryParse(parts[0], out var g) ? g : 0;
                    hybrid.Add(new HybridPip(c1, c2, genAlt));
                }
                return "";
            }
            // Plain {2} or {W} — append to remainder for the legacy parser.
            return inner;
        });

        var upper = stripped.ToUpperInvariant();

        // CR 107.3 — count the X symbols: {X}{X} is paid with X twice.
        foreach (var ch in upper)
        {
            if (ch == 'X') xSymbols++;
        }
        if (xSymbols > 0)
        {
            upper = upper.Replace("X", "");
        }

        // Parse generic mana (digits at the start — also handles unbraced "2").
        var genericMatch = LeadingDigitsRegex.Match(upper);
        if (genericMatch.Success)
        {
            generic = int.Parse(genericMatch.Groups[1].Value);
            upper = upper.Substring(genericMatch.Length);
        }

        // Parse remaining digit clusters that may appear after symbols (rare,
        // but Parse used to be position-tolerant).
        var trailing = AnyDigitsRegex.Match(upper);
        if (trailing.Success && trailing.Index > 0)
        {
            generic += int.Parse(trailing.Groups[1].Value);
            upper = upper.Remove(trailing.Index, trailing.Length);
        }

        foreach (var c in upper)
        {
            switch (c)
            {
                case 'W': white++; break;
                case 'U': blue++; break;
                case 'B': black++; break;
                case 'R': red++; break;
                case 'G': green++; break;
                // {C} = colourless mana (CR 107.4c). Counts toward Generic (the
                // long-standing "{C} buckets as generic" mana-value invariant)
                // AND is tagged colorless so a {C} COST pip demands colorless
                // mana (CR 106.1b) while colorless mana still pays generic pips.
                case 'C': generic++; colorless++; break;
                // CR 107.4h — counts toward Generic (mana value) and is
                // tagged snow: only mana from a snow source pays it.
                case 'S': generic++; snow++; break;
            }
        }

        return new ManaCost(generic, white, blue, black, red, green, xSymbols, hybrid, phyrexian, colorless, snow,
            partners.Exists(c => c != ManaColor.Generic) ? partners : Array.Empty<ManaColor>());
    }

    private static ManaColor ParseColor(char c) => c switch
    {
        'W' => ManaColor.White,
        'U' => ManaColor.Blue,
        'B' => ManaColor.Black,
        'R' => ManaColor.Red,
        'G' => ManaColor.Green,
        'C' => ManaColor.Colorless,
        _ => ManaColor.Generic,
    };

    private static ManaColor ParseColorOrGeneric(string s)
    {
        if (int.TryParse(s, out _)) return ManaColor.Generic;
        return ParseColor(s[0]);
    }

    /// <summary>One mana of <paramref name="color"/> ("add one mana of any
    /// color", CR 106.1b). A value that is not one of the five colours gives
    /// green: "any color" is a colour, never generic or colourless.</summary>
    public static ManaCost OneOf(ManaColor color) => Parse(color switch
    {
        ManaColor.White => "W",
        ManaColor.Blue => "U",
        ManaColor.Black => "B",
        ManaColor.Red => "R",
        _ => "G",
    });

    /// <summary>
    /// Zero mana cost. Singleton — ManaCost is immutable and value-equal, so a
    /// shared instance is indistinguishable from a fresh one (Zero is on the
    /// Parse hot path via the empty-string short-circuit).
    /// </summary>
    public static ManaCost Zero { get; } = new(0, 0, 0, 0, 0, 0, 0, colorless: 0, snow: 0);

    /// <summary>
    /// Add N generic mana to this cost (e.g. paying X as part of a spell cost).
    /// </summary>
    public ManaCost AddGenericCost(int amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        return new ManaCost(Generic + amount, White, Blue, Black, Red, Green, XSymbols,
            HybridPips, PhyrexianPips, Colorless, Snow, PhyrexianPartners);
    }

    /// <summary>
    /// CR 107.3 / 601.2f — this cost with the announced value of X paid: each
    /// {X} symbol adds <paramref name="x"/> generic mana, so {X}{X} with X = 2
    /// adds four. The result has no {X} left: X is now a number (CR 601.2f
    /// locks the total cost), so {X}{X}{B} with X = 2 reads {4}{B} and with
    /// X = 0 reads {B}. A cost with no {X} symbol is returned unchanged
    /// (CR 107.3b: a cost being paid that has no X, such as a free cast, pays
    /// nothing for X).
    /// </summary>
    public ManaCost WithX(int x)
    {
        if (x < 0) throw new ArgumentOutOfRangeException(nameof(x));
        if (XSymbols == 0) return this;
        return new ManaCost(Generic + x * XSymbols, White, Blue, Black, Red, Green, xSymbols: 0,
            HybridPips, PhyrexianPips, Colorless, Snow, PhyrexianPartners);
    }

    /// <summary>
    /// CR 601.2f / 107.3 — the cost with its X replaced by the chosen value:
    /// <paramref name="x"/> generic is added and the cost no longer carries an
    /// unchosen {X}, so it prints as the amount to pay ({X}{R} with X = 2 is
    /// {2}{R}) and a minimum (Trinisphere) applies to it.
    /// </summary>
    public ManaCost WithXPaid(int x)
    {
        if (x < 0) throw new ArgumentOutOfRangeException(nameof(x));
        // CR 107.3 — each {X} is paid with X. A cost string that omits the
        // {X} its spell reads (an engine-built card) adds X once, as before.
        if (XSymbols > 0) return WithX(x);
        return new ManaCost(Generic + x, White, Blue, Black, Red, Green, xSymbols: 0,
            HybridPips, PhyrexianPips, Colorless, Snow, PhyrexianPartners);
    }

    /// <summary>
    /// CR 702.102b / CR 712.4 — combine this cost with <paramref name="other"/>
    /// into a single cost that is the SUM of both, component by component. Used
    /// to build a split card's <b>Fuse</b> cost — "the combined mana cost of
    /// both halves" — from its two halves' printed costs (CR 702.102b), and any
    /// other place two printed costs must be paid together as one.
    ///
    /// <para>Every component adds: generic, each color, colorless ({C}) pips,
    /// and the hybrid / Phyrexian pip lists concatenate (a fused
    /// {1}{W/B} // {4}{B/R}{B/R} demands {5} generic plus all three hybrid
    /// pips). The {X} symbols add up — a fused cost with an X half still
    /// carries an X to announce (CR 601.2b).</para>
    ///
    /// <para>Pure — neither operand is mutated (CR 712 — the combined cost is a
    /// fresh object). Note string-concatenating two cost strings and re-parsing
    /// is NOT equivalent: <see cref="Parse"/> collapses adjacent generic
    /// clusters ("{1}…{4}" → "14"), so the field-wise sum here is the only
    /// correct combiner.</para>
    /// </summary>
    public ManaCost Combine(ManaCost other)
    {
        ArgumentNullException.ThrowIfNull(other);

        var hybrid = HybridPips.Count == 0
            ? other.HybridPips
            : other.HybridPips.Count == 0
                ? HybridPips
                : HybridPips.Concat(other.HybridPips).ToList();

        var phyrexian = PhyrexianPips.Count == 0
            ? other.PhyrexianPips
            : other.PhyrexianPips.Count == 0
                ? PhyrexianPips
                : PhyrexianPips.Concat(other.PhyrexianPips).ToList();

        var partners = PhyrexianPartners.Count == 0 && other.PhyrexianPartners.Count == 0
            ? Array.Empty<ManaColor>()
            : (IReadOnlyList<ManaColor>)Enumerable.Range(0, PhyrexianPips.Count).Select(PartnerOf)
                .Concat(Enumerable.Range(0, other.PhyrexianPips.Count).Select(other.PartnerOf)).ToList();

        return new ManaCost(
            Generic + other.Generic,
            White + other.White,
            Blue + other.Blue,
            Black + other.Black,
            Red + other.Red,
            Green + other.Green,
            XSymbols + other.XSymbols,
            hybrid,
            phyrexian,
            Colorless + other.Colorless,
            Snow + other.Snow,
            partners);
    }

    /// <summary>#4094 — the mana in <paramref name="pool"/> as an amount, to
    /// spend with <see cref="RemainingAfterSpending"/>: each colour, its
    /// colorless mana as {C}.</summary>
    internal static ManaCost FromPool(ManaCounts pool) =>
        new(pool.Colorless, pool.White, pool.Blue, pool.Black, pool.Red, pool.Green, 0, pool.Colorless, snow: 0);

    /// <summary>
    /// CR 107.4e — the least mana that can pay this cost: a hybrid pip paid by
    /// the cheaper of its halves (a {2/W} pip by one {W}, not two). The
    /// affordability bound; <see cref="TotalValue"/> is the mana value (CR
    /// 202.3f counts {2/W} as 2) and over-counts what paying needs.
    /// </summary>
    public int CheapestTotal => HybridResolutions().Min(r => r.TotalValue);

    /// <summary>
    /// This cost with new generic and coloured amounts, keeping its hybrid,
    /// Phyrexian, {C} and {S} pips and its X (#3718). The generic amount never
    /// goes below its {S} symbols (CR 107.4h). For an effect that reduces
    /// only the plain pips (convoke, CR 702.51b): rebuilding the cost from
    /// those amounts alone would drop the other pips, and the spell would be
    /// cast without paying them. {C} pips are a subset of generic, so they
    /// are kept only up to the new generic amount.
    /// </summary>
    public ManaCost WithPlainPips(int generic, int white, int blue, int black, int red, int green)
        => new(Math.Max(Snow, generic), Math.Max(0, white), Math.Max(0, blue), Math.Max(0, black), Math.Max(0, red),
            Math.Max(0, green), XSymbols, HybridPips, PhyrexianPips,
            Math.Min(Colorless, Math.Max(Snow, generic) - Snow), Snow, PhyrexianPartners);

    /// <summary>Construct a new ManaCost with a different generic component
    /// (other components preserved). Used by cost-reduction effects. Generic
    /// reduction never eats {C} colorless pips (they remain part of Generic as a
    /// subset, CR 106.1b / 117.7e), so newGeneric is clamped to at least the
    /// colorless count to preserve the Colorless ≤ Generic invariant. Nor does
    /// it eat {S} symbols (CR 107.4h).</summary>
    public ManaCost WithGeneric(int newGeneric)
    {
        if (newGeneric < Colorless + Snow) newGeneric = Colorless + Snow;
        return new ManaCost(newGeneric, White, Blue, Black, Red, Green, XSymbols,
            HybridPips, PhyrexianPips, Colorless, Snow, PhyrexianPartners);
    }

    /// <summary>
    /// CR 609.4b — return a payment-equivalent cost where every <em>colored</em>
    /// pip is collapsed into the generic component, so any single mana of any
    /// color (or generic mana) can satisfy what was a colored requirement. This
    /// is the read-side relaxation a "you may spend mana as though it were mana
    /// of any color (or type)" permission (Robber of the Rich, Fist of Suns,
    /// Cascading Cataracts) grants: the total mana value is unchanged, only the
    /// color requirement is dropped (CR 106.6 — such permissions don't reduce
    /// the cost, they widen which mana qualifies). Hybrid / Phyrexian pips are
    /// preserved unchanged — those are handled by the prompt path, and a
    /// "spend as any color" permission doesn't change how many mana / life they
    /// demand, only the color the colored alternative accepts (out of scope for
    /// this folded-cost shortcut; the colored pips it folds are the ones the
    /// pool's <see cref="Majik.Core.ValueObjects.ManaCounts"/> color-match).
    /// <para>A hybrid pip folds too (CR 107.4e): with any mana able to pay its
    /// coloured half, it is one generic mana ({2/W} included, paid as its {W}).
    /// A hybrid pip with a {C} half keeps that half's choice and is not folded.</para>
    /// </summary>
    /// <summary>
    /// CR 107.4f / 601.2h — this cost with its Phyrexian pips paid: each pip in
    /// <paramref name="lifePips"/> (by colour, one entry per pip) is paid with 2
    /// life and leaves the mana cost; every other Phyrexian pip becomes a
    /// coloured pip of its colour. The result has no Phyrexian pip. The life is
    /// paid by the caller (<c>2 * lifePips.Count</c>).
    /// </summary>
    public ManaCost PayPhyrexian(IReadOnlyList<ManaColor> lifePips)
    {
        ArgumentNullException.ThrowIfNull(lifePips);
        if (PhyrexianPips.Count == 0) return this;
        if (!HasPhyrexianPips(lifePips))
            throw new ArgumentException("Every pip paid with life must be one of the cost's Phyrexian pips.", nameof(lifePips));
        var life = lifePips.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        int w = White, u = Blue, b = Black, r = Red, g = Green;
        var hybrid = HybridPips;
        // CR 107.4f — life pays a one-colour pip before a hybrid one of the
        // same colour, which keeps the hybrid's choice of mana.
        var paidWithLife = new bool[PhyrexianPips.Count];
        foreach (var hybridPass in new[] { false, true })
        {
            for (var i = 0; i < PhyrexianPips.Count; i++)
            {
                if (PartnerOf(i) != ManaColor.Generic != hybridPass) continue;
                if (life.TryGetValue(PhyrexianPips[i], out var n) && n > 0) { life[PhyrexianPips[i]] = n - 1; paidWithLife[i] = true; }
            }
        }
        for (var i = 0; i < PhyrexianPips.Count; i++)
        {
            if (paidWithLife[i]) continue;
            var pip = PhyrexianPips[i];
            if (PartnerOf(i) != ManaColor.Generic) { hybrid = hybrid.Append(new HybridPip(pip, PartnerOf(i), 0)).ToList(); continue; }
            switch (pip)
            {
                case ManaColor.White: w++; break;
                case ManaColor.Blue: u++; break;
                case ManaColor.Black: b++; break;
                case ManaColor.Red: r++; break;
                case ManaColor.Green: g++; break;
                default: throw new InvalidOperationException($"A Phyrexian pip of colour {pip} is not a coloured pip.");
            }
        }
        var paid = new ManaCost(Generic, w, u, b, r, g, XSymbols, hybrid, Array.Empty<ManaColor>(), Colorless, Snow,
            Array.Empty<ManaColor>());
        // CR 601.2b then 601.2f — the pips paid with life were announced before
        // the total was determined, so a minimum applies to the mana left:
        // Gut Shot under Trinisphere with its pip paid with life costs {3}.
        var manaLeft = paid.TotalValue;
        if (MinimumTotal > manaLeft)
            paid = paid.WithGeneric(paid.Generic + MinimumTotal - manaLeft);
        return SpendColors.Length == 0 ? paid : paid.WithSpendColors(SpendColors);
    }

    /// <summary>
    /// CR 107.4f — whether <paramref name="lifePips"/> names only Phyrexian pips
    /// of this cost (each colour at most as often as the cost has it).
    /// </summary>
    public bool HasPhyrexianPips(IReadOnlyList<ManaColor> lifePips) =>
        lifePips.GroupBy(c => c).All(g => PhyrexianPips.Count(p => p == g.Key) >= g.Count());

    /// <summary>
    /// CR 107.4f — every way to split this cost's Phyrexian pips between mana
    /// and life, as the colours paid with life, fewest life first (all mana
    /// first). Pips of one colour are interchangeable, so each split appears
    /// once. A cost with no Phyrexian pip has one split, the empty one.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<ManaColor>> PhyrexianSplits()
    {
        var byColor = PhyrexianPips.GroupBy(c => c).Select(g => (Color: g.Key, Count: g.Count())).ToList();
        var splits = new List<IReadOnlyList<ManaColor>>();
        Walk(0, new List<ManaColor>());
        return splits.OrderBy(s => s.Count).ToList();

        void Walk(int i, List<ManaColor> chosen)
        {
            if (i == byColor.Count) { splits.Add(chosen.ToList()); return; }
            for (var n = 0; n <= byColor[i].Count; n++)
            {
                var next = new List<ManaColor>(chosen);
                next.AddRange(Enumerable.Repeat(byColor[i].Color, n));
                Walk(i + 1, next);
            }
        }
    }

    public ManaCost WithColoredFoldedToGeneric()
    {
        var foldable = HybridPips.Where(h => h.Color1 != ManaColor.Colorless && h.Color2 != ManaColor.Colorless).ToList();
        var coloredPips = White + Blue + Black + Red + Green + foldable.Count;
        if (coloredPips == 0)
        {
            return this;
        }
        var keptHybrid = foldable.Count == 0 ? HybridPips : HybridPips.Except(foldable).ToList();

        // CR 107.4c — colorless ({C}) pips are NOT folded: "spend mana as
        // though it were any color" widens which COLOR satisfies a colored pip;
        // it never lets generic / colored mana pay a colorless pip (colorless
        // is a mana type, not a color). The {C} demand survives the fold.
        return new ManaCost(
            Generic + coloredPips,
            white: 0, blue: 0, black: 0, red: 0, green: 0,
            XSymbols, keptHybrid, PhyrexianPips, Colorless, Snow, PhyrexianPartners);
    }

    /// <summary>
    /// Convert to string representation.
    /// </summary>
    public override string ToString()
    {
        var parts = new List<string>();

        parts.AddRange(Enumerable.Repeat("X", XSymbols));

        // Colorless is a subset of Generic; the non-colorless remainder prints
        // as the generic number, the colorless portion as "C" pips (CR 107.4c).
        var genericOnly = PlainGeneric;
        if (genericOnly > 0)
        {
            parts.Add(genericOnly.ToString());
        }

        parts.AddRange(Enumerable.Repeat("C", Colorless));
        parts.AddRange(Enumerable.Repeat("S", Snow));
        parts.AddRange(Enumerable.Repeat("W", White));
        parts.AddRange(Enumerable.Repeat("U", Blue));
        parts.AddRange(Enumerable.Repeat("B", Black));
        parts.AddRange(Enumerable.Repeat("R", Red));
        parts.AddRange(Enumerable.Repeat("G", Green));

        return string.Join("", parts);
    }

    /// <summary>
    /// CR 107.4 — the cost in mana-symbol (brace) form, the one shape mana costs
    /// take on the wire: <c>{X}{2}{C}{W/U}{2/W}{G/P}{W}{U}{B}{R}{G}</c>. A zero
    /// cost with no X prints <c>{0}</c>. <see cref="ToString"/> keeps its legacy
    /// brace-less shape for logs and existing callers.
    /// </summary>
    public string ToBraceString() =>
        Brace(XSymbols, PlainGeneric, Colorless, Snow, HybridPips, PhyrexianSymbols(), White, Blue, Black, Red, Green);

    /// <summary>
    /// CR 601.2g-h — what is still unpaid once <paramref name="pool"/>'s floating
    /// mana is spent on this cost, in brace form (<c>{0}</c> when the pool covers
    /// it). Coloured pips take their own colour, {C} pips take colorless mana, and
    /// whatever is left pays {S} if it is snow mana (CR 107.4h), then generic
    /// (CR 106.1c). Hybrid and Phyrexian pips are
    /// shown unpaid: how they are paid is the player's choice.
    /// </summary>
    public string RemainingAfter(ManaCounts pool)
    {
        int w = Math.Max(0, White - pool.White), u = Math.Max(0, Blue - pool.Blue),
            b = Math.Max(0, Black - pool.Black), r = Math.Max(0, Red - pool.Red),
            g = Math.Max(0, Green - pool.Green), c = Math.Max(0, Colorless - pool.Colorless);
        var spent = (White - w) + (Blue - u) + (Black - b) + (Red - r) + (Green - g) + (Colorless - c);
        var snow = Math.Max(0, Snow - pool.SnowLeftAfter(this));
        var generic = Math.Max(0, PlainGeneric - (pool.Total - spent - (Snow - snow)));
        return Brace(0, generic, c, snow, HybridPips, PhyrexianSymbols(), w, u, b, r, g);
    }

    private static string Brace(int xSymbols, int generic, int colorless, int snow, IReadOnlyList<HybridPip> hybrid,
        IReadOnlyList<string> phyrexian, int w, int u, int b, int r, int g)
    {
        var s = new System.Text.StringBuilder();
        for (var i = 0; i < xSymbols; i++) s.Append("{X}");
        if (generic > 0) s.Append('{').Append(generic).Append('}');
        Repeat("C", colorless);
        Repeat("S", snow);
        foreach (var h in hybrid)
            s.Append('{').Append(h.GenericAlternative > 0 ? h.GenericAlternative.ToString() : Letter(h.Color1))
             .Append('/').Append(Letter(h.Color2)).Append('}');
        foreach (var p in phyrexian) s.Append(p);
        Repeat("W", w); Repeat("U", u); Repeat("B", b); Repeat("R", r); Repeat("G", g);
        return s.Length == 0 ? "{0}" : s.ToString();

        void Repeat(string pip, int n) { for (var i = 0; i < n; i++) s.Append('{').Append(pip).Append('}'); }
    }

    private static string Letter(ManaColor c) => c switch
    {
        ManaColor.White => "W", ManaColor.Blue => "U", ManaColor.Black => "B",
        ManaColor.Red => "R", ManaColor.Green => "G", ManaColor.Colorless => "C",
        _ => "",
    };

    public bool Equals(ManaCost? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        
        return Generic == other.Generic &&
               White == other.White &&
               Blue == other.Blue &&
               Black == other.Black &&
               Red == other.Red &&
               Green == other.Green &&
               Colorless == other.Colorless &&
               Snow == other.Snow &&
               XSymbols == other.XSymbols;
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as ManaCost);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Generic, White, Blue, Black, Red, Green, HashCode.Combine(Colorless, Snow), XSymbols);
    }

    public static bool operator ==(ManaCost? left, ManaCost? right)
    {
        return Equals(left, right);
    }

    public static bool operator !=(ManaCost? left, ManaCost? right)
    {
        return !Equals(left, right);
    }
}
