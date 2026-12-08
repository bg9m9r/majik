using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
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
///   (CR 613.3), then by timestamp (CR 613.7). Dependency (CR 613.8) is
///   structural step 6.4 (#4586) and replaces <c>ChooseNext</c> only;</item>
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
    public static CharacteristicsView Compute(BoardState board, IReadOnlyList<ActiveEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(effects);
        return new Pass(board, effects).Run();
    }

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

    /// <summary>A part that may apply in the current sublayer.</summary>
    private sealed record Candidate(
        EffectKey Key, ContinuousEffectDef Def, int PartIndex, Timestamp Timestamp, bool CharacteristicDefining, long Tiebreak);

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
        private int _abilitiesVersion;

        public Pass(BoardState board, IReadOnlyList<ActiveEffect> effects)
        {
            _board = board;
            _effects = effects;
            _rows = new ObjectCharacteristics[board.Objects.Length];
            for (var i = 0; i < _rows.Length; i++) _rows[i] = board.Objects[i].Printed;
            _working = new CharacteristicsView(board, _rows);
        }

        public CharacteristicsView Run()
        {
            foreach (var sublayer in Order)
            {
                // CR 613.4c: counters modify in 7c. Modifications commute, so
                // their place among the 7c effects does not matter; that they
                // come before a 7d switch does.
                if (sublayer == Sublayer.PtModify) ApplyPowerToughnessCounters();
                ApplySublayer(sublayer);
                // CR 305.6: the type line is settled, so each land has the mana
                // ability of each basic land type it has. Layer 6 can remove it.
                if (sublayer == Sublayer.Type) GiveBasicLandManaAbilities();
            }
            SettlePowerToughness();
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
                var next = ChooseNext(candidates);
                candidates.Remove(next);
                Apply(next);
            }
        }

        /// <summary>
        /// The next part to apply in a sublayer: characteristic-defining
        /// abilities first (CR 613.3), then timestamp order (CR 613.7), then
        /// the fixed order of the board. The one place dependency (CR 613.8,
        /// structural step 6.4) changes.
        /// </summary>
        private static Candidate ChooseNext(List<Candidate> candidates)
        {
            var best = candidates[0];
            for (var i = 1; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (Before(c, best)) best = c;
            }
            return best;

            static bool Before(Candidate a, Candidate b)
            {
                if (a.CharacteristicDefining != b.CharacteristicDefining) return a.CharacteristicDefining;
                var byStamp = a.Timestamp.CompareTo(b.Timestamp);
                return byStamp != 0 ? byStamp < 0 : a.Tiebreak < b.Tiebreak;
            }
        }

        private List<Candidate> Collect(Sublayer sublayer)
        {
            var found = new List<Candidate>();

            for (var i = 0; i < _effects.Count; i++)
            {
                var effect = _effects[i];
                AddParts(found, sublayer, new EffectKey(i, -1, null, -1), effect.Def, effect.Timestamp,
                    characteristicDefining: false, tiebreak: i);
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
                    if (!onBattlefield && !ability.CharacteristicDefining) continue;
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
                        var gives = ContinuousEffectDef.Of(Selector.Source, new LayerPart.Abilities(AbilityChange.AddKeywords(keyword)));
                        found.Add(new Candidate(key, gives, 0, obj.Counters[c].Since, false, Tiebreak(o, 512 + c)));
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

            return found;

            long Tiebreak(int obj, int ability) => _effects.Count + ((long)obj << 10) + ability;
        }

        private void AddParts(
            List<Candidate> found, Sublayer sublayer, EffectKey key, ContinuousEffectDef def,
            Timestamp timestamp, bool characteristicDefining, long tiebreak)
        {
            var parts = def.Parts;
            for (var p = 0; p < parts.Length; p++)
            {
                if (parts[p].Sublayer != sublayer || _applied.Contains((key, p))) continue;
                found.Add(new Candidate(key, def, p, timestamp, characteristicDefining, tiebreak));
            }
        }

        private void Apply(Candidate part)
        {
            var scope = ScopeOf(part.Key);
            if (!_started.TryGetValue(part.Key, out var running))
            {
                // CR 613.6: the set of objects is fixed now, in the view as the
                // layers so far leave it; CR 611.2c: an effect a spell or
                // ability created has had it fixed since it was created.
                IEnumerable<ObjectRef> affected =
                    part.Key.Created >= 0 && _effects[part.Key.Created].Locked is { } locked
                        ? locked
                        : part.Def.Affects.Select(scope);
                running = new Running(part, affected.Select(_board.IndexOf).Where(i => i >= 0).Distinct().ToArray());
                _started.Add(part.Key, running);
            }

            var layerPart = part.Def.Parts[part.PartIndex];
            var targets = running.Affected;
            // Every affected object is changed from the same view: what the
            // part does to one does not change what it does to the next.
            var changed = new ObjectCharacteristics[targets.Length];
            for (var t = 0; t < targets.Length; t++)
            {
                changed[t] = layerPart.Apply(
                    _rows[targets[t]], new PartContext(scope, _board.Objects[targets[t]], part.Timestamp));
            }
            for (var t = 0; t < targets.Length; t++)
            {
                if (_rows[targets[t]].Abilities != changed[t].Abilities) _abilitiesVersion++;
                _rows[targets[t]] = changed[t];
            }
            _applied.Add((part.Key, part.PartIndex));
        }

        /// <summary>The effect's source and its controller as the view has them now.</summary>
        private EffectScope ScopeOf(EffectKey key)
        {
            if (key.Created >= 0)
            {
                var effect = _effects[key.Created];
                return new EffectScope(_working, effect.Source, effect.Controller);
            }
            return new EffectScope(_working, _board.Objects[key.Bearer].Ref, _rows[key.Bearer].Controller);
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
