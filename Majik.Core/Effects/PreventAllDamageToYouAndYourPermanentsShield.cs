using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 615 — "Prevent all damage that would be dealt to you and permanents
/// you control this turn." Cancels every <see cref="DamageIntent"/> whose
/// target is the beneficiary player OR a permanent that player controls,
/// for the remainder of the turn. Backs the Endure / Safe Passage
/// (creatures-you-control variant) family.
///
/// Auto-drops at cleanup via <see cref="IEndOfTurnExpirable"/>.
/// </summary>
public sealed class PreventAllDamageToYouAndYourPermanentsShield
    : IDamagePrevention, IEndOfTurnExpirable
{
    private readonly Player _beneficiary;
    private readonly bool _creaturesOnly;

    public PreventAllDamageToYouAndYourPermanentsShield(Player beneficiary, bool creaturesOnly = false)
    {
        _beneficiary = beneficiary ?? throw new ArgumentNullException(nameof(beneficiary));
        _creaturesOnly = creaturesOnly;
    }

    public bool OneShot => false;
    public object? Tag => this;
    public bool ExpiresAtEndOfTurn => true;

    public bool Applies(DamageIntent intent, IReadOnlyList<object> history)
    {
        if (intent.Amount <= 0) return false;
        if (ReferenceEquals(intent.TargetPlayer, _beneficiary)) return true;
        var permanent = _creaturesOnly ? intent.TargetCreature : intent.TargetPermanent;
        return permanent is not null && ReferenceEquals(permanent.Controller, _beneficiary);
    }

    // CR 615.1 — prevention cancels the damage entirely.
    public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) => null;
}
