using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2b / 601.2h — an "or" cost ("sacrifice a creature or discard a
/// card", "discard a card or pay {5}", "pay 5 life or sacrifice a creature or
/// enchantment"): the player chooses which option to pay as the spell is
/// cast, and only then which permanent or card that option uses. The option
/// is asked before the total cost is determined (CR 601.2f), so a mana option
/// that is chosen joins the total (<see cref="IAddsManaToTotalCost"/>).
/// <para>While <see cref="ChosenOption"/> is null (nothing asked: a test or an
/// engine-made cast) the cost keeps its fixed order: the first payable option,
/// a mana option last.</para>
/// </summary>
public interface IChooseCostOption
{
    /// <summary>The options, in printed order.</summary>
    IReadOnlyList<CostOption> CostOptions { get; }

    /// <summary>Whether <paramref name="caster"/> can pay option
    /// <paramref name="index"/> while casting <paramref name="spell"/>.</summary>
    bool CanPayOption(Player caster, ICard? spell, int index);

    /// <summary>The option the player chose, or null.</summary>
    int? ChosenOption { get; }

    /// <summary>Stamp the player's choice; null clears it.</summary>
    void ChooseOption(int? index);
}

/// <summary>One option of an "or" cost, as the player sees it
/// (<see cref="Label"/>). <see cref="IsMana"/> marks a mana option.</summary>
public sealed record CostOption(int Index, string Label, bool IsMana = false)
{
    /// <inheritdoc/>
    public override string ToString() => Label;
}
