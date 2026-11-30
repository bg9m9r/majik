using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.Zones;

namespace Majik.Core.CardData.SpellTemplates.Templates.Counter;

internal static class CounterSpellFactory
{
    private static readonly System.Text.RegularExpressions.Regex UnlessPaid = new(
        @"\bcounter\b[^.]*\bunless\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// CR 118.3, 605.3a — whether <paramref name="oracleText"/> counters
    /// "unless" (Mana Leak, Logic Knot, Flusterstorm, Stubborn Denial:
    /// "unless its controller pays"). A plain counter template binding such a card would
    /// counter outright and never ask the payer (#3952): those templates
    /// refuse it; the card binds through <see cref="CounterUnlessPayTemplate"/>
    /// when that sentence is its whole text, or its own definition.
    /// </summary>
    public static bool CountersUnlessPaid(string? oracleText) =>
        UnlessPaid.IsMatch(oracleText ?? string.Empty) && !HeldOutright.IsMatch(oracleText ?? string.Empty);

    /// <summary>
    /// Owner decision #4123, held: the "unless" payments no template reads
    /// (Perplex: a discard; Spell Rupture: X = the greatest power among
    /// creatures you control) were castable before #3952, so a plain counter
    /// template still binds them. They counter outright and never ask for
    /// the payment, and are on the partial list until the owner decides.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex HeldOutright = new(
        @"unless\s+its\s+controller\s+(?:discards\s+their\s+hand|pays\s+\{X\},\s*where\s+X\s+is\s+the\s+greatest\s+power\s+among\s+creatures\s+you\s+control)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Template parameter naming where a spell countered this way goes.</summary>
    internal const string DestinationParam = "dest";

    /// <summary>Template parameter holding the target phrase when it carries
    /// a numeric mana value rider ("target spell with mana value 2").</summary>
    internal const string TargetParam = "target";

    private static readonly System.Text.RegularExpressions.Regex ManaValueTarget = new(
        @"target\s+(?:[\w-]+\s+)?spell\s+with\s+mana\s+value\s+\d+(?:\s+or\s+(?:less|greater|more))?",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>#3752 — the template parameters for a counter's oracle text:
    /// its destination (<see cref="DestinationParams"/>), plus its target
    /// phrase when that names a mana value (CR 202.3: Spell Snare's "target
    /// spell with mana value 2", Disdainful Stroke's "... 4 or greater").</summary>
    internal static IReadOnlyDictionary<string, string> CounterParams(string oracleText)
    {
        var dest = DestinationParams(oracleText);
        var m = ManaValueTarget.Match(oracleText);
        if (!m.Success) return dest;
        return new Dictionary<string, string>(dest) { [TargetParam] = m.Value.ToLowerInvariant() };
    }

    internal static string TargetDescription(IReadOnlyDictionary<string, string> @params) =>
        @params.TryGetValue(TargetParam, out var target) ? target : "target spell";

    private static readonly System.Text.RegularExpressions.Regex ExileInstead = new(
        @"if\s+(?:that|the)\s+spell\s+is\s+countered\s+this\s+way,\s+exile\s+it\s+instead\s+of\s+putting\s+it\s+into\s+its\s+owner's\s+graveyard",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex HandInstead = new(
        @"if\s+(?:that|the)\s+spell\s+is\s+countered\s+this\s+way,\s+put\s+it\s+into\s+its\s+owner's\s+hand\s+instead",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Where the counter's own text puts a spell it counters: its
    /// owner's graveyard unless the card says "If that spell is countered
    /// this way, exile it instead ..." (Force of Negation, No More Lies) or
    /// "... put it into its owner's hand instead ..." (Remand).
    /// </summary>
    internal static ZoneType CounteredDestination(string? oracleText)
    {
        if (string.IsNullOrEmpty(oracleText)) return ZoneType.Graveyard;
        if (ExileInstead.IsMatch(oracleText)) return ZoneType.Exile;
        if (HandInstead.IsMatch(oracleText)) return ZoneType.Hand;
        return ZoneType.Graveyard;
    }

    /// <summary>The template parameters for <paramref name="oracleText"/>'s
    /// destination: empty for the graveyard, so existing rows are unchanged.</summary>
    internal static IReadOnlyDictionary<string, string> DestinationParams(string oracleText) =>
        CounteredDestination(oracleText) is var zone && zone != ZoneType.Graveyard
            ? new Dictionary<string, string> { [DestinationParam] = zone.ToString() }
            : EmptyParams.Instance;

    internal static ZoneType Destination(IReadOnlyDictionary<string, string> @params) =>
        @params.TryGetValue(DestinationParam, out var raw) && Enum.TryParse<ZoneType>(raw, out var zone)
            ? zone
            : ZoneType.Graveyard;

    /// <summary>CR 115.1 / 601.2c — a typed counterspell targets only a spell
    /// of its type: "target creature spell" (Essence Scatter) or "target
    /// noncreature spell" (Negate, Spell Pierce). The type is checked again on
    /// resolution (CR 608.2b).</summary>
    /// <summary>CR 205.2a — "target artifact or creature spell", "target
    /// instant or sorcery spell": a spell with one of the listed card types.</summary>
    private static string? TypeListSpellTarget(IReadOnlyList<Majik.Core.Cards.Types.CardType>? types) =>
        types is null ? null
        : "target " + string.Join(" or ", types.Select(t => t.ToString().ToLowerInvariant())) + " spell";

    private static string SpellTarget(
        IReadOnlyList<Majik.Core.Cards.Types.CardType>? anyOfTypes, Majik.Core.Cards.Types.CardType? notType,
        bool requireCreature, bool requireNonCreature, string? listedQualifier = null) =>
        (anyOfTypes is not null && listedQualifier is not null ? $"target {listedQualifier} spell" : TypeListSpellTarget(anyOfTypes))
        ?? (notType is { } t ? $"target non{t.ToString().ToLowerInvariant()} spell" : TypedSpellTarget(requireCreature, requireNonCreature));

    private static string TypedSpellTarget(bool requireCreature, bool requireNonCreature) =>
        requireCreature ? "target creature spell"
        : requireNonCreature ? "target noncreature spell"
        : "target spell";

    internal static SpellDefinition CounterTypedSpell(
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack,
        bool requireCreature = false,
        bool requireNonCreature = false,
        ZoneType destination = ZoneType.Graveyard,
        string targetDescription = "target spell")
    {
        // #3752 — the same mana value rider as CounterTargetSpell (Horribly
        // Awry's "target creature spell with mana value 4 or less").
        var rider = Majik.Core.Targeting.TargetCandidateService.SpellRider(targetDescription);
        return new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        // #3752 — the printed words (Horribly Awry's mana value rider) when
        // the template read them; otherwise the typed wording (#3731).
        TargetRequests: new[] { new TargetRequest(targetDescription == "target spell" ? TypedSpellTarget(requireCreature, requireNonCreature) : targetDescription, 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("counter target typed spell", ctx =>
            {
                // CR 608.2b — a target that is no longer a spell on the stack
                // (or no longer of the required type) is illegal: do nothing.
                if (target is not ISpell spell) return ValueTask.CompletedTask;
                if (rider != null && !rider(spell)) return ValueTask.CompletedTask;
                var isCreature = spell.Card.HasType(Majik.Core.Cards.Types.CardType.Creature);
                if (requireCreature && !isCreature) return ValueTask.CompletedTask;
                if (requireNonCreature && isCreature) return ValueTask.CompletedTask;
                if (OracleSpellBinder.LiveStack(stack, ctx, "counter target typed spell") is { } live)
                {
                    // CR 701.5b — uncounterable spells survive the attempt.
                    OracleSpellBinder.CounterSpell(live, spell, destination);
                }
                return ValueTask.CompletedTask;
            }) };
        });
    }

    internal static SpellDefinition CounterTargetSpell(
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack,
        ZoneType destination = ZoneType.Graveyard,
        string targetDescription = "target spell")
    {
        // CR 202.3 / 601.2c — a mana value rider limits the legal targets
        // (the candidate pool reads it from the description) and is checked
        // again on resolution (CR 608.2b).
        var rider = Majik.Core.Targeting.TargetCandidateService.SpellRider(targetDescription);
        return new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { new TargetRequest(targetDescription, 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("counter target spell", ctx =>
            {
                if (target is not ISpell spell) return ValueTask.CompletedTask;
                if (rider != null && !rider(spell)) return ValueTask.CompletedTask;
                if (OracleSpellBinder.LiveStack(stack, ctx, "counter target spell") is { } live)
                {
                    // CR 701.5b — uncounterable spells survive the attempt.
                    OracleSpellBinder.CounterSpell(live, spell, destination);
                }
                return ValueTask.CompletedTask;
            }) };
        });
    }

    /// <summary>
    /// "Counter target [type] spell unless its controller pays {N}." —
    /// Spell Pierce / Mana Tithe / Mana Leak shape. The pay rider is wired
    /// through <see cref="Majik.Core.Primitives.PayUnlessCounterRider"/>: at
    /// resolution the target spell's CONTROLLER is asked (CR 118.4) whether to
    /// pay {N} to keep their spell on the stack; on "yes" + affordable it is
    /// spent and the counter no-ops, on "no" / can't afford the spell is
    /// countered (CR 701.5). The legacy synchronous (shape-only) path keeps the
    /// deterministic "pay if able" posture. <paramref name="requireCreature"/>
    /// and <paramref name="requireNonCreature"/> let the same factory cover
    /// typed variants (Spell Pierce — noncreature) alongside the plain
    /// "target spell" form; an illegal type at resolution is a clean no-op
    /// (CR 608.2b).
    /// </summary>
    internal static SpellDefinition CounterTargetSpellUnlessPay(
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack,
        int unlessPayN,
        bool requireCreature = false,
        bool requireNonCreature = false,
        ZoneType destination = ZoneType.Graveyard,
        IReadOnlyList<Majik.Core.Cards.Types.CardType>? anyOfTypes = null,
        Majik.Core.Cards.Types.CardType? notType = null,
        string? listedQualifier = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { new TargetRequest(SpellTarget(anyOfTypes, notType, requireCreature, requireNonCreature, listedQualifier), 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var raw = p.Targets[0][0];
            // The type rider is applied inside the resolveTarget closure: a
            // target whose type no longer matches the predicate resolves to
            // null, so PayUnlessCounterRider does nothing (CR 608.2b).
            return new IEffect[]
            {
                Majik.Core.Primitives.PayUnlessCounterRider.Build(
                    "counter target spell unless its controller pays",
                    stack,
                    () =>
                    {
                        if (resolver(raw) is not ISpell spell) return null;
                        var isCreature = spell.Card.HasType(Majik.Core.Cards.Types.CardType.Creature);
                        if (requireCreature && !isCreature) return null;
                        if (requireNonCreature && isCreature) return null;
                        if (anyOfTypes is not null && !anyOfTypes.Any(spell.Card.HasType)) return null;
                        if (notType is { } excluded && spell.Card.HasType(excluded)) return null;
                        return spell;
                    },
                    unlessPayN: unlessPayN,
                    destination: destination),
            };
        });

    /// <summary>
    /// "Counter target spell unless its controller pays {X}" (Logic Knot,
    /// Spectral Denial): the spell reads X (CR 107.3), so the caster is asked
    /// for it, and the amount to pay is that X. With X = 0 the controller pays
    /// {0} (CR 118.5) and the spell is not countered.
    /// </summary>
    internal static SpellDefinition CounterTargetSpellUnlessPayX(
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack,
        bool requireCreature = false,
        bool requireNonCreature = false,
        ZoneType destination = ZoneType.Graveyard,
        IReadOnlyList<Majik.Core.Cards.Types.CardType>? anyOfTypes = null,
        Majik.Core.Cards.Types.CardType? notType = null,
        string? listedQualifier = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: true,
        TargetRequests: new[] { new TargetRequest(SpellTarget(anyOfTypes, notType, requireCreature, requireNonCreature, listedQualifier), 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var x = Math.Max(0, p.X ?? 0);
            if (x == 0)
                return new IEffect[] { new Effect("counter target spell unless its controller pays {0}: {0} is paid (CR 118.5)", () => { }) };
            var inner = CounterTargetSpellUnlessPay(resolver, stack, x, requireCreature, requireNonCreature, destination, anyOfTypes, notType, listedQualifier);
            return inner.EffectFactory(p);
        });

    /// <summary>
    /// "Counter target spell unless its controller pays {X}, where X is your
    /// devotion to blue" (Thassa's Rebuff): X is the caster's devotion as the
    /// spell resolves (CR 700.5, 608.2h), asked through the same payment as a
    /// printed amount. Devotion 0 asks {0}, which is paid (CR 118.5).
    /// </summary>
    internal static SpellDefinition CounterTargetSpellUnlessPayDevotion(
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack,
        Majik.Core.Players.Player caster,
        Majik.Core.ValueObjects.ManaColor color,
        ZoneType destination = ZoneType.Graveyard) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { new TargetRequest("target spell", 1, 1, Array.Empty<object>()) },
        EffectFactory: p => new IEffect[]
        {
            new Effect($"counter target spell unless its controller pays {{X}}, where X is your devotion to {color.ToString().ToLowerInvariant()}", async ctx =>
            {
                var devotion = Majik.Core.CardData.Factories.NykthosShrineToNyxFactory.ComputeDevotionToColor(ctx.Controller ?? caster, color);
                if (devotion <= 0) return;
                foreach (var e in CounterTargetSpellUnlessPay(resolver, stack, devotion, destination: destination).EffectFactory(p))
                    await e.ExecuteAsync(ctx).ConfigureAwait(false);
            }),
        });
}
