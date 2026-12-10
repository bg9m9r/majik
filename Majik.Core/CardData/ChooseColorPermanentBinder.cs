using Majik.Core.Cards;
using Majik.Core.Effects;

namespace Majik.Core.CardData;

/// <summary>
/// CR 614.12 — the NON-LAND analogue of <see cref="ChooseColorLandBinder"/>.
/// Runs in the routed factory-build overlay
/// (<see cref="DeckCardBuilder"/>'s <c>OverlayAdditiveBinders</c>) after a
/// choose-a-color factory (Coldsteel Heart, Utopia Sprawl) has declared its
/// <see cref="ColorChoice"/>, and registers an agent-prompting
/// <see cref="ChooseColorReplacement"/> on the game's
/// <see cref="ReplacementBus"/> so the controller picks a colour "as this
/// enters" (CR 614.12).
///
/// <para>
/// Lands use <see cref="ChooseColorLandBinder"/> from the binder chain instead
/// (lands are never routed through their factory — <see cref="FactoryRouting"/>).
/// </para>
/// </summary>
public static class ChooseColorPermanentBinder
{
    /// <summary>
    /// Register the ETB choose-color replacement when <paramref name="card"/>'s
    /// factory declared a <see cref="ColorChoice"/> for it. Returns <see langword="true"/> when a
    /// replacement was registered, <see langword="false"/> otherwise.
    /// </summary>
    public static bool Bind(ICard card, ReplacementBus replacements)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(replacements);

        if (ChooseColorLandBinder.Covers(card)) return false;
        var choice = ColorChoice.Of(card);
        if (choice is null || replacements.Registered<ZoneMoveIntent>().OfType<ChooseColorReplacement>().Any(r => r.IsFor(card))) return false;

        replacements.Register(new ChooseColorReplacement(card, choice));
        return true;
    }
}
