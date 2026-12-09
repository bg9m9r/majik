using System.Diagnostics;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.TestSupport;

/// <summary>
/// #4587 — shadow mode (structural step 6.5): the layer engine's view of a live
/// game beside what the legacy layer system answers, for every object on the
/// battlefield and the stack. Give it to a game in
/// <see cref="GameOptions.Observers"/>; one instance watches one game.
///
/// <para><b>When.</b> At every decision the game's channel answers and at every
/// step start, if the legacy cache was invalidated since the last comparison:
/// the points where somebody can see the board. Invalidations between two of
/// them are compared once.</para>
///
/// <para><b>It only observes.</b> Everything it reads, it reads inside
/// <see cref="ContinuousEffectsService.Observe"/> and an id sequence of its
/// own, so the game's caches, abilities and ids are as without it.</para>
///
/// <para>A difference is kept once per effect class and characteristic
/// (<see cref="Found"/>); which of them a suite lets pass is
/// <see cref="LayerShadowBaseline"/>.</para>
///
/// <para>A spell copy (CR 707.10, #5126) and an ability on the stack are objects of
/// neither side's board and are not compared.</para>
/// </summary>
public sealed class LayerShadow : IGameObserver
{
    /// <summary>The effect class of a difference on an object no effect applies to.</summary>
    public const string NoEffect = "(no effect)";

    /// <summary>The characteristic of a comparison that threw.</summary>
    public const string Failed = "comparison failed";

    /// <summary>One characteristic of one object that the two answer differently.</summary>
    public sealed record Difference(string Characteristic, string Object, string View, string Legacy)
    {
        public ZoneType Zone { get; init; } = ZoneType.Battlefield;

        /// <summary>The classes of the legacy effects that apply to the object, or <see cref="NoEffect"/>.</summary>
        public IReadOnlyList<string> EffectClasses { get; init; } = [NoEffect];

        public override string ToString() =>
            $"{Object} ({Zone}): {Characteristic} is {View} in the view, {Legacy} in the legacy system; effects: {string.Join(", ", EffectClasses)}";
    }

    private static readonly ZoneType[] Compared = [ZoneType.Battlefield, ZoneType.Stack];

    private readonly Dictionary<(string EffectClass, string Characteristic), Difference> _found = new();
    private readonly object _lock = new();
    private Game? _game;
    private long _compared = -1;
    private long _ticks;

    /// <summary>Test seam: rewrites a row of the view before it is compared, so
    /// a suite can show that a difference fails it.</summary>
    public Func<ObjectCharacteristics, ObjectCharacteristics>? Plant { get; init; }

    /// <summary>Each difference once per (effect class, characteristic), with the first instance.</summary>
    public IReadOnlyDictionary<(string EffectClass, string Characteristic), Difference> Found
    {
        get { lock (_lock) return new Dictionary<(string, string), Difference>(_found); }
    }

    /// <summary>How many times the board was read and compared.</summary>
    public int Comparisons { get; private set; }

    /// <summary>The time the comparisons took: the shadow's overhead on its game.</summary>
    public TimeSpan Spent => TimeSpan.FromSeconds((double)_ticks / Stopwatch.Frequency);

    public void Built(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (_game is not null) throw new InvalidOperationException("one LayerShadow watches one game");
        _game = game;
        game.Services.Decisions.Decided += _ => Check();
        game.Services.EventBus.Subscribe<StepStartedEvent>(_ => Check());
    }

