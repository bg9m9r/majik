using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// All Is Dust ({7}, Kindred Sorcery — Eldrazi): "Each player sacrifices all
/// permanents they control that are one or more colors."
///
/// <para><see cref="Definition"/> is the spell a game casts (#3617). A
/// permanent's colours are the ones it has as the spell resolves, after the
/// colour-changing layer (CR 105.2, 105.3, 613.1e), so devoid and colourless
/// permanents stay (CR 105.2c) and a permanent made a colour goes. Players
/// sacrifice in APNAP order (CR 101.4) the permanents they control as it
/// begins to resolve. A sacrifice is not destruction: indestructible does not
/// stop it (CR 701.21a, 702.12b).</para>
/// </summary>
[CardName("All Is Dust")]
public static class AllIsDustFactory
{
    public const string CardName = "All Is Dust";
    public const string PrintedManaCost = "{7}";

    /// <summary>The card, owned and controlled by <paramref name="owner"/>.</summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Sorcery(
            name: CardName,
            manaCost: PrintedManaCost,
            subtypes: new[] { CardSubtype.Eldrazi });
        card.AddCardType(CardType.Kindred);

        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>The spell's resolution (CR 608.2).</summary>
    public static SpellDefinition Definition(SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: chosen => new IEffect[]
            {
                new Effect(
                    $"{CardName}: each player sacrifices all permanents they control that are one or more colors",
                    async rc => await ResolveAsync(rc, ctx, chosen).ConfigureAwait(false)),
            })
        {
            // #4318 — nothing coloured is on the battlefield.
            WouldChangeSomething = probe => probe.Ctx.AllPlayers.Any(p => ColoredPermanents(p).Any()),
        };
    }

    private static async ValueTask ResolveAsync(ResolutionContext rc, SpellBindContext ctx, ChosenSpellParams chosen)
    {
        var players = rc.Game?.AllPlayers ?? EveryBattlefield.Players(ctx.Caster, chosen);
        var active = rc.Game?.ActivePlayer ?? ctx.Caster;

        // CR 608.2h — everyone's permanents are determined before any of them
        // leaves: one leaving can change another's colours.
        var sacrifices = ApnapOrdering.Players(players, active)
            .SelectMany(player => ColoredPermanents(player).Select(permanent => (player, permanent)))
            .ToList();

        var bus = ResolvingGame.EventBus(rc, ctx.EventBus);
        foreach (var (player, permanent) in sacrifices)
        {
            if (permanent.Zone != ZoneType.Battlefield) continue;
            if (bus is null) await Fx.SacrificeAsync(permanent, rc).ConfigureAwait(false);
            else await Fx.SacrificeAsync(permanent, rc).ConfigureAwait(false);
        }
    }

    // CR 701.21a — theirs to sacrifice: what they control, whoever owns it.
    private static IEnumerable<Permanent> ColoredPermanents(Player player) =>
        SacrificeChoice.Controlled(player).Where(permanent => permanent.GetEffectiveColors().Count > 0);
}
