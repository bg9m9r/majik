using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Layers;

/// <summary>
/// CR 613 — the characteristics of every object of a board, computed in one
/// pass over effects that are data (structural step 6.2, #4584).
///
/// <para><see cref="Compute"/> is a pure function of its two arguments: it
/// reads no game, service or ambient state and changes nothing. Starting from
/// each object's copiable values, it goes through the sublayers in order
/// (CR 613.1, 613.4). In each it</para>
/// <list type="number">
///   <item>collects the parts that apply there: of the effects spells and
///   abilities created (<see cref="ActiveEffect"/>), and of the static
///   abilities the objects have <b>in the view so far</b>, so an ability
///   gained in layer 6 produces its effect in the same pass and one that was
///   removed produces none;</item>
///   <item>takes the next in order: characteristic-defining abilities first
///   (CR 613.3), then by timestamp (CR 613.7), unless one depends on another
///   (CR 613.8). Dependency is found, never declared: the engine tries the
///   other part on a copy of the rows and looks whether the first would still
///   exist, apply to the same objects and do the same to them
///   (<c>ChooseNext</c>, structural step 6.4, #4586);</item>
///   <item>applies it. An effect's affected set is evaluated in the view at
///   the moment its first part applies, and its later parts apply to the same
///   objects even if the ability that generates it has been removed in between
///   (CR 613.6);</item>
///   <item>collects again when an object's abilities changed.</item>
/// </list>
/// <para>The engine supplies what the rules, not an effect, add: the mana
/// ability of each basic land type after layer 4 (CR 305.6), keyword counters
/// in layer 6 (CR 122.1b, 613.7c), power and toughness counters in layer 7c
/// before any switch (CR 613.4c), and no power or toughness for a permanent
/// that is not a creature (CR 208.3).</para>
/// </summary>
public static class LayerEngine
{
    /// <param name="board">Every object before any effect, and the players.</param>
    /// <param name="effects">The effects in force that spells and abilities
    /// created. Static abilities' effects are found in <paramref name="board"/>.</param>
    public static CharacteristicsView Compute(BoardState board, IReadOnlyList<ActiveEffect> effects) =>
        Compute(board, effects, out _);

    internal static CharacteristicsView ComputeTypes(BoardState board, IReadOnlyList<ActiveEffect> effects) =>
        new Pass(board, effects).Run(Sublayer.Type);

