using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

internal interface IFaceReplacement : IReplacementSource
{
    int FaceOrdinal { get; }
}

/// <summary>CR 712.8d–f, 614.12 and 712.20. A replacement is eligible only on its printed face.</summary>
internal sealed class FaceReplacement<TIntent>(
    Card card, int faceOrdinal, IReplacementEffect<TIntent> effect, bool copiedFlip = false, IAbility? requirement = null) : IReplacementEffect<TIntent>, IFaceReplacement
    where TIntent : class
{
    public int FaceOrdinal { get; } = faceOrdinal;
    public ICard Source => card;
    public string? SourceName => card.Name;

    public bool Applies(TIntent intent, IReadOnlyList<object> history) =>
        card is not Permanent { IsFaceDown: true } && (requirement is null || card.HasAttachedAbility(requirement))
        && FaceOrdinal == (intent switch
        {
            _ when copiedFlip => card is Permanent { IsFlipped: true } ? 1 : 0,
            ZoneMoveIntent move when ReferenceEquals(move.Card, card) && move.ToZone == ZoneType.Battlefield
                && move.FromZone != ZoneType.Battlefield => move.EnteringFaceOrdinal,
            FaceTurnIntent turn when ReferenceEquals(turn.Permanent, card) => turn.ToBackFace ? 1 : 0,
            _ => card.UpFaceOrdinal,
        }) && effect.Applies(intent, history);

    public bool OneShot => effect.OneShot;
    public ReplacementStep Step => effect.Step;
    public ICard? EntryAbilitySource => effect.EntryAbilitySource;
    public object? Tag => effect.Tag;
    public bool RequiresChoice => effect.RequiresChoice;
    public bool AsksOnEveryPath => effect.AsksOnEveryPath;
    public bool MayApplyMoreThanOnce => effect.MayApplyMoreThanOnce;
    public bool IsProhibition => effect.IsProhibition;
    public string? Instead(TIntent intent) => effect.Instead(intent);
    public TIntent? Replace(TIntent intent, IReadOnlyList<object> history) => effect.Replace(intent, history);
    public TIntent? Preview(TIntent intent, IReadOnlyList<object> history) => effect.Preview(intent, history);
    public TIntent? IfNotAsked(TIntent intent, IReadOnlyList<object> history) => effect.IfNotAsked(intent, history);
    public ValueTask<TIntent?> ReplaceAsync(TIntent intent, IReadOnlyList<object> history, ResolutionContext context) =>
        effect.ReplaceAsync(intent, history, context);
}
