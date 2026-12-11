using Majik.Core.Abilities;

namespace Majik.Core.Definitions;

/// <summary>CR 113.6c, 601.3. You may cast this card from your graveyard.</summary>
public sealed record GraveyardCastPermissionDef : FrameDef
{
    internal const string Wording = "You may cast this card from your graveyard.";
    internal override void Materialize(FrameBuildContext context) => context.Add(new GraveyardCastPermission());

    internal sealed class GraveyardCastPermission : IAbility;
}
