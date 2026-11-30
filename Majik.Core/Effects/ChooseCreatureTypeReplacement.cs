using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// #4142 — the creature type chosen for one permanent "as it enters" (CR 614.12,
/// 205.3m). A new object each time the permanent enters (CR 400.7), so the
/// choice is made again.
/// </summary>
public sealed class CreatureTypeChoice
{
    /// <summary>The chosen type's printed name ("Elf", "Assembly-Worker"); null
    /// until chosen.</summary>
    public string? Chosen { get; private set; }

    /// <summary>The chosen type as a <see cref="CardSubtype"/>, or null when
    /// none is chosen or the type has no enum value yet (#4128: those types
    /// are dropped from the cards that print them, so nothing has them).</summary>
    public CardSubtype? Subtype => Chosen is { } name ? CreatureTypes.ToSubtype(name) : null;

    public void Choose(string name) => Chosen = name;
}

/// <summary>
/// #4142 — every creature type a player may choose (CR 205.3m), and how a
/// chosen name is matched against a permanent.
/// </summary>
public static class CreatureTypes
{
    private static readonly Lazy<IReadOnlyList<string>> _all = new(Load);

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
        foreach (var e in new EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            foreach (var face in e.TypeLine.Split(" // "))
            {
                var dash = face.IndexOf('—');
                if (dash < 0) continue;
                var types = face[..dash];
                var creatureLine = types.Contains("Creature", StringComparison.Ordinal)
                    || types.Contains("Kindred", StringComparison.Ordinal)
                    || types.Contains("Tribal", StringComparison.Ordinal);
                foreach (var sub in face[(dash + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    (creatureLine ? (ISet<string>)onCreatures : elsewhere).Add(sub);
            }
        }
        return onCreatures.Where(n => !elsewhere.Contains(n)).ToList();
    }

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
    /// chooser's own creatures on the battlefield and in hand. The bot takes
    /// the first; a person sees them at the top of the list.
    /// </summary>
    public static IReadOnlyList<string> Ranked(Player chooser, IReadOnlyList<Player> players, bool againstOpponents)
    {
        IEnumerable<ICard> pool = againstOpponents
            ? players.Where(p => !ReferenceEquals(p, chooser)).SelectMany(p => p.Zones.Battlefield.GetCards())
            : chooser.Zones.Battlefield.GetCards().Concat(chooser.Zones.Hand.GetCards());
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

    /// <param name="againstOpponents">True when the chosen type is hurt (Plague
    /// Engineer): the bot ranks the opponents' types first.</param>
    public ChooseCreatureTypeReplacement(ICard card, CreatureTypeChoice choice, Func<IReadOnlyList<Player>> players, bool againstOpponents)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _choice = choice ?? throw new ArgumentNullException(nameof(choice));
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _againstOpponents = againstOpponents;
    }

    public bool OneShot => false;
    public object? Tag => this;
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    /// <summary>No context to ask on: the first ranked type is chosen, so the
    /// permanent never enters with no type.</summary>
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        var chooser = intent.Controller ?? _card.Owner;
        if (chooser is not null) _choice.Choose(CreatureTypes.Ranked(chooser, _players(), _againstOpponents)[0]);
        return intent;
    }

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        var chooser = intent.Controller ?? _card.Owner;
        if (chooser is null) return intent;
        var ranked = CreatureTypes.Ranked(chooser, _players(), _againstOpponents);
        _choice.Choose(ranked[0]);
        var agent = ctx.Agent ?? AgentRegistry.Get(chooser);
        if (agent is null) return intent;

        var req = new ChoiceRequest(
            ChoiceKind.PickOne,
            $"{_card.Name}: choose a creature type",
            Min: 1, Max: 1,
            Candidates: ranked.Cast<object>().ToList(),
            Intent: _againstOpponents ? BotIntent.Removal : BotIntent.Buff);
        var picked = await agent.ChooseAsync(ctx.Game!, req, ctx.Ct).ConfigureAwait(false);
        if (picked.Count > 0 && picked[0] is string name && CreatureTypes.All.Contains(name)) _choice.Choose(name);
        return intent;
    }
}
