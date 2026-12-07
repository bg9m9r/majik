using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// #4142 — the creature type chosen for one permanent "as it enters" (CR 614.12,
/// 205.3m). A new object each time the permanent enters (CR 400.7), so the
/// choice is made again.
/// </summary>
public sealed class CreatureTypeChoice
{
    private readonly ICard _card;
    private string? _chosen;
    private int _entry = -1;

    public CreatureTypeChoice(ICard card) => _card = card ?? throw new ArgumentNullException(nameof(card));

    /// <summary>The chosen type's printed name ("Elf", "Assembly-Worker"), or
    /// null: none chosen for the object on the battlefield now. A choice made
    /// for an earlier object of the card (before it left and came back, CR
    /// 400.7) is never the current one.</summary>
    public string? Chosen => _chosen is not null && _card.Zone == ZoneType.Battlefield
        && (ZoneChanges() == _entry || ZoneChanges() == _entry + 1) ? _chosen : null;

    /// <summary>The chosen type as a <see cref="CardSubtype"/>, or null when
    /// none is chosen or the type has no enum value yet (#4128: those types
    /// are dropped from the cards that print them, so nothing has them).</summary>
    public CardSubtype? Subtype => Chosen is { } name ? CreatureTypes.ToSubtype(name) : null;

    /// <summary>Record <paramref name="name"/> for the object now entering
    /// (asked by the entering replacement, before or as the move commits).</summary>
    public void Choose(string name)
    {
        _chosen = name;
        _entry = ZoneChanges();
    }

    /// <summary>The entering object gets no type (it could not be asked).</summary>
    public void Clear()
    {
        _chosen = null;
        _entry = -1;
    }

    private int ZoneChanges() => (_card as Card)?.ZoneChangeCount ?? 0;

    /// <summary>
    /// #4160 — "As this enters, choose a creature type" for a card built for a
    /// game: registers the <see cref="ChooseCreatureTypeReplacement"/> that asks
    /// the entering permanent's controller (CR 614.12) and returns the choice the
    /// card's abilities read (through <see cref="CardBuildContext.WhileOnBattlefield"/>,
    /// or lazily in a mana ability's spend restriction).
    /// </summary>
    /// <param name="againstOpponents">The chosen type is hurt (Plague Engineer):
    /// the bot ranks the opponents' types first.</param>
    /// <param name="asItEnters">What else happens to the entering permanent
    /// because of the choice (Banner of Kinship's fellowship counters, CR
    /// 614.1c): given the move, the chosen type and the chooser.</param>
    public static CreatureTypeChoice AskAsItEnters(CardBuildContext ctx, ICard card, bool againstOpponents = false,
        Func<ZoneMoveIntent, string, Player, ZoneMoveIntent>? asItEnters = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(card);
        var s = ctx.Services;
        var choice = new CreatureTypeChoice(card);
        s.Replacements.Register(new ChooseCreatureTypeReplacement(card, choice, s.Players, againstOpponents, s.Zones, asItEnters));
        return choice;
    }
}

/// <summary>
/// #4142 — one creature type offered on the "choose a creature type" prompt.
/// <see cref="ToString"/> is the option's label: the type's name, marked with
/// <see cref="NoCardMarker"/> when no card in the engine carries the type yet
/// (#4128: <see cref="CardSubtype"/> has no value for it), so choosing it is
/// legal (CR 205.3m) but matches nothing.
/// </summary>
public sealed record CreatureTypeOption(string Name)
{
    public const string NoCardMarker = " *";

    public bool CarriedByCards => CreatureTypes.ToSubtype(Name) is not null;

    public override string ToString() => CarriedByCards ? Name : Name + NoCardMarker;
}

/// <summary>
/// #4142 — every creature type a player may choose (CR 205.3m), and how a
/// chosen name is matched against a permanent.
/// </summary>
public static class CreatureTypes
{
    private static readonly Lazy<IReadOnlyList<string>> _all = new(Load);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ICard, CreatureTypeChoice> _choices = new();

