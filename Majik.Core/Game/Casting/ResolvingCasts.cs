using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Game.Offering;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 608.2g / 601.2b — how a cast an effect makes while it resolves is
/// announced: the ways the offer lists for the card
/// (<see cref="CastOptions.WhileResolving"/>), less those the dry run of the
/// stages refuses and, under a mana value limit, those whose spell is not below
/// it. The caster picks one. Nothing here casts: the dispatcher does, as for
/// any cast.
/// </summary>
internal static class ResolvingCasts
{
    private const string Decline = "Don't cast it";

    /// <summary>The ways <paramref name="caster"/> could complete now.</summary>
    /// <param name="whyNot">With none, why the first is refused.</param>
    public static IReadOnlyList<CastOption> Ways(
        ICard card, Player caster, EffectCast effect, GameContext ctx, ContinuousEffectsService? layers,
        out string? whyNot)
    {
        var free = effect.WithoutPayingManaCost
            ? new CastFromExileAlternativeCost(
                effect.Suspend ? $"Cast {card.Name} from suspend" : "Cast without paying its mana cost",
                ManaCost.Zero, effect.Suspend)
            : null;
        var dry = new OfferDryRun(ctx, layers, caster);
        var ways = new List<CastOption>();
        string? refused = null;
        var listed = effect.Transformed
            ? CastOptions.Transformed(card)
            : CastOptions.WhileResolving(card, caster, ctx, free);
        foreach (var way in listed)
        {
            var why = WhyTooBig(way, caster, effect)
                ?? dry.WhyNotCast(card, way.Alternative, way.Additional, way.BackFace == true, effect);
            if (why is null) ways.Add(way);
            else refused ??= why;
        }
        whyNot = ways.Count > 0 ? null : refused ?? $"Cannot cast {card.Name}: there is no way to cast it.";
        return ways;
    }

    /// <summary>
    /// The way the caster takes, or null for none. The only way is not asked
    /// about when it is the card as the effect offers it. A choice of ways that
    /// all pay something else instead (a pitched card) may be declined: the
    /// player has agreed to cast the card, not to pay that.
    /// </summary>
    public static async Task<CastOption?> ChooseAsync(
        IReadOnlyList<CastOption> ways, Player caster, GameContext ctx, IPlayerAgent agent, CancellationToken ct)
    {
        var plain = ways.Any(w => w.Alternative is null or CastFromExileAlternativeCost or IFaceCastCost);
        if (plain && ways.Count == 1) return ways[0];
        var labels = ways.Select(w => w.Label).ToList();
        if (!plain) labels.Add(Decline);
        var chosen = await AgentDecisions.Of(agent).Ask(
            new ChooseOption(caster, new DecisionContext(DecisionReason.CastWay) { View = ctx }, labels),
            ct).ConfigureAwait(false);
        var index = chosen.Count > 0 ? chosen[0] : ways.Count;
        return index < ways.Count ? ways[index] : null;
    }

    // CR 702.85a — "if the resulting spell's mana value is less than": a face
    // may cost more than the card it was found as. X is 0 (CR 107.3b).
    private static string? WhyTooBig(CastOption way, Player caster, EffectCast effect)
    {
        if (effect.ManaValueBelow is not { } limit || way.Card is not Card card) return null;
        var face = way.BackFace == true
            ? CastFaces.BackFace(card, caster)
            : CastFaces.For(card, way.Alternative);
        using var asCast = face is null ? null : card.ReadAsFace(face);
        return Rules.SpellManaValue.With(card, 0) < limit
            ? null
            : $"Cannot cast {card.Name} that way: its mana value is not less than {limit} (CR 702.85a).";
    }
}
