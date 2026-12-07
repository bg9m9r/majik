using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game;

/// <summary>
/// CR 903.3 — one commander of a game. Being a commander belongs to the card,
/// not to the object it currently is, so it is named by the card's id
/// (<see cref="ObjectRef.CardId"/>): the same in every zone, face up or face
/// down, under any controller and after any number of zone changes.
/// </summary>
/// <param name="Card">The commander card's id.</param>
/// <param name="Owner">The id of the player whose commander it is.</param>
/// <param name="IdentityAtStart">CR 903.4a — its colour identity, fixed as the
/// game began.</param>
public sealed record CommanderInfo(Guid Card, Guid Owner, IReadOnlySet<ManaColor> IdentityAtStart);

/// <summary>
/// CR 903 — what a game knows about its commanders: which cards they are
/// (CR 903.3), how often each player has cast each from the command zone
/// (CR 903.8) and the combat damage each has dealt to each player
/// (CR 903.10a). One per <see cref="Game"/>, empty in a game without
/// commanders, copied into a simulated copy by
/// <see cref="GameBuilder.BuildCopy"/>. Keyed by card id and player id only,
/// so it is the same record for two players and for five.
/// </summary>
public sealed class CommanderState
{
    /// <summary>CR 903.10a.</summary>
    public const int LethalCombatDamage = 21;

    private readonly List<CommanderInfo> _commanders = new();
    private readonly Dictionary<Guid, CommanderInfo> _byCard = new();
    private readonly Dictionary<(Guid Commander, Guid Player), int> _castsFromCommandZone = new();
    private readonly Dictionary<(Guid Commander, Guid Player), int> _combatDamage = new();

    internal CommanderState() { }

    /// <summary>The game's commanders, in seat order.</summary>
    public IReadOnlyList<CommanderInfo> Commanders => _commanders;

    /// <summary>CR 903.3 — whether the card with this id is a commander.</summary>
    public bool IsCommander(Guid cardId) => _byCard.ContainsKey(cardId);

    /// <summary>
    /// CR 903.3 — whether <paramref name="card"/> is a commander. Asked of the
    /// card an object is, never of its characteristics: a face-down permanent
    /// is the card it represents (CR 708.2) and a back-face object the
    /// double-faced card it is a face of (CR 712.8a), while a copy of a
    /// commander, token or not, is another card and so is not one (CR 707.2).
    /// </summary>
    public bool IsCommander(ICard card) => Of(card) is not null;

    /// <summary>The commander <paramref name="card"/> is, or null.</summary>
    public CommanderInfo? Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (_byCard.Count == 0) return null;
        // A stand-in may stand for a stand-in (a face-down back face).
        for (var depth = 0; depth < 4 && ZoneService.StandsFor(card) is { } real; depth++) card = real;
        return _byCard.GetValueOrDefault(card is Card concrete ? concrete.Ref.CardId : card.InstanceId);
    }

    /// <summary>The commanders <paramref name="player"/> began the game with
    /// (one, or two with a partner ability, CR 702.124).</summary>
    public IReadOnlyList<CommanderInfo> Of(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return _commanders.Where(c => c.Owner == player.Id).ToList();
    }

    /// <summary>CR 903.8 — how often the player has cast this commander from
    /// the command zone this game.</summary>
    public int CastsFromCommandZone(Guid commander, Guid player) =>
        _castsFromCommandZone.GetValueOrDefault((commander, player));

    /// <summary>CR 903.10a — the combat damage this commander has dealt to the
    /// player this game.</summary>
    public int CombatDamageDealt(Guid commander, Guid player) =>
        _combatDamage.GetValueOrDefault((commander, player));

    /// <summary>CR 704.6c — whether one commander has dealt
    /// <see cref="LethalCombatDamage"/> or more combat damage to the player.</summary>
    public bool HasTakenLethalCombatDamage(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        foreach (var (key, dealt) in _combatDamage)
            if (key.Player == player.Id && dealt >= LethalCombatDamage) return true;
        return false;
    }

    /// <summary>Every (commander, player) pair a count is kept for: what
    /// <see cref="CastsFromCommandZone"/> and <see cref="CombatDamageDealt"/>
    /// are not zero for.</summary>
    public IEnumerable<(Guid Commander, Guid Player)> CountedPairs =>
        _castsFromCommandZone.Keys.Concat(_combatDamage.Keys).Distinct();

    /// <summary>CR 903.6 — <paramref name="card"/> is
    /// <paramref name="owner"/>'s commander from now on.</summary>
    internal void Designate(Card card, Player owner, ICardRepository? cards)
    {
        var info = new CommanderInfo(card.Ref.CardId, owner.Id, IdentityOf(card, cards));
        _byCard.Add(info.Card, info);
        _commanders.Add(info);
    }

    /// <summary>CR 903.8 — <paramref name="player"/> has cast
    /// <paramref name="commander"/> from the command zone.</summary>
    internal void NoteCastFromCommandZone(ICard commander, Player player) =>
        Add(_castsFromCommandZone, commander, player, 1);

    /// <summary>CR 903.10a — <paramref name="commander"/> has dealt
    /// <paramref name="amount"/> combat damage to <paramref name="player"/>.</summary>
    internal void NoteCombatDamage(ICard commander, Player player, int amount)
    {
        if (amount > 0) Add(_combatDamage, commander, player, amount);
    }

    private void Add(Dictionary<(Guid, Guid), int> counts, ICard commander, Player player, int amount)
    {
        var info = Of(commander)
            ?? throw new ArgumentException($"{commander.Name} is not a commander (CR 903.3).", nameof(commander));
        var key = (info.Card, player.Id);
        counts[key] = counts.GetValueOrDefault(key) + amount;
    }

    /// <summary>The same state for a simulated copy: card ids and player ids
    /// are the same there, so nothing is rebound.</summary>
    internal CommanderState Copy()
    {
        var copy = new CommanderState();
        copy._commanders.AddRange(_commanders);
        foreach (var (id, info) in _byCard) copy._byCard.Add(id, info);
        foreach (var (key, count) in _castsFromCommandZone) copy._castsFromCommandZone.Add(key, count);
        foreach (var (key, count) in _combatDamage) copy._combatDamage.Add(key, count);
        return copy;
    }

    /// <summary>
    /// CR 903.4 — the card's colour identity: the card data's, which counts the
    /// rules text and every face; for a card the data does not know (a
    /// hand-made one), the colours of its mana cost and colour indicator.
    /// </summary>
    private static IReadOnlySet<ManaColor> IdentityOf(Card card, ICardRepository? cards)
    {
        if (cards?.GetByName(card.Name) is not { } entity) return CardColors.GetColors(card);
        var identity = new HashSet<ManaColor>();
        foreach (var letter in entity.ColorIdentity)
        {
            switch (letter)
            {
                case 'W': identity.Add(ManaColor.White); break;
                case 'U': identity.Add(ManaColor.Blue); break;
                case 'B': identity.Add(ManaColor.Black); break;
                case 'R': identity.Add(ManaColor.Red); break;
                case 'G': identity.Add(ManaColor.Green); break;
            }
        }
        return identity;
    }
}
