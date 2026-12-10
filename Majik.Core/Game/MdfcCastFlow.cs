using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// CR 712.3 / 712.4 — real "cast either face" entry for Modal Double-Faced
/// Cards (deferral #3). When a player casts an MDFC from hand whose front
/// face carries a castable back-face descriptor
/// (<see cref="MdfcState.CanCastEitherFace"/>), this helper prompts the
/// controller to CHOOSE which face to play (CR 712.3) and routes accordingly:
///
/// <list type="bullet">
///   <item><b>Front face</b> — cast through the normal spell path with the
///     front face's printed cost / type / effect. The caller keeps casting
///     the original front card; <see cref="ResolveFaceAsync"/> returns null.</item>
///   <item><b>Back land face</b> (Soporific Springs) — played as a LAND with
///     no stack (CR 305). The back-face land instance is materialized,
///     enters the battlefield (its ETB replacements — e.g. "pay 3 life or
///     enter tapped" — fire), and the land-for-turn is consumed.</item>
///   <item><b>Back spell face</b> — cast onto the stack with the back face's
///     own cost / type / effect. The back-face spell instance is materialized
///     and the caller casts it via the normal flow.</item>
/// </list>
///
/// No transform machinery is involved — MDFC faces do not transform
/// (CR 712.4). The chosen face is the only object that exists; the unchosen
/// face simply isn't there. When the back face is chosen the materialized
/// back-face instance stands in for the card on the stack and the battlefield;
/// anywhere else, and when the attempt is reversed, it is the same
/// double-faced card again (CR 712.8a, 732.1; <see cref="CastCheckpoint"/>).
/// </summary>
public static class MdfcCastFlow
{
    /// <summary>
    /// CR 712.3 — prompt the caster to choose which face of an MDFC to cast.
    /// Returns:
    /// <list type="bullet">
    ///   <item><c>null</c> — cast the FRONT face (the card the caller already
    ///     holds). Returned when the card is not an MDFC with a castable back
    ///     face, or when the caster picks the front face.</item>
    ///   <item>a non-null <see cref="MdfcFace"/> — the BACK face the caster
    ///     chose to play (land or spell).</item>
    /// </list>
    /// The choice flows through the single declarative
    /// <see cref="IPlayerAgent.ChooseAsync"/> sink (CR 712.3 — a face choice,
    /// not a target / mode). Candidates are the two <see cref="MdfcFace"/>-like
    /// descriptors wrapped as <see cref="MdfcFaceChoice"/> tokens so the
    /// prompt carries both face names + costs.
    /// </summary>
    public static async Task<MdfcFace?> ResolveFaceAsync(
        ICard card,
        Player caster,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(ctx);

        var state = (card as Card)?.MdfcState;
        if (state is not { CanCastEitherFace: true } || state.CastableBackFace is not { } back)
        {
            // Not an MDFC with a castable back face — cast the front normally.
            return null;
        }

        // CR 608.2 — a front-face instant or sorcery the cast dispatcher has
        // no definition for would do nothing if cast; only the back face can
        // be chosen (SpellSupport, issue 3617).
        if (SpellSupport.FrontFaceIsUnsupported(card, caster, ctx.SpellDefinitions))
        {
            return back;
        }

        var frontChoice = new MdfcFaceChoice(state.FrontFaceName, card.ManaCost ?? "", IsBack: false);
        var backChoice = new MdfcFaceChoice(back.Name, back.ManaCost, IsBack: true);

        var request = new ChoiceRequest(
            ChoiceKind.PickOne,
            $"Choose which face of {state.FrontFaceName} // {state.BackFaceName} to cast (CR 712.3)",
            Min: 1,
            Max: 1,
            Candidates: new object[] { frontChoice, backChoice },
            Intent: BotIntent.None,
            Optional: false);

        var picked = await Majik.Core.Decisions.AgentDecisions.Of(agent)
            .Ask(Majik.Core.Decisions.DeclarativeChoice.Of(caster, ctx, request), ct);
        return ((MdfcFaceChoice)picked[0]).IsBack ? back : null;
    }

    /// <summary>
    /// CR 305 / 712.3 — play the BACK LAND face of an MDFC for
    /// <paramref name="game"/>'s own player. The play is judged as every land
    /// play is (<see cref="LandPlay.WhyNot"/>); refused, the front card stays
    /// where it is and the result is false. Otherwise a back-face land built by
    /// <see cref="MdfcFace.BuildCard"/> takes the front card's place and is
    /// played as an ordinary land is: an entry replacement on it ("As this land
    /// enters, you may pay 3 life. If you don't, it enters tapped.",
    /// CR 614.1c) asks the player's agent off <paramref name="resolution"/>.
    /// #4710 — the synchronous twin, which could not ask, is gone.
    /// </summary>
    public static async ValueTask<bool> PlayBackLandFaceAsync(
        ICard frontCard,
        MdfcFace backFace,
        GameContext game,
        ZoneService zones,
        ReplacementBus? replacements,
        LandDropTracker landDropTracker,
        ResolutionContext resolution,
        ContinuousEffectsService? effects = null)
    {
        ArgumentNullException.ThrowIfNull(frontCard);
        ArgumentNullException.ThrowIfNull(backFace);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(landDropTracker);
        ArgumentNullException.ThrowIfNull(resolution);
        if (!backFace.IsLand)
        {
            throw new InvalidOperationException(
                $"MDFC face '{backFace.Name}' is not a land face; use the spell-cast path.");
        }

        if (LandPlay.WhyNot(frontCard, game, backFace: true) is not null) return false;

        var player = game.Self;
        int firstReplacement = replacements?.Count ?? 0;
        var land = backFace.BuildCard(player, replacements);
        if (frontCard is Permanent front && land is Permanent back)
            CardData.LegacyPermanentFaces.BindLandPlay(front, back, player, replacements, firstReplacement);
        land.SetOwner(player);
        if (land is Permanent perm && effects != null)
        {
            perm.ActiveEffects = effects;
        }

        var checkpoint = CastCheckpoint.Of(frontCard);
        checkpoint.StandIn((Card)land);
        try
        {
            await LandPlay.CommitAsync(land, player, zones, landDropTracker, resolution).ConfigureAwait(false);
        }
        finally
        {
            checkpoint.Reverse();
        }
        return true;
    }
}

/// <summary>
/// CR 712.3 — a face-choice token surfaced through the declarative
/// <see cref="IPlayerAgent.ChooseAsync"/> prompt when casting an MDFC. Carries
/// the face name + printed cost so a UI / bot policy can present both faces;
/// <see cref="IsBack"/> distinguishes the back face from the front.
/// </summary>
public sealed record MdfcFaceChoice(string FaceName, string ManaCost, bool IsBack)
{
    public override string ToString() =>
        string.IsNullOrEmpty(ManaCost) ? FaceName : $"{FaceName} {ManaCost}";
}
