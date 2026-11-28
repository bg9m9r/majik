using Majik.Core.Players.Agents;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Sacrifice a [basic-land-subtype]" additional cost. Used by Lava Dart's
/// Flashback ("Sacrifice a Mountain"), Mox Diamond, Daze etc. when the
/// non-mana cost is sacrificing a specific basic-land type.
///
/// CR 701.16 (sacrifice) + CR 305.6 (basic land subtypes are Plains,
/// Island, Swamp, Mountain, Forest, Wastes).
///
/// Caller must pre-pick the land to sacrifice — auto-pick is intentionally
/// avoided so multi-land boards keep agent control over which Mountain
/// dies (e.g. shock lands vs basic Mountains).
/// </summary>
public sealed class SacrificeBasicLandCost : IAdditionalCost, IChooseAdditionalCostPayment
{
    /// <summary>The chosen land to sacrifice.</summary>
    public ICard Target { get; private set; }

    /// <summary>The required basic-land subtype.</summary>
    public CardSubtype RequiredSubtype { get; }

    private readonly IEventBus? _eventBus;

    /// <param name="eventBus">Optional event bus — publishes a
    /// <see cref="PermanentSacrificedEvent"/> (CR 701.16a) on payment so
    /// aristocrat payoffs fire. Null preserves the legacy posture.</param>
    public SacrificeBasicLandCost(ICard target, CardSubtype requiredSubtype, IEventBus? eventBus = null)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        RequiredSubtype = requiredSubtype;
        _eventBus = eventBus;
    }

    public string Description => $"sacrifice a {RequiredSubtype}";

    public bool CanPay(Player caster) =>
        ReferenceEquals(Target.Controller, caster)
        && Target.Zone == ZoneType.Battlefield
        && Target.HasType(CardType.Land)
        && Target.HasSubtype(RequiredSubtype);

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        SacrificeCostHelper.Sacrifice(caster, Target, _eventBus);
        return true;
    }

    /// <summary>
    /// CR 601.2h — the player chooses which land to sacrifice as they pay.
    /// No prompt when only one land qualifies (it is <see cref="Target"/>).
    /// </summary>
    public ChoiceRequest? BuildChoiceRequest(Player caster)
    {
        if (caster == null) return null;
        var eligible = caster.Zones.Battlefield.GetCards()
            .Where(c => ReferenceEquals(c.Controller, caster)
                        && c.HasType(CardType.Land)
                        && c.HasSubtype(RequiredSubtype))
            .ToList();
        if (eligible.Count <= 1) return null;
        return new ChoiceRequest(
            Kind: ChoiceKind.PickOne,
            Description: $"Choose a {RequiredSubtype} to sacrifice",
            Min: 1,
            Max: 1,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: BotIntent.None,
            Optional: false);
    }

    /// <summary>Sacrifice the chosen land instead of the default one.</summary>
    public void ApplyChoice(IReadOnlyList<object> chosen)
    {
        if (chosen?.OfType<ICard>().FirstOrDefault() is { } land
            && land.HasType(CardType.Land)
            && land.HasSubtype(RequiredSubtype))
        {
            Target = land;
        }
    }
}
