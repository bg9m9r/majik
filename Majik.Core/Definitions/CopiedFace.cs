using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 707.2 — the abilities of a definition card, given to a permanent that is a copy of it by a
/// copy effect (a permanent that enters as a copy, one that becomes one): each frame of the copied
/// face is materialized onto the copy through <see cref="FrameDef.Materialize"/>, the same call that
/// builds the card itself (<see cref="DefinitionBuild.MaterializeFace"/>), so a frame has no copy
/// code of its own. The materialized objects belong to that copy effect's <see cref="CopyGifts"/>
/// and follow its place in layer 1 (Rule 613.2a). A token that is a
/// copy takes the other way to the same function: it is built (<see cref="DefinitionBuild.Build"/>).
/// </summary>
internal static class CopiedFace
{
    /// <summary>
    /// Give <paramref name="target"/> the frames of the face of <paramref name="selection"/>, bound to it.
    /// </summary>
    internal static void Give(
        Permanent target, SelectedFaces selection, CopyGifts gifts)
    {
        var controller = target.Controller ?? target.Owner
            ?? throw new InvalidOperationException("Copy target has no controller/owner to give abilities to.");
        var services = controller.Game?.Services ?? GameBuilder.BuildDetached().Services;
        var build = new CardBuildContext(controller, null, services);
        foreach (var ordinal in selection.Ordinals)
        {
            var host = new CopyHost(target, gifts, services.Replacements, selection.IsFlip ? ordinal : null);
            var context = new FrameBuildContext(target, build, ordinal, host);
            DefinitionBuild.MaterializeFace(selection.Definition, selection.Definition.Faces[ordinal],
                context, controller, markers: false);
        }
    }

    private sealed class CopyHost(Permanent target, CopyGifts gifts, ReplacementBus bus, int? flipFace) : IFrameHost
    {
        public void Add(IAbility ability)
        {
            if (ability is ActivatedAbility activated) activated.CopiedFlipFace = flipFace;
            if (ability is TriggeredAbility triggered) triggered.CopiedFlipFace = flipFace;
            if (ability is ConditionalSelfGrant grant) grant.CopiedFlipFace = flipFace;
            gifts.Add(ability);
        }

        public void Replace<TIntent>(IReplacementEffect<TIntent> replacement, IAbility? requirement) where TIntent : class
        {
            if (flipFace is { } ordinal) replacement = new FaceReplacement<TIntent>(target, ordinal, replacement, copiedFlip: true, requirement: requirement);
            else if (requirement is not null) replacement = new FaceReplacement<TIntent>(target, target.UpFaceOrdinal, replacement, requirement: requirement);
            gifts.RecordReplacement(replacement);
            gifts.Add(() => bus.Register(replacement), () => bus.Unregister(replacement));
        }

        public void WhileOnBattlefield(Func<Action> register) =>
            gifts.OwnBattlefieldEntry(new Cards.BattlefieldRegistrations.Entry(register, restrictsCasting: false,
                faceOrdinal: flipFace)
            {
                CopiedFlipSource = flipFace.HasValue ? target : null,
            });
    }
}
