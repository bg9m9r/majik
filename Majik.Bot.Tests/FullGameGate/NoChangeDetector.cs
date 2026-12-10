using System.Collections;
using System.Reflection;
using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Spells;
using Majik.Core.Zones;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Watches one gate game for three things a crash or zone check does not see:
/// <list type="bullet">
/// <item><c>NoChange|Cast|name</c>: an instant or sorcery that was cast and
/// resolved (CR 608.2) without changing the game beyond its own card moving
/// and mana being spent.</item>
/// <item><c>NoChange|Reversed|name</c>: a card moved to the stack to be cast
/// (CR 601.2a) that went back without ever becoming cast (CR 601.2i), so the
/// cast was undone (CR 731.1).</item>
/// <item><c>NoChange|Activation|name</c>: an activated ability of that card
/// (CR 602) that resolved without changing the game.</item>
/// </list>
/// "The game" is a fingerprint: each player's life, loss, mana pool, counters and the
/// instance ids in every zone (library order included); for each permanent
/// its controller, tapped state, counters, power, toughness and damage as the
/// game computes them (CR 613), keywords, attachment and regeneration shields;
/// a granted flashback on a card (CR 702.34); the other objects
/// on the stack; and the size of the engine's per-game registries (continuous and
/// replacement effects, registered and pending triggers, and the ambient rule
/// registries) — so an effect that lasts "until end of turn" or a delayed
/// trigger counts as a change.
///
/// <para>The state a stack object is compared against is taken when it was
/// put on the stack and again after anything above it is cast, activated or
/// resolves, so responses and triggers above it do not count as its own
/// change. State-based actions after a resolution above it can still count,
/// so the detector can miss a spell that did nothing; it does not report one
/// that changed the fingerprint.</para>
/// </summary>
public sealed class NoChangeDetector
{
    private readonly GameFacade _facade;
    private readonly object _gate = new();
    private readonly Dictionary<object, Stack<Snapshot>> _pending = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ICard> _movedToStack = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _seatCounts = new(StringComparer.Ordinal);

    private sealed record Snapshot(Dictionary<string, string> State);

    public NoChangeDetector(GameFacade facade)
    {
        _facade = facade;
        var bus = facade.EventBus;
        bus.Subscribe<CardMovedEvent>(OnMoved);
        bus.Subscribe<SpellCastEvent>(e => Push(e.Spell, e.Spell.Card));
        bus.Subscribe<AbilityActivatedEvent>(e => Push(e.Ability, null));
        bus.Subscribe<SpellCounteredEvent>(e => { lock (_gate) Pop(e.CounteredSpell); });
        bus.Subscribe<StackObjectResolvedEvent>(OnResolved);
    }

    /// <summary>Signature → how many times it happened in this game.</summary>
    public IReadOnlyDictionary<string, int> Counts
    {
        get { lock (_gate) return new Dictionary<string, int>(_counts, StringComparer.Ordinal); }
    }

    /// <summary>"A|signature" or "B|signature" → how many of that signature's actions
    /// the first (A) or second (B) seat controlled (#4333: the validated deck's own).</summary>
    public IReadOnlyDictionary<string, int> SeatCounts
    {
        get { lock (_gate) return new Dictionary<string, int>(_seatCounts, StringComparer.Ordinal); }
    }

    private void OnMoved(CardMovedEvent e)
    {
        lock (_gate)
        {
            if (e.ToZone == ZoneType.Stack) _movedToStack.Add(e.Card);
            else if (e.FromZone == ZoneType.Stack && _movedToStack.Remove(e.Card)) Count("Reversed", e.Card.Name, e.Card.Owner);
        }
    }

    private void Push(object stackObject, ICard? card)
    {
        lock (_gate)
        {
            if (card is not null) _movedToStack.Remove(card);
            // Registered first, so the fingerprint leaves it off the stack.
            if (!_pending.TryGetValue(stackObject, out var s)) _pending[stackObject] = s = new Stack<Snapshot>();
            var now = new Snapshot(Fingerprint(card));
            Refresh(now);
            s.Push(now);
        }
    }