    /// <summary>The type chosen for <paramref name="card"/> as it entered, or
    /// null when it chooses none or has not chosen yet (what a client shows on
    /// the permanent).</summary>
    public static string? ChosenFor(ICard card) =>
        _choices.TryGetValue(card, out var c) ? c.Chosen : null;

    /// <summary>#4160 — <see cref="ChosenFor"/> as a <see cref="CardSubtype"/>,
    /// or null (none chosen, or a type with no enum value, #4128).</summary>
    public static CardSubtype? ChosenSubtypeFor(ICard card) =>
        ChosenFor(card) is { } name ? ToSubtype(name) : null;

    /// <summary>CR 205.3m, 614.12 — whether <paramref name="card"/> is of the
    /// creature type chosen as <paramref name="source"/> entered: a spend
    /// restriction's "of the chosen type". While no type is chosen for the
    /// source (it was not asked), the restriction keeps the rest of its words and
    /// no type refinement; a chosen type with no enum value (#4128) matches
    /// nothing.</summary>
    public static bool IsOfChosenType(ICard card, ICard source)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(source);
        if (ChosenFor(source) is not { } name) return true;
        return ToSubtype(name) is { } subtype && card.HasSubtype(subtype);
    }

    internal static void Track(ICard card, CreatureTypeChoice choice) => _choices.AddOrUpdate(card, choice);

    /// <summary>#4148 — a simulated copy of <paramref name="original"/> sees its
    /// chosen type: the copy's own choice object (rebound to the copy's card).</summary>
    internal static void CarryOver(Card original, Card copy, Majik.Core.Simulation.SimRebinder rebinder)
    {
        if (_choices.TryGetValue(original, out var choice))
            _choices.AddOrUpdate(copy, (CreatureTypeChoice)rebinder.Rebind(choice)!);
    }

    /// <summary>
    /// Every creature type printed in the card pool: the subtypes on the type
    /// line of each creature or kindred card. Read from the card data, not from
    /// <see cref="CardSubtype"/>, so a type the enum lacks (#4128) is still
    /// offered; it matches nothing until #4128 gives it a value.
    /// </summary>
    public static IReadOnlyList<string> All => _all.Value;

    private static IReadOnlyList<string> Load()
    {
        // A subtype on a creature or kindred type line is a creature type,
        // unless it also stands on a line that is neither (Dryad Arbor's
        // Forest, a kindred Equipment or Aura): those are land, artifact or
        // enchantment types (CR 205.3).
        var onCreatures = new SortedSet<string>(StringComparer.Ordinal);
        var elsewhere = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            foreach (var face in e.TypeLine.Split(" // "))
            {
                var dash = face.IndexOf('—');
                if (dash < 0) continue;
                var types = face[..dash];
                var creatureLine = types.Contains("Creature", StringComparison.Ordinal)
                    || types.Contains("Kindred", StringComparison.Ordinal)
                    || types.Contains("Tribal", StringComparison.Ordinal);
                foreach (var sub in Subtypes(face[(dash + 1)..]))
                    (creatureLine ? (ISet<string>)onCreatures : elsewhere).Add(sub);
            }
        }
        return onCreatures.Where(n => !elsewhere.Contains(n)).ToList();
    }

    /// <summary>The creature types written with a space (CR 205.3m: "Time
    /// Lord"); every other subtype is one word.</summary>
    private static readonly string[] MultiWord = ["Time Lord"];

    internal static IEnumerable<string> Subtypes(string afterDash)
    {
        var rest = afterDash.Trim();
        foreach (var m in MultiWord)
        {
            if (!rest.Contains(m, StringComparison.Ordinal)) continue;
            yield return m;
            rest = rest.Replace(m, " ", StringComparison.Ordinal);
        }
        foreach (var w in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)) yield return w;
    }

    // Enum values no card in the pool prints (tokens and unreleased types): their
    // category is stated here, because the card data cannot say. The guard test
    // (every CardSubtype is classified) fails when a value is in neither place.
    private static readonly CardSubtype[] UnprintedCreatureTypes =
    [
        CardSubtype.Germ, CardSubtype.Army, CardSubtype.Llama, CardSubtype.Jock, CardSubtype.Naga,
        CardSubtype.Servo, CardSubtype.Spawn, CardSubtype.Scion, CardSubtype.Blinkmoth,
    ];

    private static readonly CardSubtype[] UnprintedNonCreatureTypes =
    [
        CardSubtype.Wastes, CardSubtype.Lair, CardSubtype.Blood, CardSubtype.Map,
    ];

    private static readonly Lazy<IReadOnlyList<CardSubtype>> _allSubtypes = new(() =>
        All.Select(ToSubtype).Where(st => st is not null).Select(st => st!.Value)
            .Concat(UnprintedCreatureTypes).Distinct().ToList());

    private static readonly Lazy<HashSet<CardSubtype>> _creatureSet = new(() => [.. _allSubtypes.Value]);

    /// <summary>Every creature type (CR 205.3m) as a <see cref="CardSubtype"/>: the
    /// one source for "all creature types", changeling (CR 702.73a) and "loses all
    /// creature types".</summary>
    public static IReadOnlyList<CardSubtype> AllSubtypes => _allSubtypes.Value;

    /// <summary>True when <paramref name="st"/> is a creature type, not a land,
    /// artifact, enchantment, planeswalker, battle, instant or sorcery type
    /// (CR 205.3g-q).</summary>
    public static bool IsCreatureType(CardSubtype st) => _creatureSet.Value.Contains(st);

    /// <summary>True when the category of <paramref name="st"/> is known: printed as a
    /// creature type, or printed only elsewhere, or stated for the unprinted values.</summary>
    public static bool IsClassified(CardSubtype st) =>
        UnprintedCreatureTypes.Contains(st) || UnprintedNonCreatureTypes.Contains(st) || _printed.Value.Contains(st);

    private static readonly Lazy<HashSet<CardSubtype>> _printed = new(() =>
    {
        var set = new HashSet<CardSubtype>();
        foreach (var e in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue))
            foreach (var face in e.TypeLine.Split(" // "))
            {
                var dash = face.IndexOf('—');
                if (dash < 0) continue;
                foreach (var sub in Subtypes(face[(dash + 1)..]))
                    if (ToSubtype(sub) is { } st) set.Add(st);
            }
        return set;
    });

    /// <summary>The <see cref="CardSubtype"/> for a creature type's printed name,
    /// or null when the enum has none (#4128).</summary>
    public static CardSubtype? ToSubtype(string name)
    {
        var key = new string(name.Where(char.IsLetter).ToArray());
        return Enum.TryParse<CardSubtype>(key, ignoreCase: true, out var st) ? st : null;
    }

    /// <summary>
    /// The types to list first for <paramref name="chooser"/>: for a choice that
    /// hurts (Plague Engineer), the types most common among the opponents'
    /// creatures on the battlefield; otherwise the types most common among the
    /// chooser's own creature cards (battlefield, hand, library, graveyard: the
    /// deck, which its player knows). The bot takes
    /// the first; a person sees them at the top of the list.
    /// </summary>
    public static IReadOnlyList<string> Ranked(Player chooser, IReadOnlyList<Player> players, bool againstOpponents)
    {
        IEnumerable<ICard> pool = againstOpponents
            ? players.Where(p => !ReferenceEquals(p, chooser)).SelectMany(p => p.Zones.Battlefield.GetCards())
            // The chooser's own deck: what they control and every card of
            // theirs in hand, library and graveyard. A player knows their own
            // decklist, so the library's contents (never its order) are fair
            // to count; a turn-one Cavern of Souls names the deck's type even
            // before a creature is drawn.
            : chooser.Zones.Battlefield.GetCards().Concat(chooser.Zones.Hand.GetCards())
                .Concat(chooser.Zones.Library.GetCards()).Concat(chooser.Zones.Graveyard.GetCards());
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in pool.Where(c => c.HasType(CardType.Creature)))
            foreach (var name in All)
                if (ToSubtype(name) is { } st && c.HasSubtype(st))
                    counts[name] = counts.GetValueOrDefault(name) + 1;
        var top = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key).ToList();
        return top.Concat(All.Where(n => !counts.ContainsKey(n))).ToList();
    }
}