    /// <summary>Compares now, if anything was invalidated since the last
    /// comparison. A suite calls it once more when the game is over. It never
    /// throws: a failed comparison is a difference.</summary>
    public void Check()
    {
        var game = _game ?? throw new InvalidOperationException("the shadow watches no game");
        lock (_lock)
        {
            var generation = game.Services.Effects.Generation;
            if (generation == _compared) return;
            _compared = generation;
            var start = Stopwatch.GetTimestamp();
            try
            {
                foreach (var difference in Compare(game, Plant))
                    foreach (var effectClass in difference.EffectClasses)
                        _found.TryAdd((effectClass, difference.Characteristic), difference);
            }
            catch (Exception ex)
            {
                // The game's handlers must not throw: a failure is reported as a difference.
                _found.TryAdd((NoEffect, Failed), new Difference(Failed, ex.GetType().Name, ex.Message, ex.StackTrace ?? ""));
            }
            Comparisons++;
            _ticks += Stopwatch.GetTimestamp() - start;
        }
    }

    /// <summary>Reads the game, computes the view and compares, once.</summary>
    public static IReadOnlyList<Difference> Compare(Game game, Func<ObjectCharacteristics, ObjectCharacteristics>? plant = null) =>
        Observed(game, () => CompareCore(game, LegacyBoard.Capture(game).Compute(), plant));

    /// <summary>The view of <paramref name="game"/> as it is now, through the legacy adapter.</summary>
    public static CharacteristicsView ViewOf(Game game) => Observed(game, () => LegacyBoard.Capture(game).Compute());

    /// <summary>
    /// Name, mana cost, types, subtypes, supertypes, colours, keywords, power and
    /// toughness, and controller of every object on the battlefield and the
    /// stack, as <paramref name="view"/> has them and as the game answers now. An
    /// object the view does not hold is a difference too.
    /// </summary>
    public static IReadOnlyList<Difference> Compare(Game game, CharacteristicsView view) =>
        Observed(game, () => CompareCore(game, view, null));

    private static T Observed<T>(Game game, Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(game);
        using var scope = game.EnterScope();
        // Whatever mints an id while being read takes it from here, not from the game's sequence.
        using var ids = DeterministicIdScope.Push(new DeterministicIdSource(0));
        return game.Services.Effects.Observe(read);
    }

