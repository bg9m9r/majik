using Majik.Core.CardData;
using Majik.Core.CardText;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;

namespace Majik.Core.Api.Tests.DeckCoverage;

/// <summary>The structural answer for one ability line.</summary>
public enum Presence { Present, Absent, CannotTell, NotJudgedHere }

public sealed record LineVerdict(OracleLine Line, Presence Presence, string Why)
{
    /// <summary>The activated ability matched to the line, when one was; it is
    /// then judged in play as well (<see cref="DeckCoverage"/>).</summary>
    public object? Ability { get; init; }

    /// <summary>For an ability that works from the hand or a graveyard: its
    /// position among the card's such abilities
    /// (<see cref="RealGameProbe.OffBattlefieldAbilities"/>); it is judged by
    /// activating it from there.</summary>
    public int? OffBattlefieldOrdinal { get; init; }
}

/// <summary>
/// Does the built card, in a real game, carry an engine object for each
/// printed ability line? Structural, not a correctness proof. Lines are
/// matched to objects of the matching shape (a keyword marker, a mana
/// ability, an activated ability with that kind of cost, a triggered
/// ability, a static ability or continuous effect from the card). A line
/// with no object of its shape is:
/// <list type="bullet">
/// <item>absent when the card has no other engine hook left over either
/// (nothing that could be implementing it);</item>
/// <item>cannot tell when something attributable to the card is left
/// over (an object of another shape, an event-bus handler or replacement
/// effect that refers to the card): it may implement the line, the check
/// cannot say.</item>
/// </list>
/// Ways to cast that a player seat is never offered (CR 601.2b: only the
/// normal cast, flashback, pitch costs and casts from exile are offered) are
/// absent in a real game whatever the card carries. An ability that works
/// from the hand or a graveyard (CR 113.6: cycling, channel) is matched to an
/// activated ability whose cost names that zone, and then judged by
/// activating it from there.
/// </summary>
public static class AbilityPresence
{
    /// <summary>Keywords a marker object stands for (CR 702: the rules read
    /// the keyword from the object).</summary>
    private static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Flying", "First strike", "Double strike", "Deathtouch", "Haste", "Hexproof", "Indestructible", "Lifelink",
        "Menace", "Reach", "Trample", "Vigilance", "Defender", "Flash", "Prowess", "Ward", "Protection", "Shroud",
        "Changeling", "Devoid", "Infect", "Wither", "Persist", "Undying", "Toxic", "Annihilator", "Exalted", "Riot",
        "Fear", "Intimidate", "Split second", "Cascade", "Convoke", "Storm", "Affinity", "Living weapon", "Battle cry",
        "Afflict", "Mentor", "Training", "Myriad", "Melee", "Dethrone", "Evolve", "Extort", "Fabricate", "Modular",
        "Sunburst", "Bloodthirst", "Devour", "Enlist", "Backup", "Read ahead", "Daybound", "Nightbound", "Decayed",
        "Echo", "Fading", "Vanishing", "Cumulative upkeep", "Phasing", "Flanking", "Soulbond", "Hideaway", "Champion",
        "Ingest", "Rebound", "Exploit", "Renown", "Partner", "Companion", "Gift", "Landwalk", "Islandwalk", "Swampwalk",
        "Forestwalk", "Mountainwalk", "Plainswalk", "Enchant", "Madness", "Delve", "Improvise", "Mobilize",
    };

    /// <summary>Ways to cast a spell that are chosen as it is cast
    /// (CR 601.2b, 601.2f). A player seat is offered only the cast-option
    /// kinds <see cref="CastOptions"/> lists; these are never among them.</summary>
    private static readonly HashSet<string> CastTimeWays = new(StringComparer.OrdinalIgnoreCase)
    {
        "Multikicker", "Dash", "Blitz", "Overload", "Surge",
        "Emerge", "Bestow", "Foretell", "Plot", "Disturb", "Mutate", "Entwine", "Escalate", "Replicate", "Splice",
        "Buyback", "Retrace", "Jump-start", "Megamorph", "Morph", "Disguise", "Cleave", "Squad", "Offspring",
        "Bargain", "Casualty", "Prototype", "Miracle", "Awaken", "Freerunning", "Prowl", "Aftermath", "Fuse",
        "Warp", "Sneak", "Impending", "Demonstrate",
    };

    /// <summary>Abilities activated from the hand or a graveyard (CR 602.1, 702.29, 702.84 …).</summary>
    private static readonly HashSet<string> OffBattlefieldKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cycling", "Channel", "Ninjutsu", "Transmute", "Forecast", "Unearth", "Embalm", "Eternalize", "Encore", "Scavenge",
    };

    /// <summary>Keyword abilities that are activated abilities of the permanent itself.</summary>
    private static readonly HashSet<string> BattlefieldActivated = new(StringComparer.OrdinalIgnoreCase)
    {
        "Equip", "Reconfigure", "Outlast", "Saddle", "Station", "Craft", "Boast", "Specialize",
    };

    public static IReadOnlyList<LineVerdict> Judge(
        IReadOnlyList<OracleLine> lines, ICard card, GameFacade facade, ISet<string> castOptionKinds, bool onBattlefield,
        bool isPermanentCard)
    {
        var verdicts = new LineVerdict?[lines.Count];
        if (card.IsVanillaShell)
        {
            return lines.Select(l => l.Kind == LineKind.SpellText
                ? new LineVerdict(l, Presence.NotJudgedHere, "spell text")
                : new LineVerdict(l, Presence.Absent, "the card is built as a vanilla shell")).ToList();
        }

        var abilities = (card is Permanent perm && onBattlefield ? perm.EffectiveAbilities : card.Abilities).ToList();
        var keywordMarkers = abilities.OfType<KeywordAbility>().ToList();
        var protection = abilities.OfType<ProtectionAbility>().Count();
        var mana = abilities.OfType<IManaAbility>().Cast<object>().ToList();
        var loyalty = abilities.OfType<LoyaltyAbility>().ToList();
        var activated = abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility && !ActivationZone.IsOffBattlefield(a)).Cast<object>().ToList();
        // CR 113.6 — abilities that work from the hand or a graveyard, taken
        // in order by the lines that print them.
        var offBattlefield = RealGameProbe.OffBattlefieldAbilities(card.Abilities);
        var offTaken = 0;
        LineVerdict OffBattlefield(OracleLine l, string what) => offTaken < offBattlefield.Count
            ? new LineVerdict(l, Presence.Present, what + ": an activated ability that works from the hand or a graveyard")
                { Ability = offBattlefield[offTaken], OffBattlefieldOrdinal = offTaken++ }
            : new LineVerdict(l, Presence.Absent, what + ": no activated ability for it that works from the hand or a graveyard");
        var triggered = abilities.OfType<ITriggeredAbility>().Cast<object>()
            .Concat(RegisteredTriggers(facade, card).Where(t => !abilities.Contains(t))).Distinct().ToList();
        var statics = abilities.OfType<IStaticAbility>().Where(s => s is not KeywordAbility).Cast<object>()
            .Concat(EffectsFrom(facade, card)).ToList();
        var other = abilities.Where(a => a is not KeywordAbility and not ProtectionAbility and not IManaAbility and not LoyaltyAbility
            and not IActivatedAbility and not ITriggeredAbility and not IStaticAbility).Cast<object>().ToList();
        var handlers = HandlersReferring(facade, card);

        // Pass 1: lines with an exact object of their shape.
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            switch (l.Kind)
            {
                case LineKind.SpellText:
                    verdicts[i] = new LineVerdict(l, Presence.NotJudgedHere, "spell text: judged by the cast");
                    break;
                case LineKind.Keyword:
                    verdicts[i] = JudgeKeyword(l, card, keywordMarkers, ref protection, castOptionKinds, activated, OffBattlefield);
                    break;
                case LineKind.Loyalty:
                    var match = loyalty.FirstOrDefault(a => LoyaltyText(a.LoyaltyChange) == l.Cost || l.Cost!.EndsWith("X", StringComparison.Ordinal));
                    if (match is not null) { loyalty.Remove(match); verdicts[i] = new LineVerdict(l, Presence.Present, "loyalty ability"); }
                    break;
                case LineKind.Mana:
                    if (!onBattlefield && isPermanentCard) break;
                    if (Take(mana)) verdicts[i] = new LineVerdict(l, Presence.Present, "mana ability");
                    break;
                case LineKind.Activated:
                    if (IsOffBattlefieldCost(l.Cost!) || IsOffBattlefieldCost(l.Text))
                        verdicts[i] = OffBattlefield(l, "activated");
                    break;
            }
        }
        // Pass 2: activated, triggered, static lines take objects of their shape in order.
        for (var i = 0; i < lines.Count; i++)
        {
            if (verdicts[i] is not null) continue;
            var l = lines[i];
            if (isPermanentCard && !onBattlefield && l.Kind is LineKind.Activated or LineKind.Mana or LineKind.Loyalty or LineKind.Static or LineKind.Triggered or LineKind.Chapter)
            {
                verdicts[i] = new LineVerdict(l, Presence.CannotTell, "the permanent never reached the battlefield");
                continue;
            }
            List<object>? pool = l.Kind switch
            {
                LineKind.Activated => activated,
                LineKind.Triggered or LineKind.Chapter => triggered,
                LineKind.Static => statics,
                _ => null,
            };
            if (pool is not null && TakeOne(pool) is { } taken)
                verdicts[i] = new LineVerdict(l, Presence.Present, l.Kind switch
                {
                    LineKind.Activated => "activated ability",
                    LineKind.Static => "static ability or continuous effect",
                    _ => "triggered ability",
                }) { Ability = l.Kind == LineKind.Activated ? taken : null };
        }
        // Pass 3: what is left is absent, or cannot tell when an unmatched hook remains.
        var leftovers = new List<string>();
        if (activated.Count + offBattlefield.Count - offTaken > 0) leftovers.Add($"{activated.Count + offBattlefield.Count - offTaken} unmatched activated");
        if (triggered.Count > 0) leftovers.Add($"{triggered.Count} unmatched triggered");
        if (statics.Count > 0) leftovers.Add($"{statics.Count} unmatched static");
        if (mana.Count > 0) leftovers.Add($"{mana.Count} unmatched mana");
        if (loyalty.Count > 0) leftovers.Add($"{loyalty.Count} unmatched loyalty");
        if (other.Count > 0) leftovers.Add($"{other.Count} other");
        if (handlers > 0) leftovers.Add($"{handlers} event handlers");
        for (var i = 0; i < lines.Count; i++)
        {
            if (verdicts[i] is not null) continue;
            var l = lines[i];
            if (l.Kind == LineKind.CastCost)
            {
                verdicts[i] = l.Text.Contains("rather than pay", StringComparison.Ordinal)
                    && (l.Text.Contains("from your hand", StringComparison.Ordinal) || card is Card { PrintedAlternativeCost: not null })
                    ? Pitch(l, card, castOptionKinds)
                    : new LineVerdict(l, Presence.CannotTell, "a cost written in text: not visible as an object");
                continue;
            }
            verdicts[i] = leftovers.Count > 0
                ? new LineVerdict(l, Presence.CannotTell, "no object of its shape; left over: " + string.Join(", ", leftovers))
                : new LineVerdict(l, Presence.Absent, "no engine object for it");
        }
        return verdicts.Select(v => v!).ToList();
    }

    private static LineVerdict Pitch(OracleLine l, ICard card, ISet<string> kinds)
    {
        if (kinds.Contains("Pitch")) return new LineVerdict(l, Presence.Present, "offered as a pitch cast");
        // CR 118.9 — the printed alternative cost, read from the card's text (#4804).
        if (kinds.Contains("Alternative") || card is Card { PrintedAlternativeCost: not null })
            return new LineVerdict(l, Presence.Present, "alternative cost read from the card text and offered as a cast option");
        return Majik.Core.Players.Agents.PitchAltCostProbe.DefaultLookup(card) is not null
            ? new LineVerdict(l, Presence.Present, "pitch cost known to the cast options")
            : new LineVerdict(l, Presence.Absent, "this alternative cost is never offered to a player seat");
    }

    private static LineVerdict JudgeKeyword(OracleLine l, ICard card, List<KeywordAbility> markers, ref int protection,
        ISet<string> castOptionKinds, List<object> activated, Func<OracleLine, string, LineVerdict> offBattlefield)
    {
        var k = l.Keyword!;
        if (string.Equals(k, "Flashback", StringComparison.OrdinalIgnoreCase))
        {
            if (card is Card { PrintedFlashback: { } fb })
                return fb.UnsupportedCost is null
                    ? new LineVerdict(l, Presence.Present, "flashback cast option")
                    : new LineVerdict(l, Presence.Absent, "flashback cost the engine cannot charge: never offered");
            return castOptionKinds.Contains("Flashback")
                ? new LineVerdict(l, Presence.Present, "flashback cast option")
                : null!;
        }
        // CR 702.62a — suspend is offered from hand when the deck card carries
        // the printed suspend cost (read from its text).
        if (string.Equals(k, "Suspend", StringComparison.OrdinalIgnoreCase))
        {
            return card is Card { PrintedSuspend: not null } || castOptionKinds.Contains("Suspend")
                ? new LineVerdict(l, Presence.Present, "suspend option")
                : new LineVerdict(l, Presence.Absent, "Suspend: this suspend cost is never offered to a player seat");
        }
        // CR 702.138a — escape is offered from the graveyard when the deck card
        // carries the printed escape cost (read from its text, #4860).
        if (string.Equals(k, "Escape", StringComparison.OrdinalIgnoreCase))
        {
            return card is Card { PrintedEscape: not null } || castOptionKinds.Contains("Escape")
                ? new LineVerdict(l, Presence.Present, "escape cast option")
                : new LineVerdict(l, Presence.Absent, "Escape: this escape cost is never offered to a player seat");
        }
        // CR 702.33a / 702.74a — kicker and evoke are offered as cast options
        // when the deck card carries the printed cost (read from its text).
        if (string.Equals(k, "Kicker", StringComparison.OrdinalIgnoreCase))
        {
            return card is Card { PrintedKickerCost: not null } || castOptionKinds.Contains("Kicked")
                ? new LineVerdict(l, Presence.Present, "kicked cast option")
                : new LineVerdict(l, Presence.Absent, "Kicker: this kicker cost is never offered to a player seat");
        }
        // CR 702.118a — spectacle is offered as a cast option when the deck
        // card carries the printed cost (read from its text).
        if (string.Equals(k, "Spectacle", StringComparison.OrdinalIgnoreCase))
        {
            return card is Card { PrintedSpectacleCost: not null } || castOptionKinds.Contains("Spectacle")
                ? new LineVerdict(l, Presence.Present, "spectacle cast option")
                : new LineVerdict(l, Presence.Absent, "Spectacle: this spectacle cost is never offered to a player seat");
        }
        if (string.Equals(k, "Evoke", StringComparison.OrdinalIgnoreCase))
        {
            return card is Card { PrintedEvoke: not null } || castOptionKinds.Contains("Evoke")
                ? new LineVerdict(l, Presence.Present, "evoke cast option")
                : new LineVerdict(l, Presence.Absent, "Evoke: this evoke cost is never offered to a player seat");
        }
        if (CastTimeWays.Contains(k))
        {
            return new LineVerdict(l, Presence.Absent, $"{k}: a player seat is never offered this way to cast");
        }
        // CR 702.49 — ninjutsu is offered only in combat, once an attacker is
        // unblocked; the probe activates in a main phase. The mechanism is
        // proven in a real game for every card (NinjutsuCardsInAGameTests).
        if (KeywordEnforcement.EnforcedBy(card, k) is KeywordEnforcement.NinjutsuAbility)
        {
            offBattlefield(l, k); // its ability is accounted for
            return new LineVerdict(l, Presence.Present, "keyword enforced by " + KeywordEnforcement.NinjutsuAbility);
        }
        // CR 702.29e — typecycling ("Islandcycling", "Basic landcycling") is cycling.
        if (OffBattlefieldKeywords.Contains(k) || k.EndsWith("cycling", StringComparison.OrdinalIgnoreCase))
            return offBattlefield(l, k);
        if (BattlefieldActivated.Contains(k))
        {
            // The keyword's own ability object (EquipActivatedAbility) when
            // there is one, else the first activated ability.
            var own = activated.FirstOrDefault(a => a.GetType().Name.StartsWith(k, StringComparison.OrdinalIgnoreCase));
            if (own is not null) activated.Remove(own);
            var a = own ?? TakeOne(activated);
            return a is not null ? new LineVerdict(l, Presence.Present, "activated ability") { Ability = a } : null!;
        }
        if (string.Equals(k, "Protection", StringComparison.OrdinalIgnoreCase) && protection > 0)
        {
            protection--;
            return new LineVerdict(l, Presence.Present, "protection ability");
        }
        var hit = markers.FirstOrDefault(m => Norm(m.Keyword) == Norm(k) || Norm(m.Keyword).StartsWith(Norm(k), StringComparison.Ordinal)
            || Norm(k).StartsWith(Norm(m.Keyword), StringComparison.Ordinal) && Norm(m.Keyword).Length > 3);
        if (hit is not null)
        {
            markers.Remove(hit);
            // #3871 / #3963 — a keyword is present only when an engine
            // mechanism proven by a real-game test enforces it for this card
            // (KeywordEnforcement). A marker bound from the card data that no
            // reader enforces and nothing builds is a label. Protection works
            // only through a ProtectionAbility (counted above), so its bare
            // marker is always a label. Other keywords a factory may wire
            // without a proven mechanism (Sunburst's counters, an Aura's
            // enchant, a factory's own marker) stay "cannot tell".
            if (KeywordEnforcement.EnforcedBy(card, hit.Keyword) is { } mechanism)
                return new LineVerdict(l, Presence.Present, "keyword enforced by " + mechanism);
            if (!KeywordMarkers.IsLabelOnly(card, hit) && !hit.FromCardData)
                return new LineVerdict(l, Presence.CannotTell, "keyword marker the factory typed; no proven mechanism enforces it");
            return string.Equals(k, "Protection", StringComparison.OrdinalIgnoreCase)
                   || !Majik.Core.CardData.ImplementedCardNames.Contains(card.Name)
                ? new LineVerdict(l, Presence.Absent, "label only: nothing reads or builds this keyword")
                : new LineVerdict(l, Presence.CannotTell, "marker from the card data only; the factory's wiring is not judged here");
        }
        if (card is Creature cr && (cr.HasEffectiveKeyword(k) || cr.HasEffectiveKeyword(k.Replace(" ", "")) || cr.HasEffectiveKeyword(Title(k))))
            return new LineVerdict(l, Presence.Present, "effective keyword");
        return null!;
    }

    private static string Norm(string s) => s.Replace(" ", "").Replace("-", "").ToLowerInvariant();

    private static string Title(string s) =>
        string.Join(" ", s.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));

    private static bool IsOffBattlefieldCost(string cost) =>
        Regex.IsMatch(cost, @"(Discard|Reveal) this card|this card from your (hand|graveyard)", RegexOptions.IgnoreCase);

    private static string LoyaltyText(int change) => change > 0 ? "+" + change : change < 0 ? "-" + (-change) : "0";

    private static bool Take(List<object> pool) => TakeOne(pool) is not null;

    private static object? TakeOne(List<object> pool)
    {
        if (pool.Count == 0) return null;
        var first = pool[0];
        pool.RemoveAt(0);
        return first;
    }

    /// <summary>Triggered abilities the trigger manager holds whose source is the card.</summary>
    private static IEnumerable<object> RegisteredTriggers(GameFacade facade, ICard card)
    {
        var field = typeof(TriggerManager).GetField("_abilities", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(facade.Triggers) is not IEnumerable set) yield break;
        foreach (var a in set.Cast<ITriggeredAbility>().ToList())
            if (ReferenceEquals(a.Source, card)) yield return a;
    }

    /// <summary>Continuous effects whose source is the card (CR 611).</summary>
    private static IEnumerable<object> EffectsFrom(GameFacade facade, ICard card)
    {
        var field = typeof(ContinuousEffectsService).GetField("_effects", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(facade.ContinuousEffects) is not IEnumerable list) yield break;
        foreach (var e in list.Cast<ContinuousEffect>().ToList())
            if (ReferenceEquals(e.Source, card)) yield return e;
    }

    /// <summary>Event-bus handlers and replacement effects whose closure
    /// refers to the card: the card has engine wiring the check cannot map
    /// to a line.</summary>
    private static int HandlersReferring(GameFacade facade, ICard card)
    {
        var n = 0;
        foreach (var d in Handlers(facade.EventBus))
            if (Refers(d.Target, card, 0, new HashSet<object>(ReferenceEqualityComparer.Instance))) n++;
        var reps = typeof(ReplacementBus).GetField("_effects", BindingFlags.Instance | BindingFlags.NonPublic);
        if (reps?.GetValue(facade.Replacements) is IEnumerable list)
            foreach (var r in list.Cast<object>().ToList())
                if (Refers(r, card, 0, new HashSet<object>(ReferenceEqualityComparer.Instance))) n++;
        return n;
    }

    /// <summary>"DeclaringType.Method" of each handler that refers to the card (diagnosis).</summary>
    public static IEnumerable<string> HandlerNames(GameFacade facade, ICard card) =>
        Handlers(facade.EventBus).Where(d => Refers(d.Target, card, 0, new HashSet<object>(ReferenceEqualityComparer.Instance)))
            .Select(d => $"{d.Method.DeclaringType?.FullName}.{d.Method.Name}");

    private static IEnumerable<Delegate> Handlers(Majik.Core.Events.EventBus bus)
    {
        foreach (var name in new[] { "_syncHandlers", "_asyncHandlers" })
        {
            var f = typeof(Majik.Core.Events.EventBus).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (f?.GetValue(bus) is not IDictionary dict) continue;
            foreach (DictionaryEntry e in dict)
                if (e.Value is IEnumerable ds) foreach (var d in ds.Cast<Delegate>()) yield return d;
        }
        var g = typeof(Majik.Core.Events.EventBus).GetField("_globalSyncHandlers", BindingFlags.Instance | BindingFlags.NonPublic);
        if (g?.GetValue(bus) is IEnumerable gs) foreach (var d in gs.Cast<Delegate>()) yield return d;
    }

    /// <summary>Does <paramref name="o"/> hold the card in a field, looking
    /// through closures and the objects that own them (three levels)?</summary>
    private static bool Refers(object? o, ICard card, int depth, HashSet<object> seen)
    {
        if (o is null || depth > 3 || !seen.Add(o)) return false;
        if (ReferenceEquals(o, card)) return true;
        var t = o.GetType();
        if (t.IsPrimitive || o is string || o is Type) return false;
        if (o is Delegate d) return Refers(d.Target, card, depth + 1, seen);
        // Only look inside closures, abilities and effects: not players, zones or the facade.
        var ns = t.Namespace ?? "";
        var closure = t.IsDefined(typeof(CompilerGeneratedAttribute)) || t.Name.Contains("<>", StringComparison.Ordinal);
        if (!closure && depth > 0 && !(ns.StartsWith("Majik.Core.Abilities") || ns.StartsWith("Majik.Core.Effects")
            || ns.StartsWith("Majik.Core.CardData") || ns.StartsWith("Majik.Core.Replacement"))) return false;
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
            object? v;
            try { v = f.GetValue(o); } catch (FieldAccessException) { continue; }
            if (ReferenceEquals(v, card)) return true;
            if (v is ICard) continue;
            if (Refers(v, card, depth + 1, seen)) return true;
        }
        return false;
    }
}
