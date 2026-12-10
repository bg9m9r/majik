using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.142 — Boast. The printed form is <c>Boast — [cost]: [effect]</c>, and
/// it means "[cost]: [effect]. Activate only if this creature attacked this turn
/// and only once each turn" (CR 702.142a). Both halves are read off the creature
/// itself, so a new object has neither attacked nor boasted (CR 400.7):
/// <list type="bullet">
///   <item>"attacked this turn" is the declaration the combat records on it;</item>
///   <item>"only once each turn" is <see cref="ActivatedAbility.OnceEachTurn"/>,
///   which Birgi, God of Storytelling raises to twice.</item>
/// </list>
/// </summary>
public static class BoastAbility
{
    /// <summary>
    /// The boast ability of <paramref name="source"/>, which the caller mounts
    /// with <see cref="Permanent.AddAbility(IAbility)"/>; the "Boast" keyword
    /// marker is added here.
    /// </summary>
    public static ActivatedAbility Build(Permanent source, string cost, IReadOnlyList<IEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrEmpty(cost))
            throw new ArgumentException("Boast cost must be non-empty.", nameof(cost));
        ArgumentNullException.ThrowIfNull(effects);

        var controller = source.Controller
            ?? source.Owner
            ?? throw new InvalidOperationException(
                "Boast source must have a controller or owner.");

        source.AddAbility(new KeywordAbility("Boast", source, controller));

        return new ActivatedAbility(
            source: source,
            controller: controller,
            costs: new ICost[] { new ManaCostCost(cost) },
            effects: effects,
            canActivateCheckCtx: game => source.AttackedOnTurn(game.TurnNumber))
        {
            OnceEachTurn = true,
            TimesEachTurn = TimesEachTurn,
        };
    }

    /// <summary>
    /// Keyword marker on a permanent that lets the creatures its controller
    /// controls boast twice (Birgi, God of Storytelling).
    /// </summary>
    public const string BoastTwiceMarker = "Boast Twice";

    private static int TimesEachTurn(Card boaster)
    {
        var controller = (boaster as Permanent)?.Controller ?? boaster.Owner;
        // "during each of your turns": on another player's turn it stays once.
        var active = controller?.Game?.Services.Effects.ActivePlayer;
        return controller is not null && (active is null || ReferenceEquals(active, controller))
            && controller.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Any(p => ReferenceEquals(p.Controller, controller)
                      && p.Abilities.OfType<KeywordAbility>().Any(k => k.Keyword == BoastTwiceMarker))
            ? 2
            : 1;
    }
}