    private static IReadOnlyList<Difference> CompareCore(
        Game game, CharacteristicsView view, Func<ObjectCharacteristics, ObjectCharacteristics>? plant)
    {
        var layers = game.Services.Effects;
        var found = new List<Difference>();
        foreach (var player in game.Players)
        {
            foreach (var zone in Compared)
            {
                foreach (var card in player.Zones.GetZone(zone).CardsView)
                {
                    if (card is not Card obj) continue;
                    if (!view.TryGet(obj.Ref, out var now) || now is null)
                    {
                        found.Add(new Difference("object", obj.Name, "absent", "present") { Zone = zone });
                        continue;
                    }
                    if (plant is not null) now = plant(now);

                    var permanent = obj as Permanent;
                    // The legacy layer system answers for permanent cards; an
                    // instant or sorcery has what every read of the card gives.
                    var legacy = permanent is null ? null : layers.Compute(permanent);
                    IReadOnlyList<string>? involved = null;
                    void Differs(string characteristic, string inView, string inLegacy) =>
                        found.Add(new Difference(characteristic, obj.Name, inView, inLegacy)
                        {
                            Zone = zone,
                            EffectClasses = involved ??= EffectsOn(layers, permanent),
                        });
                    void Text(string characteristic, string inView, string inLegacy)
                    {
                        if (!string.Equals(inView, inLegacy, StringComparison.Ordinal)) Differs(characteristic, inView, inLegacy);
                    }
                    // Written out only when they differ: this runs for every object at every decision.
                    void Set<T>(string characteristic, IReadOnlySet<T> inView, IEnumerable<T> inLegacy)
                    {
                        if (!inView.SetEquals(inLegacy)) Differs(characteristic, Sorted(inView), Sorted(inLegacy));
                    }

                    Text("name", now.Name, legacy?.Name ?? obj.Name);
                    Text("mana cost", now.ManaCost, legacy?.ManaCost ?? obj.ManaCost);
                    Set("types", now.Types, legacy?.Types ?? (IEnumerable<CardType>)CurrentTypes.Types(obj));
                    Set("subtypes", now.Subtypes, legacy?.Subtypes ?? (IEnumerable<CardSubtype>)CurrentTypes.Subtypes(obj));
                    Set("supertypes", now.Supertypes, legacy?.Supertypes ?? (IEnumerable<CardSupertype>)obj.Supertypes);
                    Set("colours", now.Colors, legacy?.Colors ?? (IEnumerable<ManaColor>)CardColors.GetColors(obj));
                    Set("keywords", new HashSet<string>(now.Keywords.Select(Lower), StringComparer.Ordinal),
                        (legacy?.Keywords ?? obj.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword)).Select(Lower));

                    // CR 208.3: on the battlefield only a creature has a power and
                    // toughness; a spell has the numbers its card prints (a Vehicle).
                    (int? Power, int? Toughness) numbers =
                        legacy is CreatureCharacteristics creature && legacy.Types.Contains(CardType.Creature)
                            ? (creature.Power, creature.Toughness)
                            : zone != ZoneType.Battlefield && permanent?.PrintedPowerToughness is { } printed
                                ? (printed.Power, printed.Toughness)
                                : (null, null);
                    if ((now.Power, now.Toughness) != numbers)
                        Differs("power and toughness", Numbers(now.Power, now.Toughness), Numbers(numbers.Power, numbers.Toughness));

                    var controller = zone == ZoneType.Stack ? SpellController(game, obj) ?? obj.Controller ?? player
                        : permanent is null ? obj.Controller ?? player
                        : layers.EffectiveController(permanent);
                    if (now.Controller.Id != controller.Id)
                        Differs("controller", now.Controller.Id.ToString(), controller.Id.ToString());
                }
            }
        }
        return found;
    }

    /// <summary>CR 112.2 — a spell's controller is who put it on the stack (#5127).</summary>
    private static Majik.Core.Players.Player? SpellController(Game game, Card card) =>
        game.Services.Stack.GetAll().OfType<Majik.Core.Spells.Spell>().FirstOrDefault(s => !s.IsCopy && ReferenceEquals(s.Card, card))?.Controller
        ?? game.Services.Stack.BeingCast.LastOrDefault(c => ReferenceEquals(c.Card, card))?.Caster;

    private static IReadOnlyList<string> EffectsOn(ContinuousEffectsService layers, Permanent? permanent)
    {
        if (permanent is null) return [NoEffect];
        var classes = layers.RegisteredEffects
            // An ability grant writes no characteristic: its abilities are on the bearer.
            .Where(e => e is not (GrantAbilityEffect or GrantAbilityToGroupStaticEffect))
            .Where(e => e.IsLive() && e.ChangesCharacteristics && e.AppliesTo(permanent))
            .Select(ClassOf)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        return classes.Count > 0 ? classes : [NoEffect];
    }

    /// <summary>The class an effect is listed by. Copy, control, type and colour effects
    /// are data in two carrier classes (#4589, #5158), so their name says what they change:
    /// a row for one change does not let another pass.</summary>
    private static string ClassOf(ContinuousEffect effect)
    {
        var name = effect.GetType().Name;
        if (effect is not IDefinedEffect defined) return name;
        var changes = defined.Def.Parts
            .Select(part => part switch
            {
                LayerPart.Copy => nameof(LayerPart.Copy),
                LayerPart.Control => nameof(LayerPart.Control),
                LayerPart.Type type => type.Change.GetType().Name,
                LayerPart.Color color => color.Change.GetType().Name,
                _ => null,
            })
            .OfType<string>()
            .ToList();
        return changes.Count == 0 ? name : $"{name}({string.Join(",", changes)})";
    }

    private static string Lower(string keyword) => keyword.ToLowerInvariant();

    private static string Numbers(int? power, int? toughness) =>
        power is null && toughness is null ? "none" : $"{power}/{toughness}";

    private static string Sorted<T>(IEnumerable<T> values) =>
        string.Join(",", values.Select(v => v!.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}
