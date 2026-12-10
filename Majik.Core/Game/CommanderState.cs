using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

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
/// <param name="Name">The card's name as the game began, when it was put face
/// up into the command zone (CR 903.6): public from then on, so it names the
/// commander wherever the card is, a hidden zone included.</param>
public sealed record CommanderInfo(Guid Card, Guid Owner, ColorSet IdentityAtStart, string Name);

/// <summary>
/// CR 903 — what a game knows about its commanders: which cards they are
/// (CR 903.3), how often each player has cast each from the command zone
/// (CR 903.8) and the combat damage each has dealt to each player
/// (CR 903.10a). One per <see cref="Game"/>, empty in a game without
/// commanders, copied into a simulated copy by
/// <see cref="GameBuilder.BuildCopy"/> (by its rebinder: card ids and player
/// ids are the same there, so only the collections become the copy's own). Keyed by card id and player id only,
/// so it is the same record for two players and for five.
/// </summary>
public sealed class CommanderState
{
    /// <summary>CR 903.10a.</summary>
    public const int LethalCombatDamage = 21;

    /// <summary>CR 903.8 — the generic mana a cast from the command zone costs
    /// more for each previous one.</summary>
    public const int TaxPerCast = 2;

    private readonly List<CommanderInfo> _commanders = new();
    private readonly Dictionary<Guid, CommanderInfo> _byCard = new();
    private readonly Dictionary<(Guid Commander, Guid Player), int> _castsFromCommandZone = new();
    private readonly Dictionary<(Guid Commander, Guid Player), int> _combatDamage = new();
    // CR 903.9a — per commander card, the object its owner chose to leave in a
    // graveyard or in exile.
    private readonly Dictionary<Guid, ObjectRef> _leftWhereItIs = new();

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
        card = TheCard(card);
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

    /// <summary>
    /// CR 903.8 — the commander tax: the generic mana the player's next cast of
    /// this commander from the command zone costs on top of its other costs,
    /// <see cref="TaxPerCast"/> for each previous such cast. An additional
    /// cost (CR 601.2f). The one statement of the amount: the cast reads it as
    /// a component of its total cost and the API shows it.
    /// </summary>
    public int CommandZoneCastTax(Guid commander, Guid player) =>
        TaxPerCast * CastsFromCommandZone(commander, player);

    /// <summary>
    /// CR 903.8 — the commander tax <paramref name="caster"/>'s cast of
    /// <paramref name="spell"/> from where it is now costs: the tax for a
    /// commander in a command zone, nothing from any other zone. Read while the
    /// spell is proposed: a card cast from there stays there until it becomes
    /// cast (CR 601.2i).
    /// </summary>
    public int TaxOn(ICard spell, Player caster)
    {
        ArgumentNullException.ThrowIfNull(spell);
        ArgumentNullException.ThrowIfNull(caster);
        return spell.Zone == ZoneType.Command && Of(spell) is { } info
            ? CommandZoneCastTax(info.Card, caster.Id)
            : 0;
    }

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

    /// <summary>
    /// CR 903.9a / 704.6d — whether <paramref name="commander"/>'s owner has
    /// answered for the object it is now: a commander that was put into a
    /// graveyard or into exile is its owner's to put into the command zone
    /// once, the next time state-based actions are checked. An object (CR
    /// 400.7) the owner has left where it is is not asked about again; the
    /// next time the card arrives there it is a new object, and a new question.
    /// </summary>
    public bool OwnerLeftItThere(ICard commander)
    {
        ArgumentNullException.ThrowIfNull(commander);
        return Of(commander) is { } info
            && TheCard(commander) is Card card
            && _leftWhereItIs.TryGetValue(info.Card, out var left)
            && left == card.Ref;
    }

    /// <summary>CR 903.9a — the commander's owner was asked about the object
    /// it is now and left it in the graveyard or exile it is in. Also said of
    /// one that starts a position there (<see cref="Game.Place"/>): it got
    /// there on an earlier turn, when its owner answered.</summary>
    internal void NoteOwnerLeftItThere(ICard commander)
    {
        var info = Of(commander)
            ?? throw new ArgumentException($"{commander.Name} is not a commander (CR 903.3).", nameof(commander));
        if (TheCard(commander) is Card card) _leftWhereItIs[info.Card] = card.Ref;
    }

    /// <summary>The card <paramref name="card"/> is or stands for
    /// (<see cref="ZoneService.StandsFor"/>).</summary>
    private static ICard TheCard(ICard card)
    {
        for (var depth = 0; depth < 4 && ZoneService.StandsFor(card) is { } real; depth++) card = real;
        return card;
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
        var info = new CommanderInfo(card.Ref.CardId, owner.Id, IdentityOf(card, cards), card.Name);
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

    /// <summary>
    /// CR 903.4 — the card's colour identity: the card data's
    /// (<see cref="CardEntity.Identity"/>), which counts the rules text and
    /// every face; for a card the data does not know (a hand-made one), the
    /// colours of its mana cost and colour indicator.
    /// </summary>
    private static ColorSet IdentityOf(Card card, ICardRepository? cards)
    {
        if (cards?.GetByName(card.Name) is { } entity) return entity.Identity;
        var identity = ColorSet.Colorless;
        foreach (var color in CardColors.GetColors(card))
        {
            identity |= color switch
            {
                ManaColor.White => ColorSet.White,
                ManaColor.Blue => ColorSet.Blue,
                ManaColor.Black => ColorSet.Black,
                ManaColor.Red => ColorSet.Red,
                ManaColor.Green => ColorSet.Green,
                _ => ColorSet.Colorless,
            };
        }
        return identity;
    }
}
