using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

// #4014 — CR 601.2f-h: the cost classes behind the printed wordings
// AdditionalCostSentence reads, beyond the older single-wording classes. A
// sacrifice asks which permanents (ISacrificeChoiceCost, #4041); the others
// pay the first eligible object until #4133 makes them ask.

/// <summary>"Sacrifice a permanent", "sacrifice a nonland permanent",
/// "sacrifice a creature or enchantment", "sacrifice two creatures" (CR 701.21).</summary>
public sealed class SacrificePermanentsAdditionalCost : IAdditionalCost, ISacrificeChoiceCost
{
    private readonly Func<Permanent, bool> _eligible;
    private readonly IEventBus? _eventBus;
    private readonly List<Permanent> _sacrificed = new();
    private IReadOnlyList<Permanent>? _chosen;

    public SacrificePermanentsAdditionalCost(int count, string noun, Func<Permanent, bool> eligible, IEventBus? eventBus = null)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
        _eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        _eventBus = eventBus;
        Description = $"sacrifice {noun}";
    }

    public int Count { get; }
    public string Description { get; }
    public IReadOnlyList<Permanent> Sacrificed => _sacrificed;

    public List<Permanent> Eligible(Player caster) =>
        Majik.Core.Primitives.SacrificeChoice.Controlled(caster).OfType<Permanent>()
            .Where(p => p.Zone == ZoneType.Battlefield && ReferenceEquals(p.Controller ?? caster, caster) && _eligible(p))
            .ToList();

    public bool CanPay(Player caster) => caster != null && Eligible(caster).Count >= Count;

    int ISacrificeChoiceCost.SacrificeCount => Count;

    IReadOnlyList<Permanent> ISacrificeChoiceCost.EligiblePermanents(Player player) => Eligible(player);

    /// <summary>CR 601.2h — the permanents the player chose, stamped before payment.</summary>
    void ISacrificeChoiceCost.ChoosePermanents(IReadOnlyList<Permanent> chosen) => _chosen = chosen;

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        var eligible = Eligible(caster);
        // The chosen permanents when the choice was asked and is still legal;
        // otherwise (no agent asked: a test or an engine-made cast) the first eligible.
        var picks = _chosen is { } chosen && chosen.Count == Count && chosen.All(eligible.Contains)
            ? chosen
            : eligible.Take(Count).ToList();
        _chosen = null;
        SacrificeCostHelper.Sacrifice(caster, picks);
        _sacrificed.AddRange(picks);
        return true;
    }
}

/// <summary>"Exile a creature card from your graveyard", "exile an instant or
/// sorcery card from your graveyard" (CR 601.2h).</summary>
public sealed class ExileGraveyardCardsAdditionalCost : IAdditionalCost, IChooseCardsCost
{
    private readonly Func<ICard, bool> _eligible;
    private readonly List<ICard> _exiled = new();

    public ExileGraveyardCardsAdditionalCost(int count, string noun, Func<ICard, bool> eligible)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
        _eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        Description = $"exile {noun} from your graveyard";
    }

    public int Count { get; }
    public string Description { get; }
    public IReadOnlyList<ICard> Exiled => _exiled;

    public int CardCount => Count;

    public BotIntent ChoiceIntent => BotIntent.GraveyardExileCost;

    /// <summary>The cards the player chose (CR 601.2h).</summary>
    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : Majik.Core.Players.Agents.GraveyardExileCostPolicy.LeastValuableFirst(Eligible(player, null));

    private List<ICard> Eligible(Player caster, ICard? spell) =>
        caster.Zones.Graveyard.GetCards().Where(c => !ReferenceEquals(c, spell) && _eligible(c)).ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    /// <summary>A spell cast from the graveyard does not pay with itself.</summary>
    public bool CanPayToCast(Player caster, ICard? spell) => caster != null && Eligible(caster, spell).Count >= Count;

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        // CR 601.2h — exactly the cards the player chose (ChosenCards.Resolve).
        foreach (var card in Majik.Core.Costs.ChosenCards.Resolve(this, caster).ToList())
        {
            caster.Zones.Graveyard.RemoveCard(card);
            caster.Zones.Exile.AddCard(card); // the zone funnel sets the zone
            _exiled.Add(card);
        }
        return true;
    }
}

/// <summary>"Reveal a creature card from your hand" (CR 701.20): nothing
/// moves; the cast is illegal without such a card (CR 601.2g).</summary>
public sealed class RevealACardAdditionalCost : IAdditionalCost
{
    private readonly Func<ICard, bool> _eligible;

    public RevealACardAdditionalCost(string noun, Func<ICard, bool> eligible)
    {
        _eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        Description = $"reveal {noun} from your hand";
    }

    public string Description { get; }
    public ICard? Revealed { get; private set; }

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) =>
        caster != null && AdditionalCostHand.Without(caster, spell).Any(_eligible);

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        Revealed = AdditionalCostHand.Without(caster, null).FirstOrDefault(_eligible);
        return Revealed != null;
    }
}