/// <summary>
/// #4142 / CR 614.12 — "As this enters, choose a creature type." Watches the
/// permanent's own move onto the battlefield and, on the async path, asks its
/// controller through <see cref="IPlayerAgent.ChooseAsync"/> (a pick-one over
/// every creature type, <see cref="CreatureTypes.All"/>), then records the
/// pick on the permanent's <see cref="CreatureTypeChoice"/>. The move itself is
/// not changed. The factory reads the choice when the permanent's static
/// abilities register (<see cref="CardBuildContext.WhileOnBattlefield"/>).
/// </summary>
public sealed class ChooseCreatureTypeReplacement : IReplacementEffect<ZoneMoveIntent>
{
    private readonly ICard _card;
    private readonly CreatureTypeChoice _choice;
    private readonly Func<IReadOnlyList<Player>> _players;
    private readonly bool _againstOpponents;
    private readonly ZoneService? _zones;
    private readonly Func<ZoneMoveIntent, string, Player, ZoneMoveIntent>? _asItEnters;

    /// <param name="againstOpponents">True when the chosen type is hurt (Plague
    /// Engineer): the bot ranks the opponents' types first.</param>
    /// <param name="zones">Where a move that could not ask is reported
    /// (ZoneService.ChoiceReplacementSkipped).</param>
    public ChooseCreatureTypeReplacement(ICard card, CreatureTypeChoice choice, Func<IReadOnlyList<Player>> players,
        bool againstOpponents, ZoneService? zones = null,
        Func<ZoneMoveIntent, string, Player, ZoneMoveIntent>? asItEnters = null)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _choice = choice ?? throw new ArgumentNullException(nameof(choice));
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _againstOpponents = againstOpponents;
        _zones = zones;
        _asItEnters = asItEnters;
        CreatureTypes.Track(card, choice);
    }

    public bool OneShot => false;
    public object? Tag => this;
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    /// <summary>No context to ask on: nothing is chosen for anyone (a person's
    /// choice is never made for them), so the permanent has no type, and the
    /// move is reported like a direct add that skipped the choice (#3929).
    /// A move that skips this replacement altogether also leaves no type:
    /// <see cref="CreatureTypeChoice.Chosen"/> belongs to one object.</summary>
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        _choice.Clear();
        _zones?.ReportChoiceSkipped(_card, this);
        return intent;
    }

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        _choice.Clear();
        var chooser = intent.Controller ?? _card.Owner;
        // The entering permanent's controller chooses (CR 614.12), even when
        // the move resolves in another player's context (#4195).
        var agent = chooser is null ? null : ctx.AgentFor(chooser);
        if (chooser is null || agent is null)
        {
            _zones?.ReportChoiceSkipped(_card, this);
            return intent;
        }

        var ranked = CreatureTypes.Ranked(chooser, _players(), _againstOpponents);
        var req = new ChoiceRequest(
            ChoiceKind.PickOne,
            $"{_card.Name}: choose a creature type",
            Min: 1, Max: 1,
            Candidates: ranked.Select(n => (object)new CreatureTypeOption(n)).ToList(),
            Intent: _againstOpponents ? BotIntent.Removal : BotIntent.Buff);
        var picked = await agent.ChooseAsync(ctx.Game!, req, ctx.Ct).ConfigureAwait(false);
        if (picked.Count > 0 && picked[0] is CreatureTypeOption o)
        {
            _choice.Choose(o.Name);
            // CR 614.12, 614.1c — what the choice decides about the entry itself
            // (counters it enters with) is applied to the same move.
            if (_asItEnters is not null) intent = _asItEnters(intent, o.Name, chooser);
        }
        else _zones?.ReportChoiceSkipped(_card, this);
        return intent;
    }
}
