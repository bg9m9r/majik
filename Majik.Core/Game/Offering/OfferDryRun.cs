using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Game.Activating;
using Majik.Core.Game.Casting;
using Majik.Core.Game.Proposals;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Rules;

namespace Majik.Core.Game.Offering;

/// <summary>
/// CR 117.1 — what the player with priority could do now is what the dry run
/// of the stages completes. The offer has no legality of its own: a way to
/// act is put to the steps a real one runs, asking nobody and changing
/// nothing. One per priority window: the board's mana is read once.
/// </summary>
internal sealed class OfferDryRun
{
    private readonly GameContext _ctx;
    private readonly Player _self;
    private readonly PaymentContext _payer;

    public OfferDryRun(GameContext ctx, ContinuousEffectsService? layers)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _self = ctx.Self;
        _payer = new PaymentContext(_self, layers, _self.Bus);
        Mana = new ManaAvailability(_payer);
    }

    /// <summary>The mana the player could make now.</summary>
    public ManaAvailability Mana { get; }

    /// <summary>CR 307.1 / 117.1a — the player's own main phase, empty stack.</summary>
    public bool SorceryWindow => ActivationLegality.SorceryWindow(_ctx, _self);

    /// <summary>CR 305.1 / 305.2 — why the land can't be played now, or null.</summary>
    public string? WhyNotPlayLand(ICard land)
    {
        if (!SorceryWindow || !_ctx.LandPlayAvailable) return "No land can be played now (CR 305.2).";
        // #4156 — a modal double-faced card plays its land face; its spell
        // face is judged as a cast.
        return CardImplementation.IsLandPlayable(land, out var why) ? null : why;
    }

    /// <summary>CR 117.1b / 602.2 — why the ability can't be activated now, in
    /// the words the offer shows, or null: every activation stage run dry.</summary>
    public string? WhyNotActivate(IActivatedAbility ability) => WhyNot(Activatable.Of(ability));

    /// <inheritdoc cref="WhyNotActivate(IActivatedAbility)"/>
    public string? WhyNotActivate(LoyaltyAbility ability) => WhyNot(Activatable.Of(ability));

    private string? WhyNot(Activatable what) =>
        ProposalPipeline.DryRun(
            ActivationPipeline.Stages,
            new ActivationProposal { Activator = _self, What = what, Payer = _payer },
            new ActivationDryContext(_ctx, Mana));

    /// <summary>
    /// CR 601.2 — why this way of casting <paramref name="card"/> can't be
    /// completed now, or null. Suspend is a special action and the back land
    /// face of a modal double-faced card a land play; each is judged as what
    /// it is.
    /// </summary>
    /// <param name="backFace">The back face of a modal double-faced card (CR 712.3).</param>
    public string? WhyNotCast(
        ICard card, IAlternativeCost? alternative, IReadOnlyList<IAdditionalCost>? additional, bool backFace = false)
    {
        // #4156 — a face the engine does not implement is not offered.
        if (!CardImplementation.IsFacePlayable(card, backFace, out var notImplemented)) return notImplemented;

        MdfcFace? back = null;
        if (backFace)
        {
            back = (card as Card)?.MdfcState?.CastableBackFace;
            if (back is null) return $"{card.Name} has no back face to cast (CR 712.3).";
            if (back.IsLand)
            {
                return SorceryWindow && _ctx.LandPlayAvailable ? null : "No land can be played now (CR 305.2).";
            }
        }

        // CR 601.3e / 709.3a / 715.3b — judged on the characteristics of the
        // spell as it would be cast.
        var face = back is null ? CastFaces.For(card, alternative) : back.SpellFace(_self);
        using var asCast = face is null ? null : (card as Card)?.ReadAsFace(face);

        if (CastDefinitions.Of(card, _self, alternative, back, _ctx) is not { } definition)
        {
            return SpellSupport.NotSupportedMessage(card);
        }

        if (alternative is SuspendAlternativeCost suspend)
        {
            return SuspendFromHand.WhyNot(card, _self, suspend, _ctx, Mana);
        }

        return CastPipeline.DryRun(
            new CastProposal
            {
                Caster = _self,
                Card = card,
                Definition = definition,
                Alternative = alternative,
                Offered = additional ?? Array.Empty<IAdditionalCost>(),
                WithPriority = true,
            },
            new CastDryContext(_ctx, Mana, back is null ? null : face));
    }
}