    /// <summary><see cref="Compute(BoardState, IReadOnlyList{ActiveEffect})"/>, with what finding
    /// the order cost (CR 613.8).</summary>
    internal static CharacteristicsView Compute(BoardState board, IReadOnlyList<ActiveEffect> effects, out Work work)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(effects);
        var pass = new Pass(board, effects);
        var view = pass.Run();
        work = pass.Work;
        return view;
    }

    /// <summary>
    /// What one pass did to find the order of its effects (CR 613.8): the
    /// figures the ceiling tests and the timing probe read.
    /// </summary>
    /// <param name="Pairs">Times the engine asked whether one part depends on another.</param>
    /// <param name="TrialApplications">Of those, the times it had to try the other part on a
    /// copy of the rows to answer. The others were answered without: the first part reads
    /// nothing the other could change.</param>
    /// <param name="Dependencies">Times the answer was yes.</param>
    /// <param name="Loops">Times a part was taken from a dependency loop, by timestamp (CR 613.8b).</param>
    internal readonly record struct Work(int Pairs, int TrialApplications, int Dependencies, int Loops);

    private static readonly Sublayer[] Order =
    [
        Sublayer.Copy, Sublayer.Control, Sublayer.Text, Sublayer.Type, Sublayer.Color, Sublayer.Abilities,
        Sublayer.PtCda, Sublayer.PtSet, Sublayer.PtModify, Sublayer.PtSwitch,
    ];

    /// <summary>CR 305.6 — the basic land types, in a fixed order.</summary>
    private static readonly CardSubtype[] BasicLandTypes =
    [
        CardSubtype.Plains, CardSubtype.Island, CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Forest, CardSubtype.Wastes,
    ];

    /// <summary>
    /// Which effect a part belongs to: an effect a spell or ability created
    /// (its place in the list), a static ability's (the object it is on and the
    /// ability instance), or a keyword counter's (the object and the counter's
    /// place on it).
    /// </summary>
    private readonly record struct EffectKey(int Created, int Bearer, AbilityInstance? Ability, int Counter);

    /// <summary>
    /// A part that may apply in the current sublayer, with what the engine has
    /// worked out about it for the rows as they are: the objects its effect
    /// would apply to and what the part would make of each. Choosing the next
    /// part (CR 613.8) and applying it read the same answers.
    /// </summary>
    private sealed class Candidate(EffectKey key, ContinuousEffectDef def, int partIndex, Timestamp timestamp, bool characteristicDefining)
    {
        public EffectKey Key { get; } = key;
        public ContinuousEffectDef Def { get; } = def;
        public int PartIndex { get; } = partIndex;
        public Timestamp Timestamp { get; } = timestamp;
        public bool CharacteristicDefining { get; } = characteristicDefining;
        public LayerPart Part => Def.Parts[PartIndex];

        /// <summary>What the effect's selector reads from the rows of the view; all of them
        /// for a selector that does not say.</summary>
        public CharacteristicSet SelectorReads { get; } =
            def.Affects is ViewSelector inView ? inView.Reads : CharacteristicSet.All;

        /// <summary>The fixed order of the board, for equal stamps.</summary>
        public long Tiebreak;

        /// <summary>The objects the effect would apply to, for <see cref="TargetsYou"/> and the
        /// rows of <see cref="TargetsAt"/>; for any rows when finding them read none
        /// (<see cref="TargetsReadRows"/> false).</summary>
        public int[]? Targets;
        public PlayerRef TargetsYou;
        public int TargetsAt;
        public bool TargetsReadRows;

        /// <summary>What the part makes of each of <see cref="ResultsFor"/>, for the rows of
        /// <see cref="ResultsAt"/>; <see cref="ResultsReadRows"/> when working it out read
        /// any row but the one it changes.</summary>
        public ObjectCharacteristics[]? Results;
        public int[]? ResultsFor;
        public int ResultsAt;
        public bool ResultsReadRows;
    }

    /// <summary>An effect that has started to apply: its affected set is fixed (CR 613.6).</summary>
    private sealed record Running(Candidate First, int[] Affected);

    private sealed class Pass
    {
        private readonly BoardState _board;
        private readonly IReadOnlyList<ActiveEffect> _effects;
        private readonly ObjectCharacteristics[] _rows;
        private readonly CharacteristicsView _working;
        private readonly Dictionary<EffectKey, Running> _started = new();
        private readonly HashSet<(EffectKey Effect, int Part)> _applied = new();
        private Dictionary<(EffectKey Effect, int Part), Candidate>? _candidates;
        private int _abilitiesVersion;

        /// <summary>Counts the applications: what was worked out for one count holds until the next.</summary>
        private int _rowsVersion;

        // CR 613.8 — the rows as they would be with one part applied, for the questions that
        // need them, and the answers already given while one choice is made.
        private ObjectCharacteristics[]? _trialRows;
        private CharacteristicsView? _trial;
        private Candidate? _tried;
        private int _triedAt = -1;
        private bool _triedChanges;
        private sbyte[] _answers = [];
        private int _pairs, _trials, _dependencies, _loops;

        public Pass(BoardState board, IReadOnlyList<ActiveEffect> effects)
        {
            _board = board;
            _effects = effects;
            _rows = new ObjectCharacteristics[board.Objects.Length];
            for (var i = 0; i < _rows.Length; i++) _rows[i] = board.Objects[i].Printed;
            _working = new CharacteristicsView(board, _rows, countsReads: true);
        }

        public Work Work => new(_pairs, _trials, _dependencies, _loops);

        public CharacteristicsView Run(Sublayer through = Sublayer.PtSwitch)
        {
            foreach (var sublayer in Order)
            {
                if (sublayer > through) break;
                // CR 613.4c: counters modify in 7c. Modifications commute, so
                // their place among the 7c effects does not matter; that they
                // come before a 7d switch does.
                if (sublayer == Sublayer.PtModify) ApplyPowerToughnessCounters();
                ApplySublayer(sublayer);
                // CR 305.6: the type line is settled, so each land has the mana
                // ability of each basic land type it has. Layer 6 can remove it.
                if (sublayer == Sublayer.Type)
                {
                    DropCreatureTypes();
                    GiveBasicLandManaAbilities();
                }
                // The engine's own steps change rows too.
                _rowsVersion++;
            }
            if (through >= Sublayer.PtSwitch) SettlePowerToughness();
            return new CharacteristicsView(_board, (ObjectCharacteristics[])_rows.Clone());
        }

        private void ApplySublayer(Sublayer sublayer)
        {
            List<Candidate>? candidates = null;
            var collectedAt = -1;
            while (true)
            {
                // A part applied in this sublayer may have added or removed an
                // ability, and with it the effect of a static ability.
                if (candidates is null || collectedAt != _abilitiesVersion)
                {
                    candidates = Collect(sublayer);
                    collectedAt = _abilitiesVersion;
                }
                if (candidates.Count == 0) return;
                // CR 613.8c: the order is worked out again after each part.
                var next = ChooseNext(candidates);
                candidates.Remove(next);
                Apply(next);
            }
        }

        // ---- CR 613.8: which part applies next ----

        /// <summary>
        /// The next part to apply in a sublayer. <paramref name="candidates"/>
        /// are in the order of the rules without dependency:
        /// characteristic-defining abilities first (CR 613.3), then timestamp
        /// (CR 613.7), then the fixed order of the board.
        /// <para>CR 613.8b: a part that depends on others waits until they have
        /// applied, and the parts of a dependency loop apply in timestamp order.
        /// So the next part is the first, in that order, that waits for nothing
        /// outside a loop it is in. A loop waits as one: while any of its parts
        /// depends on a part outside it, none of them is next. (The rule says
        /// only that a loop's parts apply in timestamp order; this is the
        /// reading that keeps every dependency that can be kept.)</para>
        /// </summary>
        private Candidate ChooseNext(List<Candidate> candidates)
        {
            var n = candidates.Count;
            if (n == 1) return candidates[0];
            if (_answers.Length < n * n) _answers = new sbyte[n * n];
            else Array.Clear(_answers, 0, n * n);

            for (var i = 0; i < n; i++)
            {
                var waits = false;
                for (var j = 0; j < n && !waits; j++) waits = Depends(candidates, i, j);
                if (!waits) return candidates[i];
                if (!InALoopThatWaitsForNothingOutside(candidates, i)) continue;
                _loops++;
                return candidates[i];
            }
            // Not reached: among parts that wait for one another, some loop waits for nothing outside itself.
            return candidates[0];
        }

        /// <summary>Whether part <paramref name="i"/> depends on part <paramref name="j"/>, asked once per choice.</summary>
        private bool Depends(List<Candidate> candidates, int i, int j)
        {
            if (i == j) return false;
            ref var answer = ref _answers[i * candidates.Count + j];
            if (answer == 0) answer = DependsOn(candidates[i], candidates[j]) ? (sbyte)1 : (sbyte)-1;
            return answer > 0;
        }

        /// <summary>CR 613.8b — every part <paramref name="i"/> waits for, directly or through
        /// others, waits for <paramref name="i"/> in turn.</summary>
        private bool InALoopThatWaitsForNothingOutside(List<Candidate> candidates, int i)
        {
            var waitsFor = WaitsFor(candidates, i);
            for (var j = 0; j < waitsFor.Length; j++)
                if (waitsFor[j] && j != i && !WaitsFor(candidates, j)[i]) return false;
            return true;
        }

        /// <summary>The parts <paramref name="from"/> waits for, directly or through others.</summary>
        private bool[] WaitsFor(List<Candidate> candidates, int from)
        {
            var n = candidates.Count;
            var reached = new bool[n];
            var open = new Stack<int>();
            open.Push(from);
            while (open.Count > 0)
            {
                var at = open.Pop();
                for (var j = 0; j < n; j++)
                {
                    if (reached[j] || !Depends(candidates, at, j)) continue;
                    reached[j] = true;
                    open.Push(j);
                }
            }
            return reached;
        }

        /// <summary>
        /// CR 613.8a — whether <paramref name="a"/> depends on <paramref name="b"/>:
        /// both apply in this sublayer; neither or both are from a
        /// characteristic-defining ability; and applying <paramref name="b"/>
        /// would change the existence (or the text: a changed ability is another
        /// ability) of <paramref name="a"/>'s effect, what it applies to, or what
        /// it does to any of those objects.
        /// <para>Found by trying <paramref name="b"/> on a copy of the rows. "What
        /// it does" is the part as a function of the object it changes: the
        /// values it takes from the rest of the view, from its source and from
        /// "you". So it is asked what it makes of each object as that object is
        /// now, once reading the view as it is and once as it would be. An effect
        /// that does the same thing to an object <paramref name="b"/> has changed
        /// ("loses all abilities" after a grant) does not depend on
        /// <paramref name="b"/>, though the outcome differs.</para>
        /// <para>The trial is skipped where it cannot change the answer. What
        /// <paramref name="b"/>'s layer lets it change (<see cref="LayerPart.Changes"/>;
        /// CR 613.1, 613.4) is nothing <paramref name="a"/> reads: a part that
        /// changes power and toughness cannot change which permanents are
        /// "creatures you control", so two anthems are never tried on each other.
        /// Or what <paramref name="a"/> was worked out from read no row at all,
        /// and its "you" stays.</para>
        /// </summary>
        private bool DependsOn(Candidate a, Candidate b)
        {
            // Two parts of one effect are one effect.
            if (a.CharacteristicDefining != b.CharacteristicDefining || a.Key == b.Key) return false;
            _pairs++;
            var changes = b.Part.Changes;
            var started = _started.ContainsKey(a.Key);
            // A static ability's effect exists while its object has the ability, and its
            // "you" is that object's controller: both are on one row.
            var bearer = a.Key.Created < 0 ? a.Key.Bearer : -1;
            // CR 613.6: an effect that has started goes on without its ability.
            var existenceAtStake = bearer >= 0 && !started && a.Key.Ability is not null
                                   && (changes & CharacteristicSet.Abilities) != 0;
            var youAtStake = bearer >= 0 && (changes & CharacteristicSet.Controller) != 0;
            // CR 613.6, 611.2c: a set that is fixed does not change.
            var setReads = !started && !IsLocked(a.Key) && (a.SelectorReads & changes) != 0;
            var doingReads = (a.Part.Reads & changes) != 0;
            if (!existenceAtStake && !youAtStake && !setReads && !doingReads) return false;

            var targetsOfB = TargetsNow(b);
            if (targetsOfB.Length == 0) return false;

            var tried = false;
            var youChanges = false;
            if ((existenceAtStake || youAtStake) && Array.IndexOf(targetsOfB, bearer) >= 0)
            {
                tried = true;
                _trials++;
                var now = _rows[bearer];
                var then = RowAfter(b, bearer);
                if (existenceAtStake && then.Abilities != now.Abilities && !then.Abilities.Contains(a.Key.Ability!))
                    return Found();
                youChanges = then.Controller != now.Controller;
            }

            var targets = TargetsNow(a);
            var results = ResultsNow(a);
            var setMayChange = (setReads && a.TargetsReadRows) || (youChanges && !started && !IsLocked(a.Key));
            var doingMayChange = (doingReads && a.ResultsReadRows) || youChanges;
            if (!setMayChange && !doingMayChange) return false;

            if (!tried) _trials++;
            if (!TryOn(b)) return false;
            var scope = ScopeOf(a.Key, _trial!, _trialRows!);
            if (setMayChange && !SameObjects(targets, Select(a, scope))) return Found();
            if (doingMayChange)
            {
                var part = a.Part;
                for (var t = 0; t < targets.Length; t++)
                {
                    var with = part.Apply(_rows[targets[t]], new PartContext(scope, _board.Objects[targets[t]], a.Timestamp));
                    if (!results[t].SameAs(with)) return Found();
                }
            }
            return false;

            bool Found()
            {
                _dependencies++;
                return true;
            }
        }

        private bool IsLocked(EffectKey key) => key.Created >= 0 && _effects[key.Created].Locked is not null;

        /// <summary>The objects <paramref name="part"/>'s effect applies to if it applies now.</summary>
        private int[] TargetsNow(Candidate part)
        {
            // CR 613.6: fixed since its first part applied.
            if (_started.TryGetValue(part.Key, out var running)) return running.Affected;
            var you = YouOf(part.Key, _rows);
            if (part.Targets is { } known && part.TargetsYou == you && (!part.TargetsReadRows || part.TargetsAt == _rowsVersion))
                return known;

            int[] targets;
            var reads = _working.Reads;
            if (part.Key.Created >= 0 && _effects[part.Key.Created].Locked is { } locked)
            {
                // CR 611.2c: an effect a spell or ability created has had its set
                // fixed since it was created.
                targets = Indexes(locked);
            }
            else
            {
                // CR 613.6: the set is read in the view as the layers so far leave it.
                targets = Select(part, ScopeOf(part.Key, _working, _rows));
            }
            part.Targets = targets;
            part.TargetsYou = you;
            part.TargetsAt = _rowsVersion;
            part.TargetsReadRows = _working.Reads != reads;
            return targets;
        }

        private int[] Select(Candidate part, EffectScope scope) => Indexes(part.Def.Affects.Select(scope));

        private int[] Indexes(IReadOnlyList<ObjectRef> objects)
        {
            if (objects.Count == 0) return [];
            var found = new List<int>(objects.Count);
            for (var i = 0; i < objects.Count; i++)
            {
                var index = _board.IndexOf(objects[i]);
                if (index >= 0 && !found.Contains(index)) found.Add(index);
            }
            return found.ToArray();
        }

        /// <summary>What <paramref name="part"/> makes of each object its effect applies to, if
        /// it applies now. Every object is changed from the same view: what the part does to
        /// one does not change what it does to the next.</summary>
        private ObjectCharacteristics[] ResultsNow(Candidate part)
        {
            var targets = TargetsNow(part);
            if (part.Results is { } known && ReferenceEquals(part.ResultsFor, targets) && part.ResultsAt == _rowsVersion)
                return known;

            var scope = ScopeOf(part.Key, _working, _rows);
            var layerPart = part.Part;
            var results = new ObjectCharacteristics[targets.Length];
            var reads = _working.Reads;
            for (var t = 0; t < targets.Length; t++)
            {
                results[t] = layerPart.Apply(
                    _rows[targets[t]], new PartContext(scope, _board.Objects[targets[t]], part.Timestamp));
            }
            part.Results = results;
            part.ResultsFor = targets;
            part.ResultsAt = _rowsVersion;
            part.ResultsReadRows = _working.Reads != reads;
            return results;
        }

        /// <summary>The row of <paramref name="index"/> with <paramref name="part"/> applied now.</summary>
        private ObjectCharacteristics RowAfter(Candidate part, int index)
        {
            var targets = TargetsNow(part);
            var at = Array.IndexOf(targets, index);
            if (at < 0) return _rows[index];
            if (part.Results is { } known && ReferenceEquals(part.ResultsFor, targets) && part.ResultsAt == _rowsVersion)
                return known[at];
            return part.Part.Apply(
                _rows[index], new PartContext(ScopeOf(part.Key, _working, _rows), _board.Objects[index], part.Timestamp));
        }

        /// <summary>Puts the rows as they would be with <paramref name="part"/> applied now in
        /// the trial view. False when it would change nothing.</summary>
        private bool TryOn(Candidate part)
        {
            if (ReferenceEquals(_tried, part) && _triedAt == _rowsVersion) return _triedChanges;
            var targets = TargetsNow(part);
            var results = ResultsNow(part);
            _trialRows ??= new ObjectCharacteristics[_rows.Length];
            _trial ??= new CharacteristicsView(_board, _trialRows);
            Array.Copy(_rows, _trialRows, _rows.Length);
            var changes = false;
            for (var t = 0; t < targets.Length; t++)
            {
                if (_rows[targets[t]].SameAs(results[t])) continue;
                _trialRows[targets[t]] = results[t];
                changes = true;
            }
            _tried = part;
            _triedAt = _rowsVersion;
            _triedChanges = changes;
            return changes;
        }

        private static bool SameObjects(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            if (a.AsSpan().SequenceEqual(b)) return true;
            foreach (var index in a)
                if (Array.IndexOf(b, index) < 0) return false;
            return true;
        }

        // ---- The parts of a sublayer ----

        private List<Candidate> Collect(Sublayer sublayer)
        {
            var found = new List<Candidate>();

            for (var i = 0; i < _effects.Count; i++)
            {
                var effect = _effects[i];
                // CR 613.7n: on an equal stamp, an effect of a static ability of an object
                // comes before one a resolving spell or ability created, so the created
                // effects are ordered after every static ability of the board.
                AddParts(found, sublayer, new EffectKey(i, -1, null, -1), effect.Def, effect.Timestamp,
                    characteristicDefining: false, tiebreak: ((long)_board.Objects.Length << 10) + i);
            }

            HashSet<EffectKey>? present = _started.Count > 0 ? new HashSet<EffectKey>() : null;
            var objects = _board.Objects;
            for (var o = 0; o < objects.Length; o++)
            {
                var obj = objects[o];
                var onBattlefield = obj.Zone == ZoneType.Battlefield;
                var abilities = _rows[o].Abilities;
                for (var a = 0; a < abilities.Length; a++)
                {
                    if (abilities[a].Def is not AbilityDef.Static ability) continue;
                    // CR 113.6: a static ability functions on the battlefield;
                    // a characteristic-defining one everywhere (CR 604.3).
                    if (!ability.FunctionsWhileIn(obj.Zone)) continue;
                    var key = new EffectKey(-1, o, abilities[a], -1);
                    present?.Add(key);
                    AddParts(found, sublayer, key, ability.Effect,
                        Timestamp.Later(obj.Timestamp, abilities[a].Since),   // CR 613.7a
                        ability.CharacteristicDefining, Tiebreak(o, a));
                }

                if (sublayer == Sublayer.Abilities && onBattlefield)
                {
                    for (var c = 0; c < obj.Counters.Length; c++)
                    {
                        // CR 122.1b: a keyword counter gives the object that
                        // keyword, with the counter's stamp (CR 613.7c).
                        if (obj.Counters[c].Count <= 0 || CounterRules.Keyword(obj.Counters[c].Kind) is not { } keyword) continue;
                        var key = new EffectKey(-1, o, null, c);
                        if (_applied.Contains((key, 0))) continue;
                        var gives = Known(key, 0) ?? Remember(new Candidate(
                            key, ContinuousEffectDef.Of(Selector.Source, new LayerPart.Abilities(AbilityChange.AddKeywords(keyword))),
                            0, obj.Counters[c].Since, characteristicDefining: false));
                        gives.Tiebreak = Tiebreak(o, 512 + c);
                        found.Add(gives);
                    }
                }
            }

            // CR 613.6: an effect that started to apply goes on in its later
            // sublayers even though the ability that generates it is gone.
            foreach (var running in _started.Values)
            {
                var first = running.First;
                if (first.Key.Ability is null || present!.Contains(first.Key)) continue;
                AddParts(found, sublayer, first.Key, first.Def, first.Timestamp, first.CharacteristicDefining, first.Tiebreak);
            }

            InOrder(found);
            return found;

            long Tiebreak(int obj, int ability) => ((long)obj << 10) + ability;
        }

        private void AddParts(
            List<Candidate> found, Sublayer sublayer, EffectKey key, ContinuousEffectDef def,
            Timestamp timestamp, bool characteristicDefining, long tiebreak)
        {
            var parts = def.Parts;
            for (var p = 0; p < parts.Length; p++)
            {
                if (parts[p].Sublayer != sublayer || _applied.Contains((key, p))) continue;
                var candidate = Known(key, p) ?? Remember(new Candidate(key, def, p, timestamp, characteristicDefining));
                candidate.Tiebreak = tiebreak;
                found.Add(candidate);
            }
        }

        /// <summary>The one candidate of a part for the whole pass: what was worked out about it
        /// is kept when the sublayer's parts are collected again.</summary>
        private Candidate? Known(EffectKey key, int part) =>
            _candidates is not null && _candidates.TryGetValue((key, part), out var known) ? known : null;

        private Candidate Remember(Candidate candidate)
        {
            (_candidates ??= new Dictionary<(EffectKey, int), Candidate>()).Add((candidate.Key, candidate.PartIndex), candidate);
            return candidate;
        }

        /// <summary>CR 613.3, 613.7 — characteristic-defining abilities first, then by timestamp,
        /// then the fixed order of the board; the parts of one effect in the order it lists
        /// them. Parts that tie throughout keep the order they were found in.</summary>
        private static void InOrder(List<Candidate> parts)
        {
            for (var i = 1; i < parts.Count; i++)
            {
                var part = parts[i];
                var at = i;
                while (at > 0 && Before(part, parts[at - 1]))
                {
                    parts[at] = parts[at - 1];
                    at--;
                }
                parts[at] = part;
            }

            static bool Before(Candidate a, Candidate b)
            {
                if (a.CharacteristicDefining != b.CharacteristicDefining) return a.CharacteristicDefining;
                var byStamp = a.Timestamp.CompareTo(b.Timestamp);
                if (byStamp != 0) return byStamp < 0;
                if (a.Tiebreak != b.Tiebreak) return a.Tiebreak < b.Tiebreak;
                return a.Key == b.Key && a.PartIndex < b.PartIndex;
            }
        }

        private void Apply(Candidate part)
        {
            // What choosing worked out is what applies: nothing changed in between.
            var targets = TargetsNow(part);
            var changed = ResultsNow(part);
            // CR 613.6: the set of objects is fixed now, for the effect's later parts.
            if (!_started.ContainsKey(part.Key)) _started.Add(part.Key, new Running(part, targets));

            for (var t = 0; t < targets.Length; t++)
            {
                if (_rows[targets[t]].Abilities != changed[t].Abilities) _abilitiesVersion++;
                _rows[targets[t]] = changed[t];
            }
            _applied.Add((part.Key, part.PartIndex));
            _rowsVersion++;
        }

        /// <summary>"You" for an effect: the controller of the spell or ability that created it,
        /// or the controller, in <paramref name="rows"/>, of the object whose ability it is.</summary>
        private PlayerRef YouOf(EffectKey key, ObjectCharacteristics[] rows) =>
            key.Created >= 0 ? _effects[key.Created].Controller : rows[key.Bearer].Controller;

        /// <summary>The effect's source and its controller as <paramref name="view"/> has them.</summary>
        private EffectScope ScopeOf(EffectKey key, CharacteristicsView view, ObjectCharacteristics[] rows) =>
            new(view, key.Created >= 0 ? _effects[key.Created].Source : _board.Objects[key.Bearer].Ref, YouOf(key, rows));

        /// <summary>CR 205.3d — an object that is no creature and not kindred
        /// once layer 4 has applied has no creature types.</summary>
        private void DropCreatureTypes()
        {
            for (var o = 0; o < _rows.Length; o++)
            {
                var row = _rows[o];
                // Overlaps walks the row's few subtypes, not every creature type.
                if (row.Subtypes.IsEmpty || row.Types.CanHaveCreatureTypes()
                    || !_board.CreatureTypes.Overlaps(row.Subtypes)) continue;
                _rows[o] = row with { Subtypes = row.Subtypes.Except(_board.CreatureTypes) };
            }
        }

        private void GiveBasicLandManaAbilities()
        {
            var objects = _board.Objects;
            for (var o = 0; o < objects.Length; o++)
            {
                if (objects[o].Zone != ZoneType.Battlefield) continue;
                var row = _rows[o];
                if (!row.Types.Contains(CardType.Land) || row.Subtypes.IsEmpty) continue;
                var abilities = row.Abilities;
                foreach (var landType in BasicLandTypes)
                {
                    if (!row.Subtypes.Contains(landType)) continue;
                    var has = false;
                    foreach (var ability in abilities)
                        if (ability.Def is AbilityDef.BasicLandMana mana && mana.LandType == landType) { has = true; break; }
                    if (!has) abilities = abilities.Add(AbilityInstance.Printed(new AbilityDef.BasicLandMana(landType)));
                }
                if (abilities != row.Abilities) _rows[o] = row with { Abilities = abilities };
            }
        }

        private void ApplyPowerToughnessCounters()
        {
            var objects = _board.Objects;
            for (var o = 0; o < objects.Length; o++)
            {
                var obj = objects[o];
                if (obj.Counters.IsEmpty || obj.Zone != ZoneType.Battlefield) continue;
                int power = 0, toughness = 0;
                foreach (var counter in obj.Counters)
                {
                    if (!CounterRules.TryPowerToughness(counter.Kind, out var p, out var t)) continue;
                    power += p * counter.Count;
                    toughness += t * counter.Count;
                }
                if (power == 0 && toughness == 0) continue;
                var row = _rows[o];
                _rows[o] = row with { Power = (row.Power ?? 0) + power, Toughness = (row.Toughness ?? 0) + toughness };
            }
        }

        /// <summary>CR 208.3 — a permanent that is not a creature has no power
        /// or toughness, whatever is printed on it (a Vehicle) or was added to
        /// it; a creature that nothing gave a power or toughness has 0.</summary>
        private void SettlePowerToughness()
        {
            var objects = _board.Objects;
            for (var o = 0; o < objects.Length; o++)
            {
                if (objects[o].Zone != ZoneType.Battlefield) continue;
                var row = _rows[o];
                if (row.Types.Contains(CardType.Creature))
                {
                    if (row.Power is null || row.Toughness is null)
                        _rows[o] = row with { Power = row.Power ?? 0, Toughness = row.Toughness ?? 0 };
                }
                else if (row.Power is not null || row.Toughness is not null)
                {
                    _rows[o] = row with { Power = null, Toughness = null };
                }
            }
        }
    }
}
