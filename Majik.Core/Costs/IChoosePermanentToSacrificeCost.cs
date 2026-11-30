using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 700.6 / 701.16 — an activated-ability COST that requires the controller
/// to sacrifice a PERMANENT (of an arbitrary type/subtype filter) THEY choose,
/// e.g. "Sacrifice a Desert" (Ramunap Ruins / Scavenger Grounds) or "Sacrifice
/// a token". It is the single-permanent
/// form of <see cref="ISacrificeChoiceCost"/>, for "Sacrifice a/another
/// creature" and typed sacrifices (a land subtype, a token, an artifact) alike.
///
/// <para>Because <see cref="ICost.Pay"/> is synchronous and has no agent, the
/// chosen permanent must be supplied by the activation dispatch BEFORE the cost
/// is paid: <c>SacrificeCostPrompt.ChooseSacrificesAsync</c> enumerates
/// <see cref="EligiblePermanents"/>, prompts the controller to pick one (the
/// same <c>ChooseAsync</c> PickOne prompt the portal already renders as a
/// <c>ChoiceCommand</c> — no new wire contract), and assigns it via
/// <see cref="ChoosePermanent"/>. <see cref="ICost.Pay"/> then sacrifices the
/// chosen permanent.</para>
///
/// <para>Without this hook the cost auto-picked the first eligible permanent
/// with no prompt — the live-play bug this interface fixes for typed non-self
/// (non-creature) sacrifice costs.</para>
/// </summary>
public interface IChoosePermanentToSacrificeCost : ICost, ISacrificeChoiceCost
{
    /// <summary>Record the controller's chosen permanent so <see cref="ICost.Pay"/>
    /// sacrifices it. Null clears the choice.</summary>
    void ChoosePermanent(Permanent? permanent);

    void ISacrificeChoiceCost.ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        ChoosePermanent(chosen.Count > 0 ? chosen[0] : null);
}
