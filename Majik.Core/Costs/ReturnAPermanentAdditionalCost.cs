using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2f: "As an additional cost to cast this spell, return a permanent
/// you control to its owner's hand" (Fear of Isolation). The caster chooses
/// which; the cast is illegal when they control none (CR 601.2g). Candidates
/// are offered nonland and cheapest first, lands last.
/// </summary>
public sealed class ReturnAPermanentAdditionalCost : IChooseAdditionalCostPayment, IRemovesPermanentCost, IChooseCardsCost
{
    public Permanent? Target { get; set; }

    int IChooseCardsCost.CardCount => 1;
    BotIntent IChooseCardsCost.ChoiceIntent => BotIntent.None;
    IReadOnlyList<ICard> IChooseCardsCost.EligibleCards(Player player) => Candidates(player);
    IReadOnlyList<ICard>? IChooseCardsCost.ChosenCards => Target is null ? null : [Target];
    void IChooseCardsCost.ChooseCards(IReadOnlyList<ICard>? chosen) => ApplyChoice(chosen ?? []);

    public Permanent? Returned { get; private set; }

    public string Description => "return a permanent you control to its owner's hand";

    public bool CanPay(Player caster) => caster != null && Candidates(caster).Count > 0;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        var candidates = Candidates(caster);
        // CR 400.7 — a nominee counts only while it is still a permanent the caster controls.
        var pick = Target is { } nominee && candidates.Contains(nominee) ? nominee : candidates.FirstOrDefault();
        if (pick == null) return false;
        Majik.Core.Primitives.Fx.BounceToHand(pick, Majik.Core.Services.ZoneServiceRegistry.Get(caster));
        Returned = pick;
        return true;
    }

    public ChoiceRequest? BuildChoiceRequest(Player caster)
    {
        if (caster == null || Target != null) return null;
        var candidates = Candidates(caster);
        if (candidates.Count <= 1) return null;
        return new ChoiceRequest(
            Kind: ChoiceKind.PickOne,
            Description: $"Choose a permanent to return ({Description})",
            Min: 1,
            Max: 1,
            Candidates: candidates.Cast<object>().ToList(),
            Intent: BotIntent.None,
            Optional: false);
    }

    public void ApplyChoice(IReadOnlyList<object> chosen) =>
        Target = chosen?.OfType<Permanent>().FirstOrDefault();

    private static List<Permanent> Candidates(Player caster) =>
        Majik.Core.Primitives.SacrificeChoice.Controlled(caster)
            .OrderBy(p => CurrentTypes.HasType(p, CardType.Land))
            .ThenBy(p => ValueObjects.ManaCost.Parse(p.ManaCost ?? "").TotalValue)
            .ToList();
}
