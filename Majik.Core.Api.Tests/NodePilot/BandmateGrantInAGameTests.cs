using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Definitions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

[Trait("Category", "DeckCardBehaviour")]
[Trait("NotAGuard", "Plays a bandmate grant in real combat.")]
public sealed class BandmateGrantInAGameTests
{
    [Fact]
    public async Task AttackingBandmateGrant_UsesOnlyOtherLiveMembersOfTheSourcesBand()
    {
        var table = LiveTable.Create(
            new Seat(Battlefield: ["Urza's Engine", "Hill Giant", "Memnite", "Grizzly Bears"]), new Seat());
        Permanent Attacker(string name) => (Permanent)table.In(table.Alice, ZoneType.Battlefield, name);
        var engine = Attacker("Urza's Engine");
        var bandmate = Attacker("Hill Giant");
        var removed = Attacker("Memnite");
        var outsider = Attacker("Grizzly Bears");
        EffectDef.GrantKeywords.GrantTo(engine, "Banding");
        EffectDef.GrantKeywords.GrantTo(removed, "Banding");
        table.AttackAnswer = prompt => prompt.PlayerId == table.Alice.Id ? new DeclareAttackersCommand([
            new(engine.InstanceId, table.Bob.Id) { Band = 1 },
            new(bandmate.InstanceId, table.Bob.Id) { Band = 1 },
            new(removed.InstanceId, table.Bob.Id) { Band = 1 },
            new(outsider.InstanceId, table.Bob.Id),
        ]) : null;

        var bandmates = new Affected.Each(Selector.Permanents(ObjectFilter.BandedWithSource));
        var grant = new EffectDef.GrantKeywords(bandmates,
            Seq.Of(new AbilityDef.Keyword("Trample")), DurationDef.UntilEndOfTurn);
        (bool Bandmate, bool SourceReceivedAnother, bool Outsider, bool Removed)? grants = null;
        table.Facade.EventBus.Subscribe<BlockersDeclaredEvent>(e =>
        {
            e.Combat.RemoveFromCombat(removed);
            // Urza's Engine already prints trample. The grant must not add a second instance.
            int SourceInstances() => engine.ActiveEffects!.Compute(engine).Keywords.InstancesOf("Trample");
            var before = SourceInstances();
            var context = new EffectContext(ResolutionContext.Legacy with { Controller = table.Alice }, engine);
            grant.Resolve(context).GetAwaiter().GetResult();
            grants = (CombatAbilities.HasTrample(bandmate), SourceInstances() > before,
                CombatAbilities.HasTrample(outsider), CombatAbilities.HasTrample(removed));
        });

        await table.RunAsync(_ => null, maxTurns: 1);

        table.Problems.Should().BeEmpty();
        grants.Should().Be((true, false, false, false));
    }
}
