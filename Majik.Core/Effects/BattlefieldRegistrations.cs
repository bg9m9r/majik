using Majik.Core.Cards;
using Majik.Core.Game;

namespace Majik.Core.Effects;

/// <summary>
/// The registrations behind <see cref="CardData.CardBuildContext"/>'s overloads
/// that hand the card to the factory's function, so that function is
/// <c>static</c> (#4624: card code keeps no captured card). They are made here,
/// outside card code, because the binding of the card is the engine's.
/// </summary>
internal static class BattlefieldRegistrations
{
    public static Func<Action> Effect(Permanent card, ContinuousEffectsService effects, Func<Permanent, ContinuousEffect> build) =>
        () =>
        {
            var effect = build(card);
            effects.Register(effect);
            return () => effects.Unregister(effect);
        };

    public static Func<Action> Of(Permanent card, GameServices services, Func<Permanent, GameServices, Action> register) =>
        () => register(card, services);
}
