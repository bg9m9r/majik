using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1b — gain control of a permanent with no stated duration (Mind
/// Control, Archmage's Charm): it lasts for as long as the permanent stays on
/// the battlefield (CR 611.2a).
/// </summary>
public sealed class ControlChangeEffect : ControlEffect
{
    public ControlChangeEffect(Permanent target, Player newController)
        : base(target, newController)
    {
    }
}
