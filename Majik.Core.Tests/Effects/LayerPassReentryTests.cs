using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

/// <summary>#3665 — CR 613: an effect whose applicability reads the layer pass
/// it is part of must not recurse until the stack overflows (which cannot be
/// caught and ends the process).</summary>
public class LayerPassReentryTests
{
    private readonly TestGame _game = new();

    /// <summary>Applies to creatures with flying, as read from the full
    /// layer pass: the shape that crashed (a restriction predicate calling
    /// CombatAbilities.HasFlying from inside Compute).</summary>
    private sealed class ReadsItsOwnPass : ContinuousEffect
    {
        private readonly ContinuousEffectsService _svc;
        public ReadsItsOwnPass(ContinuousEffectsService svc) => _svc = svc;
        public override Layer Layer => Layer.PT_Modify;
        public override bool AppliesTo(Creature creature) => _svc.Compute(creature).Keywords.Contains("Flying");
        public override void Apply(CreatureCharacteristics chars) => chars.Power += 1;
    }

    [Fact]
    public void ACharacteristicEffectReadingItsOwnPass_ReturnsAndReportsAContainedFault()
    {
        var svc = _game.Services.Effects;
        var bear = new Creature("Bear", "1G", 2, 2);
        svc.Register(new ReadsItsOwnPass(svc));
        var faults = new List<string>();
        void OnFault(Exception _, string context) => faults.Add(context);
        EngineDiagnostics.Reported += OnFault;
        try
        {
            var chars = svc.Compute(bear);
            chars.Power.Should().Be(2, "the inner read saw printed characteristics: no flying");
        }
        finally { EngineDiagnostics.Reported -= OnFault; }
        faults.Should().ContainSingle(f => f.Contains("Bear") && f.Contains("layer pass"));
    }

    [Fact]
    public void ARestrictionPredicateReadingCharacteristics_IsNotPartOfTheLayerPass()
    {
        var svc = _game.Services.Effects;
        var bear = new Creature("Bear", "1G", 2, 2);
        var evaluated = 0;
        svc.Register(new CombatRestrictionEffect(CombatRestriction.CannotBlock,
            predicate: c => { evaluated++; return !svc.Compute(c).Keywords.Contains("Flying"); }));

        svc.Compute(bear);
        evaluated.Should().Be(0, "a restriction changes no characteristic, so the layer pass does not evaluate it");
        svc.HasRestriction(bear, CombatRestriction.CannotBlock).Should().BeTrue();
    }
}