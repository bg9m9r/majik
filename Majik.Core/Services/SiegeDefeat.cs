using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Decisions;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>
/// CR 310.11b — the intrinsic ability of a Siege: "When the last defense counter is removed from
/// this permanent, exile it, then you may cast it transformed without paying its mana cost." It
/// comes with the subtype, so no card registers it: <see cref="TriggerManager"/> asks here when
/// counters are removed.
/// </summary>
internal static class SiegeDefeat
{
    /// <summary>The ability that triggers on <paramref name="removed"/>, or null. A Siege that has
    /// lost all its abilities has none (CR 613.1f).</summary>
    internal static TriggeredAbility? For(CountersRemovedEvent removed)
    {
        var siege = removed.Target;
        return removed.CounterType == CounterType.Defense && removed.Remaining == 0
            && siege.Zone == ZoneType.Battlefield && siege.Controller is { } controller
            && CurrentTypes.HasSubtype(siege, CardSubtype.Siege)
            && !siege.HasLostTheAbilitiesItsTypesGive
                ? Ability(siege, controller)
                : null;
    }

    internal static TriggeredAbility Ability(Permanent siege, Player controller) =>
        new(siege, controller, new SiegeDefeated(),
            effects: [new Effect($"{siege.Name}: defeated", rc => ResolveAsync(rc, siege))],
            activeZones: [ZoneType.Battlefield]);

    /// <summary>
    /// The copy of a defeat ability that is waiting or on the stack, for a copy of the game (the
    /// bot's simulation): built over the copy's Siege and player. Null for any other ability,
    /// which a copy of the game does not carry (#5533).
    /// </summary>
    internal static TriggeredAbility? CopyOf(
        object live, Func<ICard, ICard> copied, IReadOnlyDictionary<Player, Player> players)
    {
        if (live is not TriggeredAbility { Condition: SiegeDefeated, Source: Permanent siege } ability
            || copied(siege) is not Permanent copy || !players.TryGetValue(ability.Controller, out var controller))
            return null;
        var firing = Ability(copy, controller);
        firing.TakeFiringOf(ability, controller);
        return firing;
    }

    private static async ValueTask ResolveAsync(ResolutionContext rc, Permanent siege)
    {
        // CR 603.3a — "you" is whoever controlled the Siege when it was defeated.
        // CR 400.7 — one that left, even one that is back, is another object.
        if (rc.Controller is not { Game: { } game } player || !rc.SourceIsStillThatPermanent(siege)) return;
        await game.Services.Zones.MoveCardAsync(siege, ZoneType.Battlefield, ZoneType.Exile, rc).ConfigureAwait(false);

        // CR 400.7j — the object it became in exile, if that is where it went. A token is not a
        // card (CR 111.8), and only a transforming double-faced card has a face to cast it
        // transformed with (CR 712.11a).
        if (siege.Zone != ZoneType.Exile || siege.IsToken
            || siege.PrintedDefinition is not { Layout: Layout.Transform, Faces.Count: 2 } print) return;
        var exiled = siege.Ref;
        var transformed = EffectCast.TransformedWithoutPaying;
        if (player.HasLost
            || rc.Game is not { CastWhileResolving: { } cast, WhyNotCastWhileResolving: { } whyNot }
            || whyNot(player, siege, transformed) is not null
            || rc.DecisionsOf(player, rc.Agent) is not { } decisions) return;

        var back = print.Faces[1].Printed.Name;
        var wants = await decisions.Ask(
            new YesNo(player, new DecisionContext(DecisionReason.CastOffer,
                $"{print.Faces[0].Printed.Name} is defeated: cast {back} without paying its mana cost?")
            {
                View = rc.Game,
                SourceName = back,
            }),
            rc.Ct).ConfigureAwait(false);
        if (wants && !player.HasLost && siege.Zone == ZoneType.Exile && siege.Ref == exiled)
            await cast(player, siege, transformed, rc.Ct).ConfigureAwait(false);
    }
}

/// <summary>CR 310.11b. The condition of <see cref="SiegeDefeat"/>: the ability is built for the
/// removal that meets it.</summary>
internal sealed record SiegeDefeated : ITriggerCondition
{
    public Type EventType => typeof(CountersRemovedEvent);

    public bool Matches(GameEvent e, ITriggeredAbility ability) =>
        e is CountersRemovedEvent removed && ReferenceEquals(removed.Target, ability.Source);
}
