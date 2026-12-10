using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 701.21a / 601.2h / 602.2b — a cost that sacrifices one or more
/// permanents of a kind the player chooses ("Sacrifice a creature",
/// "Sacrifice another creature", "Sacrifice a Food", "Sacrifice two
/// artifacts", "As an additional cost to cast this spell, sacrifice a
/// creature"). The one shape every such cost has, for activated abilities, mana
/// abilities and the additional costs of spells alike.
///
/// <para>Paying is synchronous and has no agent, so the choice is made first:
/// the cast or activation flow asks through the shared prompt
/// (<c>SacrificeChoice.ChooseForCostAsync</c>) and stamps the pick with
/// <see cref="ChoosePermanents"/>; paying then sacrifices it. Every permanent
/// of the kind the player controls is eligible, whoever owns it
/// (<c>SacrificeChoice.Controlled</c>); "another" excludes the source.</para>
///
/// <para>The prompt reads the cost's text from <see cref="ICost.Description"/>
/// or <see cref="IAdditionalCost.Description"/>.</para>
///
/// <para>A guard (<c>SacrificeChoiceCostGuardTests</c>) fails when a cost
/// type that sacrifices a chosen permanent does not implement this.</para>
/// </summary>
public interface ISacrificeChoiceCost : IRemovesPermanentCost
{
    /// <summary>How many permanents the cost sacrifices.</summary>
    int SacrificeCount => 1;

    /// <summary>The permanents the player may choose, against the current
    /// battlefield.</summary>
    IReadOnlyList<Permanent> EligiblePermanents(Player player);

    /// <summary>Record the player's choice so paying sacrifices exactly these.
    /// An empty list clears the choice.</summary>
    void ChoosePermanents(IReadOnlyList<Permanent> chosen);
}
