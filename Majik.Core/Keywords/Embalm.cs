using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.128 (embalm) and 702.129 (eternalize), one mechanism for every
/// card that prints either (<see cref="ZoneKeywords"/> adds it from the
/// keyword line).
/// <para>"Embalm [cost]" means "[Cost], Exile this card from your graveyard:
/// Create a token that's a copy of this card, except it's white, it has no
/// mana cost, and it's a Zombie in addition to its other types. Activate
/// only as a sorcery" (CR 702.128a). "Eternalize [cost]" is the same with a
/// black 4/4 token (CR 702.129a). Each works only while the card is in a
/// graveyard (CR 113.6) and is offered there with the priority actions
/// (<see cref="ActivationZone"/>).</para>
/// <list type="bullet">
/// <item>The token copies the card as printed (CR 707.2): it is built from
/// the card data like the card itself, so it has every ability the card has.
/// The exceptions are copiable values of the token (CR 707.9b).</item>
/// <item>The card is exiled as a cost, so the ability resolves whatever
/// happens to the card afterwards (CR 702.128b).</item>
/// </list>
/// </summary>
public static class Embalm
{
    /// <summary>The printed name of embalm.</summary>
    public const string Keyword = "Embalm";

    /// <summary>The printed name of eternalize.</summary>
    public const string EternalizeKeyword = "Eternalize";

    /// <summary>The embalm ability of <paramref name="card"/>, or its
    /// eternalize ability (<paramref name="eternalize"/>), for
    /// <paramref name="costs"/> and exiling the card from the graveyard.
    /// <paramref name="label"/> is the keyword as printed.</summary>
    public static ActivatedAbility Build(
        Permanent card, Player owner, IReadOnlyList<ICost> costs, string label, bool eternalize = false)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(costs);

        var creates = eternalize
            ? new Effect($"{label}: create a black 4/4 Zombie token copy of this card", static ctx => Create(ctx, eternalize: true))
            : new Effect($"{label}: create a white Zombie token copy of this card", static ctx => Create(ctx, eternalize: false));
        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: [.. costs, new ExileSelfFromGraveyardCost(card)],
            effects: [creates],
            // CR 702.128a, 702.129a — "Activate only as a sorcery."
            sorcerySpeed: true,
            rebindSafe: true)
        {
            Label = label,
            KeywordName = eternalize ? EternalizeKeyword : Keyword,
            ActivatedFrom = ZoneType.Graveyard,
        };
    }

    private static async ValueTask Create(ResolutionContext ctx, bool eternalize)
    {
        if (ctx.Source is not { } card || ctx.Controller is not { } controller) return;
        var player = ResolvingGame.PlayerFor(ctx, controller);
        var zones = ResolvingGame.Zones(ctx, ZoneServiceRegistry.Get(player));
        // Rules 702.128a, 702.129a, 707.9b: these exceptions are themselves copiable.
        await TokenFactory.CreateCopiesAsync(card, player, ctx, zones: zones, sourceObject: ctx.SourceObject, except: new CopyExceptions(
            PowerToughness: eternalize ? (4, 4) : null, AddSubtypes: [CardSubtype.Zombie],
            Colors: [eternalize ? ManaColor.Black : ManaColor.White], ManaCost: "")).ConfigureAwait(false);
    }
}
