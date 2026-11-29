using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Crashing Footfalls (Modern Horizons).
///
/// Sorcery with no mana cost. Oracle text:
///   "Suspend 4—{G}
///    Create two 4/4 green Rhino creature tokens with trample."
///
/// It has no cascade; it is usually cast by another spell's cascade.
/// Suspend is not wired yet (issue 3629).
///
/// ## Implemented
/// - Resolve effect: <see cref="BuildSpellDefinition"/> creates two 4/4
///   green Rhino Warrior creature tokens with Trample on the battlefield
///   under the caster's control (CR 111.6).
/// </summary>
[CardName("Crashing Footfalls")]
public static class CrashingFootfallsFactory
{
    public const string CardName = "Crashing Footfalls";

    /// <summary>
    /// CR 202.1a / 117.7c — Crashing Footfalls has NO printed mana cost
    /// (Scryfall <c>mana_cost == ""</c>, mana value 0). The empty string is
    /// the first-class no-mana-cost shape: a genuinely empty cost makes the
    /// card uncastable from hand for its mana cost — its only legal cast
    /// path is the printed alternative-cast mechanic (Suspend 4—{G} /
    /// cascade free cast), which resolves from Exile. The
    /// <see cref="ZoneType.Hand"/> cast restriction stamped in
    /// <see cref="Create(Player)"/> enforces this (CR 601.2a).
    /// </summary>
    public const string PrintedManaCost = "";

    public const int TokenCount = 2;
    public const int TokenPower = 4;
    public const int TokenToughness = 4;

    /// <summary>
    /// Construct Crashing Footfalls. CR 202.1a — no printed mana cost.
    /// </summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 601.2a / 117.7c — no printed mana cost means there is no mana
        // cost to pay, so Crashing Footfalls can't be cast from hand for its
        // mana cost. The alternative-cast free cast (Suspend / cascade)
        // resolves from Exile, which this restriction does not touch. Mirrors
        // LotusBloomFactory's first-class no-mana-cost shape.
        card.AddRestrictedCastZone(ZoneType.Hand);

        return card;
    }

    /// <summary>
    /// Build the <see cref="SpellDefinition"/> Crashing Footfalls uses when
    /// cast — no targets, no modes; on resolution, create two 4/4 green
    /// Rhino Warrior creature tokens with Trample under the caster's
    /// control.
    /// </summary>
    /// <param name="caster">The player casting Crashing Footfalls — token
    /// controller per CR 111.6.</param>
    /// <param name="zoneService">Optional zone service so token-ETB
    /// CardMovedEvent fires (Soul Warden etc.). Pass <c>null</c> for raw
    /// zone moves.</param>
    public static SpellDefinition BuildSpellDefinition(
        Player caster,
        ZoneService? zoneService = null)
    {
        ArgumentNullException.ThrowIfNull(caster);

        return SpellDefinition.Vanilla(_ => new IEffect[]
        {
            new Effect(
                $"Crashing Footfalls: create {TokenCount} {TokenPower}/{TokenToughness} green Rhino Warrior tokens with trample",
                () => CreateRhinoTokens(caster, zoneService)),
        });
    }

    /// <summary>
    /// Create the two 4/4 green Rhino Warrior creature tokens with Trample
    /// under <paramref name="controller"/>. CR 111 / CR 702.19 (Trample).
    /// </summary>
    public static IReadOnlyList<Creature> CreateRhinoTokens(
        Player controller,
        ZoneService? zoneService = null)
    {
        ArgumentNullException.ThrowIfNull(controller);

        var spec = new TokenFactory.TokenSpec(
            Name: "Rhino",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Rhino, CardSubtype.Warrior },
            Keywords: new[] { "Trample" },
            // CR 105 / CR 111.4 — printed "4/4 green Rhino Warrior".
            Colors: new[] { Majik.Core.ValueObjects.ManaColor.Green });

        // CR 614 — route through TokenCreationIntent so token doublers
        // (Doubling Season / Parallel Lives / Anointed Procession) can
        // rewrite the count. When zoneService carries no ReplacementBus
        // this falls back to a plain N-mint loop, matching the prior
        // direct-creation path.
        return TokenFactory.CreateOnBattlefield(
            spec, controller, TokenCount, zoneService, zoneService?.Replacements);
    }

}