/// <summary>"Behold a Merfolk" (CR 701.62): choose a Merfolk you control or
/// reveal a Merfolk card from your hand. Nothing moves.</summary>
public sealed class BeholdAdditionalCost : IAdditionalCost
{
    public BeholdAdditionalCost(CardSubtype subtype)
    {
        Subtype = subtype;
        Description = $"behold a {subtype}";
    }

    public CardSubtype Subtype { get; }
    public string Description { get; }
    public ICard? Beheld { get; private set; }

    private ICard? Candidate(Player caster, ICard? spell) =>
        (ICard?)Majik.Core.Primitives.SacrificeChoice.Controlled(caster).OfType<Permanent>()
            .FirstOrDefault(p => ReferenceEquals(p.Controller ?? caster, caster) && CurrentTypes.HasSubtype(p, Subtype))
        ?? AdditionalCostHand.Without(caster, spell).FirstOrDefault(c => CurrentTypes.HasSubtype(c, Subtype));

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) => caster != null && Candidate(caster, spell) != null;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        Beheld = Candidate(caster, null);
        return Beheld != null;
    }
}

/// <summary>"Discard a land card" (CR 701.9).</summary>
public sealed class DiscardTypedCardAdditionalCost : IAdditionalCost, IChooseCardToDiscardCost
{
    private readonly CardType _type;

    public DiscardTypedCardAdditionalCost(CardType type)
    {
        _type = type;
        Description = $"discard a {type.ToString().ToLowerInvariant()} card";
    }

    public string Description { get; }

    /// <summary>The card the player chose (CR 601.2h).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null ? Array.Empty<ICard>() : player.Zones.Hand.GetCards().Where(c => CurrentTypes.HasType(c, _type)).ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) =>
        caster != null && AdditionalCostHand.Without(caster, spell).Any(c => CurrentTypes.HasType(c, _type));

    public bool Pay(Player caster)
    {
        var pick = ChosenDiscard.DiscardChosen(this, caster);
        if (pick == null) return false;
        Discarded = pick;
        return true;
    }

    void ICost.Pay(Player player)
    {
        if (!Pay(player))
            throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException($"Cannot pay {Description}.");
    }
}

/// <summary>"Return a land you control to its owner's hand" (CR 601.2h).</summary>
public sealed class ReturnPermanentYouControlAdditionalCost : IAdditionalCost, IRemovesPermanentCost
{
    private readonly Func<Permanent, bool> _eligible;

    public ReturnPermanentYouControlAdditionalCost(string noun, Func<Permanent, bool> eligible)
    {
        _eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        Description = $"return {noun} you control to its owner's hand";
    }

    public string Description { get; }
    public Permanent? Returned { get; private set; }

    private List<Permanent> Eligible(Player caster) =>
        Majik.Core.Primitives.SacrificeChoice.Controlled(caster).OfType<Permanent>()
            .Where(p => p.Zone == ZoneType.Battlefield && ReferenceEquals(p.Controller ?? caster, caster) && _eligible(p))
            .ToList();

    public bool CanPay(Player caster) => caster != null && Eligible(caster).Count > 0;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        var pick = Eligible(caster).FirstOrDefault();
        if (pick == null) return false;
        Majik.Core.Primitives.Fx.BounceToHand(pick, Majik.Core.Services.ZoneServiceRegistry.Get(caster));
        Returned = pick;
        return true;
    }
}

/// <summary>"Tap an untapped creature you control", "tap four untapped
/// creatures you control", "tap an untapped artifact you control".</summary>
public sealed class TapUntappedPermanentsAdditionalCost : IAdditionalCost, ITapChoiceCost
{
    private readonly Func<Permanent, bool> _eligible;
    private IReadOnlyList<Permanent>? _chosen;

    public TapUntappedPermanentsAdditionalCost(int count, string noun, Func<Permanent, bool> eligible)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
        _eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        Description = $"tap {noun} you control";
    }

    public int Count { get; }
    public string Description { get; }

    private List<Permanent> Eligible(Player caster) =>
        Majik.Core.Primitives.SacrificeChoice.Controlled(caster).OfType<Permanent>()
            .Where(p => p.Zone == ZoneType.Battlefield && !p.IsTapped
                        && ReferenceEquals(p.Controller ?? caster, caster) && _eligible(p))
            .ToList();

    public bool CanPay(Player caster) => caster != null && Eligible(caster).Count >= Count;

    public TapRequirement Requirement => TapRequirement.Exactly(Count);
    public IReadOnlyList<Permanent> EligibleToTap(Player player) => Eligible(player);
    public void ChooseTapped(IReadOnlyList<Permanent>? chosen) => _chosen = chosen?.ToList();

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        var eligible = Eligible(caster);
        var tapped = _chosen is { } c && c.All(eligible.Contains) && Requirement.Refusal(c) is null
            ? c
            : eligible.Take(Count).ToList();
        _chosen = null;
        using (Majik.Core.Primitives.Fx.ChangeTogether(caster))
        {
            foreach (var p in tapped) Majik.Core.Primitives.Fx.Tap(p, caster, asCost: true);
        }
        return true;
    }
}

