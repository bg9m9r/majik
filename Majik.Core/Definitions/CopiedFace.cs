using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Layers;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 707.2 — the abilities of a definition card, given to a permanent that is a copy of it by a
/// copy effect (a permanent that enters as a copy, one that becomes one): each frame of the copied
/// face is materialized onto the copy through <see cref="FrameDef.Materialize"/>, the same call that
/// builds the card itself (<see cref="DefinitionBuild.MaterializeFace"/>), so a frame has no copy
/// code of its own. What it makes lasts as long as the copy effect does: an ability is granted
/// with the copy (<see cref="AbilityEffects.Copied"/>) and a replacement is registered for it and
/// taken off the bus as the copy ends (<see cref="RuleEffects.WhileCopying"/>). A token that is a
/// copy takes the other way to the same function: it is built (<see cref="DefinitionBuild.Build"/>).
/// </summary>
internal static class CopiedFace
{
    /// <summary>The definition of the card named <paramref name="origin"/>, null when it is no definition card.</summary>
    internal static CardDefinition? DefinitionOf(string? origin) =>
        string.IsNullOrEmpty(origin) ? null : NamedCardFactory.DefinitionOf(origin);

    /// <summary>
    /// Give <paramref name="target"/> the frames of the face of <paramref name="definition"/>, bound to it.
    /// </summary>
    internal static void Give(
        Permanent target, CardDefinition definition, ContinuousEffectsService effects,
        bool expiresAtEndOfTurn, ObjectTracking tracking)
    {
        var controller = target.Controller ?? target.Owner
            ?? throw new InvalidOperationException("Copy target has no controller/owner to give abilities to.");
        var services = controller.Game?.Services ?? GameBuilder.BuildDetached().Services;
        var host = new CopyHost(target, effects, services.Replacements, expiresAtEndOfTurn, tracking);
        DefinitionBuild.MaterializeFace(
            definition, definition.Faces[0],
            new FrameBuildContext(target, new CardBuildContext(controller, null, services), host),
            controller, markers: false);
    }

    private sealed class CopyHost(
        Permanent target, ContinuousEffectsService effects, ReplacementBus bus, bool expiresAtEndOfTurn, ObjectTracking tracking)
        : IFrameHost
    {
        public void Add(IAbility ability) =>
            // CR 707.2 — an ability of the copy, which lives as long as the copy does.
            effects.Register(AbilityEffects.Copied(
                target, GrantedAbility.Of(ability, "a copied ability"), expiresAtEndOfTurn, tracking));

        public void Replace(IReplacementEffect<ZoneMoveIntent> replacement)
        {
            bus.Register(replacement);
            effects.Register(RuleEffects.WhileCopying(target, expiresAtEndOfTurn, tracking, () => bus.Unregister(replacement)));
        }
    }
}
