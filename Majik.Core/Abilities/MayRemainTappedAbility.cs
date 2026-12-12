using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>CR 502.3: its controller may leave this permanent tapped during their untap step.</summary>
public sealed class MayRemainTappedAbility(Permanent source) : IStaticAbility
{
    public object Source => source;
    public Player Controller => source.Controller ?? source.Owner!;
    public string Description => "You may choose not to untap this permanent during your untap step.";
    public bool IsActive() => source.Zone == ZoneType.Battlefield;
    public void ApplyEffect() { } // The untap step applies the permission.

    internal static bool AppliesTo(Permanent permanent)
    {
        var abilities = permanent.EffectiveAbilities;
        for (var i = 0; i < abilities.Count; i++)
            if (abilities[i] is MayRemainTappedAbility) return true;
        return false;
    }
}