/// <summary>"Put a -1/-1 counter on a creature you control" (CR 122.1).</summary>
public sealed class MinusCounterOnCreatureAdditionalCost : IAdditionalCost
{
    public string Description => "put a -1/-1 counter on a creature you control";
    public Permanent? Countered { get; private set; }

    private static Permanent? Candidate(Player caster) =>
        Majik.Core.Primitives.SacrificeChoice.Controlled(caster).Creatures()
            .FirstOrDefault(c => c.Zone == ZoneType.Battlefield && ReferenceEquals(c.Controller ?? caster, caster)
                // "That cost can't be paid" on a creature that can't get one.
                && Majik.Core.Services.CountersService.CanPut(c, CounterType.MinusOneMinusOne));

    public bool CanPay(Player caster) => caster != null && Candidate(caster) != null;

    public bool Pay(Player caster)
    {
        if (caster == null || Candidate(caster) is not { } creature) return false;
        Majik.Core.Services.CountersService.Add(
            creature, CounterType.MinusOneMinusOne, 1, replacements: null, byEffect: false);
        Countered = creature;
        return true;
    }
}

/// <summary>
/// CR 601.2f — an additional cost one of whose options is mana ("or pay {2}").
/// When that option is the one paid, its mana joins the total cost the mana
/// payment pays (<c>CostReduction.TotalCost</c>),
/// so untapped lands pay it, not only mana already in the pool.
/// </summary>
public interface IAddsManaToTotalCost : IAdditionalCost
{
    /// <summary>The mana this cost adds to the total while
    /// <paramref name="spell"/> is cast, or null when it is paid another way.</summary>
    ManaCost? ManaAddedToTotal(Player caster, ICard? spell);
}

/// <summary>
/// "A, B, or C" — one of several costs ("pay 5 life or sacrifice a creature or
/// enchantment", "discard a card or pay {2}", "behold an Elf or pay {2}").
/// The first option that can be paid is paid; a mana option
/// (<see cref="ManaOption"/>) is paid only when no other can, and then joins
/// the total cost (<see cref="IAddsManaToTotalCost"/>).
/// </summary>
public sealed class OneOfAdditionalCost : IAddsManaToTotalCost, IChooseCostOption, IRemovesPermanentCost
{
    public OneOfAdditionalCost(IReadOnlyList<IAdditionalCost> options, ManaCost? manaOption)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.Count == 0 && manaOption is null) throw new ArgumentException("no options", nameof(options));
        ManaOption = manaOption;
        var parts = options.Select(o => o.Description).ToList();
        if (manaOption is not null) parts.Add($"pay {manaOption}");
        Description = string.Join(" or ", parts);
        CostOptions = options.Select((o, i) => new CostOption(i, o.Description))
            .Concat(manaOption is null ? Array.Empty<CostOption>() : new[] { new CostOption(options.Count, $"pay {manaOption.ToBraceString()}", IsMana: true) })
            .ToList();
    }

    /// <summary>CR 601.2b — the options in printed order, a mana option last;
    /// the player chooses which is paid, then what that option uses
    /// (<see cref="ChosenCost"/> is asked like any other cost).</summary>
    public IReadOnlyList<CostOption> CostOptions { get; }

    /// <inheritdoc/>
    public int? ChosenOption { get; private set; }

    /// <inheritdoc/>
    public void ChooseOption(int? index) => ChosenOption = index;

    /// <inheritdoc/>
    public bool CanPayOption(Player caster, ICard? spell, int index) =>
        caster != null && (index < Options.Count ? Options[index].CanPayToCast(caster, spell) : ManaOption is not null);

    /// <summary>The non-mana option chosen, or null (none chosen, or the mana).</summary>
    public IAdditionalCost? ChosenCost => ChosenOption is int i && i < Options.Count ? Options[i] : null;

    private bool ManaChosen => ChosenOption is int i && i >= Options.Count;

    public IReadOnlyList<IAdditionalCost> Options { get; }
    public ManaCost? ManaOption { get; }
    public string Description { get; }

    /// <summary>The option paid; null when the mana was.</summary>
    public IAdditionalCost? Paid { get; private set; }
    public bool PaidMana { get; private set; }

    private IAdditionalCost? Payable(Player caster, ICard? spell) =>
        ChosenOption is null
            ? Options.FirstOrDefault(o => o.CanPayToCast(caster, spell))
            : ChosenCost is { } chosen && chosen.CanPayToCast(caster, spell) ? chosen : null;

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) =>
        caster != null && (ManaOption is not null || Payable(caster, spell) is not null);

    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell) =>
        ManaOption is not null && caster != null && (ManaChosen || (ChosenOption is null && Payable(caster, spell) is null))
            ? ManaOption : null;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        if (Payable(caster, null) is { } option)
        {
            if (!option.Pay(caster)) return false;
            Paid = option;
            return true;
        }
        if (ChosenCost is not null) return false; // the chosen option can no longer be paid
        // The mana was added to the total cost and is paid with it.
        PaidMana = ManaOption is not null;
        return PaidMana;
    }
}
