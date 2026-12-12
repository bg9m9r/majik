using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, sacrifice a creature or pay
/// {3}{B}." — Spark Harvest (Ikoria, {B}, Sorcery). Disjunctive additional
/// cost (CR 601.2f) where the caster picks ONE of the two payment modes at
/// announcement time: sacrifice a creature, or pay the additional
/// <see cref="ManaCost"/> on top of the spell's printed mana cost.
///
/// CR 601.2b / 601.2h — the player chooses which option to pay
/// (<see cref="IChooseCostOption"/>, asked before the total cost is
/// determined), then which creature (<see cref="ISacrificeChoiceCost"/>).
/// When the mana is chosen it joins the total cost
/// (<see cref="IAddsManaToTotalCost"/>, CR 601.2f) and is paid with it. With
/// no option asked (a test or an engine-made cast) a creature is sacrificed
/// while there is one, else the mana is paid.
/// </summary>
public sealed class SacrificeCreatureOrPayManaAdditionalCost : CostWithSource, IAddsManaToTotalCost, ISacrificeChoiceCost, IChooseCostOption
{
    private readonly IEventBus? _eventBus;
    private Permanent? _chosenSacrifice;

    /// <summary>The mana required by the pay-mana option (Spark Harvest: {3}{B}).</summary>
    public ManaCost ManaAmount { get; }

    public SacrificeCreatureOrPayManaAdditionalCost(ManaCost manaAmount, IEventBus? eventBus = null)
    {
        ManaAmount = manaAmount ?? throw new ArgumentNullException(nameof(manaAmount));
        _eventBus = eventBus;
        CostOptions = new[] { new CostOption(0, "sacrifice a creature"), new CostOption(1, $"pay {ManaAmount.ToBraceString()}", IsMana: true) };
    }

    /// <summary>The creature sacrificed, or null when the mana was paid.</summary>
    public Permanent? Sacrificed { get; private set; }

    /// <summary>True when the mana option was paid.</summary>
    public bool PaidMana { get; private set; }

    public string Description => $"sacrifice a creature or pay {ManaAmount}";

    /// <inheritdoc/>
    public IReadOnlyList<CostOption> CostOptions { get; }

    /// <inheritdoc/>
    public int? ChosenOption { get; private set; }

    public int SacrificeCount => ChosenOption == 1 ? 0 : 1;

    /// <inheritdoc/>
    public void ChooseOption(int? index) => ChosenOption = index;

    /// <inheritdoc/>
    public bool CanPayOption(Player caster, ICard? spell, int index) =>
        caster != null && (index != 0 || Creatures(caster).Count > 0);

    private IReadOnlyList<Permanent> Creatures(Player caster) =>
        SacrificeChoice.Eligible(caster, SacrificeChoice.IsCreature, Cause);

    /// <summary>CR 701.21a — the creatures the caster controls, unless the mana was chosen.</summary>
    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null || ChosenOption == 1 ? Array.Empty<Permanent>() : Creatures(player);

    /// <summary>Stamp the creature the player chose (CR 601.2h).</summary>
    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        _chosenSacrifice = chosen.Count > 0 ? chosen[0] : null;

    // CR 601.2f — a creature to sacrifice, or else the mana joins the total cost.
    public bool CanPay(Player caster) => caster != null;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        var eligible = EligiblePermanents(caster);
        if (eligible.Count > 0)
        {
            // CR 400.7 — the choice counts only while it is still eligible.
            var sacPick = _chosenSacrifice is { } c && eligible.Contains(c) ? c : eligible[0];
            _chosenSacrifice = null;
            SacrificeCostHelper.Sacrifice(caster, sacPick, CostSource);
            Sacrificed = sacPick;
            return true;
        }

        // CR 601.2f — the mana joined the total cost (ManaAddedToTotal) and
        // is paid with it, from lands as well as the pool.
        PaidMana = true;
        return true;
    }

    /// <summary>The mana this cost adds to the total: when the mana option is
    /// chosen, or (nothing chosen) when there is no creature to sacrifice.</summary>
    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell) =>
        caster == null ? null
        : ChosenOption switch
        {
            1 => ManaAmount,
            0 => null,
            _ => Creatures(caster).Count == 0 ? ManaAmount : null,
        };
}
