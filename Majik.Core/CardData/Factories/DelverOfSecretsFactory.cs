using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>Delver of Secrets and Insectile Aberration, built from their printed faces.</summary>
[CardName("Delver of Secrets")]
public static class DelverOfSecretsFactory
{
    public const string FrontName = "Delver of Secrets";
    public const string BackName = "Insectile Aberration";
    public const string FrontCost = "{U}";

    public static Seq<Seq<AbilityDef>> FaceFrames { get; } = Seq.Of(
        Seq.Of<AbilityDef>(new ControllerStepDef(StateMachine.StepStateType.Upkeep,
            new EffectDef.RevealTopIf(Seq.Of(CardType.Instant, CardType.Sorcery), new EffectDef.TransformSelf()))),
        Seq.Of<AbilityDef>(new AbilityDef.Keyword("Flying")));

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var services = owner.Game?.Services ?? Game.GameBuilder.BuildDetached().Services;
        var row = (services.Cards ?? EmbeddedCardRepository.Shared).GetByName(FrontName)
            ?? EmbeddedCardRepository.Shared.GetByName(FrontName)!;
        var card = (Creature)DefinitionBuild.Build(row.Print, new CardBuildContext(owner, row, services));
        // The named-card deck route records the build used for copies.
        card.PrintedBuild = null;
        return card;
    }
}
