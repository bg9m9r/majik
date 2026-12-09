using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.CardData.SpellTemplates.Templates.Control;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Payments;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.SpellTemplates.Templates.Control;

public class ControlTemplateTests
{
    private readonly TestGame _game = new();
    private SpellBindContext Ctx(string text, ContinuousEffectsService? effects = null) =>
        new(new CardEntity { Name = "X", OracleText = text },
            _game.Alice, _ => _, effects, null);

    [Fact]
    public void TapTargetTemplate_MatchesTapTargetPermanent()
    {
        new TapTargetTemplate()
            .TryBind(Ctx("Tap target permanent."))
            .Should().NotBeNull();
    }

    [Fact]
    public void UntapTargetTemplate_MatchesUntapTargetCreature()
    {
        new UntapTargetTemplate()
            .TryBind(Ctx("Untap target creature."))
            .Should().NotBeNull();
    }

    [Fact]
    public void BounceTargetTemplate_MatchesReturnTargetCreatureToOwnersHand()
    {
        new BounceTargetTemplate()
            .TryBind(Ctx("Return target creature to its owner's hand."))
            .Should().NotBeNull();
    }

    [Fact]
    public void ExileTargetTemplate_MatchesExileTargetCreature()
    {
        new ExileTargetTemplate()
            .TryBind(Ctx("Exile target creature."))
            .Should().NotBeNull();
    }

    [Fact]
    public void GainControlTemplate_MatchesGainControlOfTargetCreature_WhenEffectsProvided()
    {
        new GainControlTemplate()
            .TryBind(Ctx("Gain control of target creature.", _game.Services.Effects))
            .Should().NotBeNull();
    }

    [Fact]
    public void GainControlTemplate_ReturnsNull_WhenEffectsIsNull()
    {
        new GainControlTemplate()
            .TryBind(Ctx("Gain control of target creature.", effects: null))
            .Should().BeNull();
    }

    /// <summary>
    /// #5274 — "Gain control of target creature." gives control to the
    /// controller of the spell as it resolves (CR 109.5; a copy's controller,
    /// CR 707.10), not to the player the template was bound for. No castable
    /// card of the pool reaches this permanent-steal template yet (Dominate is
    /// a new card), so the proof is at the effect.
    /// </summary>
    [Fact]
    public async Task GainControlSpell_GivesControlToTheResolvingController_NotToThePlayerItWasBuiltFor()
    {
        var def = new GainControlTemplate()
            .TryBind(Ctx("Gain control of target creature.", _game.Services.Effects))!;
        var bears = _game.Place(_game.Alice, "Grizzly Bears");
        var targets = new[] { new object[] { bears } };

        var effects = def.EffectFactory(new ChosenSpellParams(null, null, targets, PaymentPlan.Empty));
        var rc = new ResolutionContext(_game.Bob, null, _game.Context(_game.Bob), targets);
        foreach (var effect in effects) await effect.ExecuteAsync(rc);

        bears.Controller.Should().BeSameAs(_game.Bob, "Bob controls the resolving spell, so Bob is \"you\"");
    }
}
