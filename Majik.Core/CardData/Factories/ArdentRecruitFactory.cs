using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Ardent Recruit (Scars of Mirrodin, {W}).
///
/// Creature — Human Soldier 1/1. Oracle text:
///   "Metalcraft — Ardent Recruit gets +2/+2 as long as you control three
///    or more artifacts."
///
/// ## Implemented (v1)
///
/// - 1/1 Creature — Human Soldier at {W}, owner/controller wired.
/// - <b>Metalcraft conditional pump (CR 613.7c — Layer 7c)</b>: a
///   <see cref="MetalcraftSelfPumpStaticEffect"/> on the game's layers. On every
///   <see cref="ContinuousEffectsService.Compute(Permanent)"/> for Ardent
///   Recruit the effect counts the controller's battlefield artifacts and
///   applies +2/+2 when the count is ≥3. The condition re-evaluates
///   dynamically: a third artifact ETBing flips the bonus on, an artifact
///   leaving (or being retyped off Artifact) flips it back off — no
///   trigger / re-register cycle required.
///
/// Mirrors <see cref="TerritorialKavuFactory.DomainPumpStaticEffect"/>'s
/// live-count posture (Layer 7c, AppliesTo == self, re-counts on every
/// Compute), but gated on a threshold predicate rather than a continuous
/// per-type scalar.
///
/// ## Entry points
///
/// - <see cref="Create(CardBuildContext)"/> — what a game builds. The pump is
///   made as Ardent Recruit enters the battlefield and gone as it leaves
///   (CR 611.3a).
/// - <see cref="Create(Player)"/> — the printed shape only; the static needs a
///   game.
///
/// ## Metalcraft semantics (CR 702.91 — historical / oracle)
///
/// The official oracle text shipped Ardent Recruit without a named
/// "Metalcraft" keyword ability (Metalcraft is an ability word — CR 207.2c
/// — that has no rules meaning beyond linking the condition to the rest
/// of the printed text). So this factory does NOT register a Metalcraft
/// keyword marker; the gameplay shape is entirely the conditional pump.
///
/// ## Artifact-count semantics (CR 109.5)
///
/// "Artifacts you control" tallies every permanent the controller controls
/// with <see cref="CardType.Artifact"/> in its type list — includes
/// artifact creatures, artifact lands, artifact enchantments, and token
/// artifacts. Mirrors <see cref="MasterOfEtheriumFactory.CountArtifactsControlled"/>'s
/// posture (which Ardent Recruit's count helper directly delegates to —
/// the count is identical and shared).
///
/// ## Deferred (v1 gaps)
///
/// - <b>Order-sensitive layer interactions</b>: the layer-7c bonus stacks
///   above the printed 1/1 base in the normal way; no order-of-operations
///   gaps versus CDAs (Layer 7a) or counters (Layer 7d). A +1/+1 counter
///   on Ardent Recruit combined with active Metalcraft puts it at 4/4
///   (1 + 2 + 1 / 1 + 2 + 1).
/// </summary>
[CardName("Ardent Recruit")]
public static class ArdentRecruitFactory
{
    public const string CardName = "Ardent Recruit";
    public const string PrintedManaCost = "{W}";
    public const int Power = 1;
    public const int Toughness = 1;
    public const int MetalcraftThreshold = 3;
    public const int MetalcraftBonus = 2;

    /// <summary>Ardent Recruit as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        Permanent source = card;
        // Metalcraft — +2/+2 while you control three or more artifacts
        // (CR 611.3a, 613.4c).
        ctx.ContinuousEffectWhileOnBattlefield(card, () => new MetalcraftSelfPumpStaticEffect(source));
        return card;
    }

    /// <summary>The printed shape, with no game to hold the static.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Soldier });

        card.SetOwner(owner);
        card.SetController(owner);

        return card;
    }

    /// <summary>
    /// CR 109.5 — "you control" reads each permanent's current controller.
    /// Includes token artifacts and Ardent Recruit itself if Ardent
    /// Recruit is somehow an artifact (it isn't printed as one, but the
    /// gate stays robust against Liquimetal Coating-style retypes).
    /// Delegates to <see cref="MasterOfEtheriumFactory.CountArtifactsControlled"/>
    /// so a single count function services every "artifacts you control"
    /// gate in the engine.
    /// </summary>
    public static int CountArtifactsControlled(Player controller)
        => MasterOfEtheriumFactory.CountArtifactsControlled(controller);

    /// <summary>
    /// CR 207.2c — "Metalcraft — As long as you control three or more
    /// artifacts." Pure-helper predicate; mirrors the closure baked into
    /// the live <see cref="MetalcraftSelfPumpStaticEffect"/>.
    /// </summary>
    public static bool MetalcraftActive(Player controller)
        => CountArtifactsControlled(controller) >= MetalcraftThreshold;

    // -----------------------------------------------------------------------
    // MetalcraftSelfPumpStaticEffect — Layer 7c conditional self-pump.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Layer 7c continuous effect for Ardent Recruit's Metalcraft pump.
    /// On every <see cref="ContinuousEffectsService.Compute"/> invocation
    /// the effect tests whether the controller controls ≥3 artifacts and,
    /// if so, applies +2/+2 to Ardent Recruit. Below the threshold the
    /// effect contributes nothing (CR 613.7c — a continuous effect that
    /// reads "as long as" gates its application on the predicate; it does
    /// not unregister, but its <see cref="AppliesTo"/> returns true and
    /// <see cref="Apply"/> contributes 0 when the predicate is false).
    ///
    /// Active only while Ardent Recruit is on the battlefield
    /// (<see cref="IsActive"/> gate).
    /// </summary>
    public sealed class MetalcraftSelfPumpStaticEffect : StaticAbilityEffect
    {
        private readonly Permanent _source;

        public MetalcraftSelfPumpStaticEffect(Permanent source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
        }

        /// <summary>CR 613.1g — the permanent generating this effect.</summary>
        public override Permanent? Source => _source;

        /// <inheritdoc/>
        public override Layer Layer => Layer.PT_Modify;

        /// <summary>Active while Ardent Recruit is on the battlefield.</summary>
        public override bool IsActive() => _source.Zone == ZoneType.Battlefield;

        /// <summary>Applies only to Ardent Recruit itself.</summary>
        public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);

        public override bool AppliesTo(Permanent creature) =>
            ReferenceEquals(creature, _source);

        /// <summary>
        /// Apply +2/+2 when the controller controls ≥3 artifacts;
        /// otherwise no contribution. Reads <see cref="Permanent.Controller"/>
        /// live so a control-changing effect on Ardent Recruit routes the
        /// count through the new controller's battlefield (CR 109.5).
        /// </summary>
        public override void Apply(CreatureCharacteristics chars)
        {
            var controller = _source.Controller;
            if (controller == null) return;
            if (!MetalcraftActive(controller)) return;
            chars.Power += MetalcraftBonus;
            chars.Toughness += MetalcraftBonus;
        }

        /// <summary>
        /// Sim-only: reconstruct an identical <see cref="MetalcraftSelfPumpStaticEffect"/>
        /// bound to <paramref name="clonedSource"/> for the search-sandbox clone.
        /// The controller is read live from clonedSource.Controller (correctly remapped).
        /// preserves: nothing scalar; source → clonedSource.
        /// </summary>
        internal override ContinuousEffect? CloneForSim(
            Majik.Core.Cards.Permanent clonedSource,
            System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
            => new MetalcraftSelfPumpStaticEffect(clonedSource);
    }
}
