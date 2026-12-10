using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 120.1 / 609.7 — the source of a spell's damage is the spell, not the
/// player who cast it. A replacement keyed on the source's characteristics
/// (colour, card type, controller) reads the spell's card.
/// </summary>
public class SpellDamageSourceTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private readonly TestGame _game = new();
    private readonly SpellCastFlow _flow;
    private IEventBus _bus => _game.Services.EventBus;
    private ReplacementBus _replacements => _game.Services.Replacements;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private ZoneService _zones => _game.Services.Zones;
    private StackResolver _resolver => _game.Services.Resolver;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public SpellDamageSourceTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    private GameContext Ctx(Player self) => new(self, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private async Task<Spell> Cast(Player caster, string name, params object[][] targets)
    {
        var card = _game.Place(caster, name, ZoneType.Hand);
        var def = SpellDefinitionResolverFactory.Create(Repo, replacements: _replacements, eventBus: _bus, zones: _zones)!(card, caster, _stack)!;
        var agent = new ScriptedAgent();
        foreach (var t in targets) agent.QueueTargets(t);
        agent.QueueMana(PaymentAnswer.Proposed);
        return (Spell)await _flow.CastAsync(caster, card, def, agent, Ctx(caster));
    }

    [Fact]
    public async Task PreventingDamageFromRedSources_PreventsLightningBolt()
    {
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        _game.Place(_bob, bear);
        _replacements.Register(new PreventAllDamageFromColoredSourcesToCreatureShield(bear, ManaColor.Red));

        await Cast(_alice, "Lightning Bolt", new object[] { bear });
        await _resolver.ResolveTopAsync(_stack, null, Ctx(_alice));

        bear.Damage.Should().Be(0, "Lightning Bolt is a red source (CR 120.1, 105.2)");
        bear.Zone.Should().Be(ZoneType.Battlefield);
    }
}