    private void OnResolved(StackObjectResolvedEvent e)
    {
        lock (_gate)
        {
            var top = e.StackObject;
            var card = (top as ISpell)?.Card;
            if (Pop(top) is { } before)
            {
                var after = Fingerprint(card);
                var judged = top switch
                {
                    ISpell spell when spell.Card.HasType(CardType.Instant) || spell.Card.HasType(CardType.Sorcery)
                        => ("Cast", spell.Card.Name),
                    // CR 606.4 — a "+N" loyalty ability's cost already changed the planeswalker.
                    ActivatedAbility { RaisedLoyaltyAsCost: true } => default((string, string)?),
                    IActivatedAbility ability when SourceName(ability) is { } name => ("Activation", name),
                    _ => default((string, string)?),
                };
                if (judged is { } j && Same(before.State, after)) Count(j.Item1, j.Item2, (top as Majik.Core.Stack.IStackObject)?.Controller);
            }
            // Anything still waiting below is compared against the state after this.
            if (_pending.Count > 0) Refresh(new Snapshot(Fingerprint(null)));
        }
    }

    private Snapshot? Pop(object stackObject)
    {
        if (!_pending.TryGetValue(stackObject, out var s) || s.Count == 0) return null;
        var top = s.Pop();
        if (s.Count == 0) _pending.Remove(stackObject);
        return top;
    }

    private void Refresh(Snapshot now)
    {
        foreach (var s in _pending.Values)
        {
            var n = s.Count;
            s.Clear();
            for (var i = 0; i < n; i++) s.Push(now);
        }
    }

    private void Count(string kind, string name, Majik.Core.Players.Player? controller)
    {
        var key = $"NoChange|{kind}|{name}";
        _counts[key] = _counts.GetValueOrDefault(key) + 1;
        var seat = ReferenceEquals(controller, _facade.Alice) ? "A" : ReferenceEquals(controller, _facade.Bob) ? "B" : "?";
        _seatCounts[$"{seat}|{key}"] = _seatCounts.GetValueOrDefault($"{seat}|{key}") + 1;
    }

    private static string? SourceName(IActivatedAbility a) => a.Source switch
    {
        ICard c => c.Name,
        _ => null,
    };

    /// <summary>Equal fingerprints. The resolving spell's own card is left out
    /// of both when they are taken.</summary>
    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private static readonly ZoneType[] Zones =
        { ZoneType.Hand, ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Command };

    private static readonly CounterType[] CounterTypes = typeof(CounterType)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(fi => fi.FieldType == typeof(CounterType)).Select(fi => (CounterType)fi.GetValue(null)!).ToArray();

