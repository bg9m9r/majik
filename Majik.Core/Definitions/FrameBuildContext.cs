using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Definitions;

/// <summary>Where the runtime objects a frame makes go (<see cref="FrameDef.Materialize"/>): onto
/// the card being built, or, for a copy effect (CR 707.2), onto the permanent that is the copy,
/// for as long as the copy lasts. A frame never knows which; it asks the context.</summary>
internal interface IFrameHost
{
    /// <summary>An ability of the card or of the copy.</summary>
    void Add(IAbility ability);

    /// <summary>A replacement effect of the card or of the copy (CR 614.12: as it enters).</summary>
    void Replace(IReplacementEffect<ZoneMoveIntent> replacement);
}

/// <summary>What a frame is materialized onto: the card being built, or the permanent that is a
/// copy of one, and the build context (the owner, and the game's services when a game builds it).</summary>
public sealed class FrameBuildContext
{
    private readonly IFrameHost? _host;
    private readonly int? _face;

    internal FrameBuildContext(ICard card, CardBuildContext build, IFrameHost? host = null, int? face = null)
    {
        Card = card;
        Build = build;
        _host = host;
        _face = face;
    }

    /// <summary>The card being built, or the permanent that is the copy.</summary>
    public ICard Card { get; }

    public CardBuildContext Build { get; }

    public Player Owner => Build.Owner;

    /// <summary>Put an ability on the card, or on the copy for as long as it lasts.</summary>
    internal void Add(IAbility ability)
    {
        if (_host is not null) _host.Add(ability);
        else if (_face is 0 && Card is Card front) front.AddFrontFaceAbility(ability);
        else if (_face is 1 && Card is Card back) back.AddBackFaceAbility(ability);
        else Card.AddAbility(ability);
    }

    /// <summary>Register a replacement effect for the card, or for the copy for as long as it lasts.</summary>
    internal void Replace(IReplacementEffect<ZoneMoveIntent> replacement)
    {
        if (_host is null) Build.Services.Replacements.Register(replacement);
        else _host.Replace(replacement);
    }
}
