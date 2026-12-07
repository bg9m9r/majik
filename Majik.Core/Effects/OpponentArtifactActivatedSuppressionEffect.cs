using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// Karn, the Great Creator: "Activated abilities of artifacts your opponents
/// control can't be activated." Mana abilities included (CR 605.1a, 602.5);
/// "your opponents" is the controller of Karn now (CR 108.4). A use of
/// <see cref="StaticActivationRestriction"/>.
/// </summary>
public sealed class OpponentArtifactActivatedSuppressionEffect : StaticActivationRestriction
{
    public OpponentArtifactActivatedSuppressionEffect(Permanent? source, Player controller, IEventBus? eventBus)
        : base(source, eventBus, IsOpponentsArtifact, includeManaAbilities: true)
    {
        ArgumentNullException.ThrowIfNull(controller);
    }

    /// <summary>Register while <paramref name="source"/> is on the battlefield; returns the undo.</summary>
    public static Action Register(Permanent source) => Register(source, IsOpponentsArtifact, includeManaAbilities: true);
}