    private Dictionary<string, string> Fingerprint(ICard? exclude)
    {
        var fp = new Dictionary<string, string>(StringComparer.Ordinal);
        var f = _facade;
        foreach (var (who, p) in new[] { ("A", f.Alice), ("B", f.Bob) })
        {
            fp[$"{who} life"] = p.LifeTotal.ToString();
            // CR 704.5b: a draw from an empty library changes this flag during resolution.
            // The player loses at the following state-based action check.
            fp[$"{who} drew from empty library"] = p.TriedToDrawFromEmptyLibrary.ToString();
            fp[$"{who} lost"] = p.HasLost.ToString();
            // CR 106.4 — mana a spell or ability adds stays in the pool until
            // the step ends, so a ritual's whole effect is here.
            fp[$"{who} mana pool"] = p.ManaPool.ToString();
            foreach (var t in CounterTypes)
                if (p.GetCounters(t) is var n && n != 0) fp[$"{who} {t.Name}"] = n.ToString();
            foreach (var z in Zones)
            {
                IReadOnlyList<ICard> cards;
                try { cards = p.Zones.GetZone(z).GetCards().ToList(); }
                catch (KeyNotFoundException) { continue; }
                fp[$"{who} {z}"] = string.Join(",", cards.Where(c => !ReferenceEquals(c, exclude)).Select(CardKey));
                if (z != ZoneType.Battlefield) continue;
                foreach (var c in cards.OfType<Permanent>())
                    fp[$"{who} {c.InstanceId:N}"] = Describe(c);
            }
        }
        foreach (var (k, v) in Registries.Counts(f)) fp[k] = v.ToString();
        // The other objects on the stack: countering a triggered ability
        // changes nothing else (CR 701.6b). Objects being judged are left out
        // (the resolving one is gone after it resolves).
        fp["stack"] = string.Join(",", LiveStack(f).GetAll()
            .Where(o => !_pending.ContainsKey(o))
            .Select(o => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o).ToString()));
        return fp;
    }

    // A card's id, marked when it has been granted flashback (CR 702.34): the
    // grant is the whole effect of a spell like Flashback.
    private static string CardKey(ICard c) =>
        c.InstanceId.ToString("N") + (c is Card k && k.RuntimeFlashbackCost != null ? "+fb" : "");

    // The facade keeps its stack internal; the gate reads it for the fingerprint.
    private static readonly PropertyInfo LiveStackProperty = typeof(GameFacade)
        .GetProperty("LiveStack", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("GameFacade.LiveStack not found");

    private static Majik.Core.Stack.Stack LiveStack(GameFacade f) => (Majik.Core.Stack.Stack)LiveStackProperty.GetValue(f)!;

    private string Describe(Permanent c)
    {
        var parts = new List<string> { c.IsTapped ? "T" : "U", c.Controller?.Name ?? "-" };
        // CR 400.7: a permanent that left and came back (a flicker) is a new object.
        parts.Add("zc" + c.ZoneChangeCount);
        foreach (var (t, n) in c.Counters.All.OrderBy(x => x.Key.Name, StringComparer.Ordinal))
            if (n != 0) parts.Add($"{t.Name}={n}");
        if (c is Creature cr)
        {
            try
            {
                var cc = _facade.ContinuousEffects.Compute(cr);
                parts.Add($"{cc.Power}/{cc.Toughness} d{cr.Damage}");
                parts.Add(string.Join("+", _facade.ContinuousEffects.EffectiveKeywords(cr).OrderBy(k => k, StringComparer.Ordinal)));
            }
            catch (Exception) { parts.Add($"{cr.GetPower()}/{cr.GetToughness()} d{cr.Damage}"); }
        }
        if (c.AttachedTo is { } a) parts.Add("on " + a.InstanceId.ToString("N"));
        if (c.RegenerationShieldCount > 0) parts.Add("regen=" + c.RegenerationShieldCount);
        parts.Add(string.Join("+", c.CardTypes));
        return string.Join(" ", parts);
    }

    /// <summary>Collection sizes of the per-game engine registries.</summary>
    private static class Registries
    {
        // "A spell was cast this turn" bookkeeping changes on every cast; it is
        // not an effect of the spell.
        private static readonly string[] CastingCounters = { "SpellsCastThisTurn", "NonartifactSpellsCastThisTurn" };

        private static readonly Lazy<IReadOnlyList<(string Name, object Store, PropertyInfo Current)>> Ambient = new(() =>
        {
            var list = new List<(string, object, PropertyInfo)>();
            foreach (var t in typeof(Card).Assembly.GetTypes())
            {
                var field = t.GetField("_ambient", BindingFlags.Static | BindingFlags.NonPublic);
                if (field?.FieldType is not { IsGenericType: true } ft || ft.GetGenericTypeDefinition().Name != "AmbientRegistryStore`1") continue;
                var store = field.GetValue(null);
                var current = ft.GetProperty("Current", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (store is not null && current is not null) list.Add((t.Name, store, current));
            }
            return list;
        });

        private static readonly Dictionary<Type, FieldInfo[]> Fields = new();

        public static IEnumerable<(string Key, int Count)> Counts(GameFacade f)
        {
            foreach (var (name, store, current) in Ambient.Value)
            {
                object? live;
                try { live = current.GetValue(store); } catch (TargetInvocationException) { continue; }
                if (live is null) continue;
                foreach (var (field, count) in CollectionCounts(live))
                    if (!CastingCounters.Contains(field)) yield return ($"{name}.{field}", count);
            }
            foreach (var (field, count) in CollectionCounts(f.ContinuousEffects).Where(x => !x.Field.Contains("cache", StringComparison.OrdinalIgnoreCase)))
                yield return ($"ContinuousEffects.{field}", count);
            foreach (var (field, count) in CollectionCounts(f.Replacements)) yield return ($"Replacements.{field}", count);
            foreach (var (field, count) in CollectionCounts(f.Triggers).Where(x => x.Field is "_abilities" or "_pending"))
                yield return ($"Triggers.{field}", count);
        }

        private static IEnumerable<(string Field, int Count)> CollectionCounts(object o)
        {
            FieldInfo[] fields;
            lock (Fields)
            {
                if (!Fields.TryGetValue(o.GetType(), out fields!))
                    Fields[o.GetType()] = fields = o.GetType()
                        .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                        .Where(fi => fi.FieldType != typeof(string)).ToArray();
            }
            foreach (var field in fields)
                if (field.GetValue(o) is ICollection c) yield return (field.Name, c.Count);
        }
    }
}
