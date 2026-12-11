using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for The Mycosynth Gardens (Phyrexia: All Will Be One,
/// commander deck).
///
/// Land — Sphere. Oracle text (verified against Scryfall 2026-06-02):
///   "{T}: Add {C}.
///    {1}, {T}: Add one mana of any color.
///    {X}, {T}: This land becomes a copy of target nontoken artifact you
///    control with mana value X."
///
/// Scryfall-confirmed type line: Land — Sphere (no basic / legendary
/// supertype). CR 205.3i — the Sphere land subtype.
///
/// ## Shapes reused
/// <list type="bullet">
///   <item><b>{T}: Add {C}</b> — vanilla <see cref="ManaAbility"/> (CR 605.1),
///   materialised from the embedded JSON definition
///   (<c>the-mycosynth-gardens.json</c>). {C} buckets into the Generic slot in
///   <c>ManaCost.Parse</c> today (same posture as Thespian's Stage / Strip
///   Mine — no dedicated colorless slot yet).</item>
///   <item><b>{1}, {T}: Add one mana of any color</b> — five
///   <see cref="ManaAbility"/> instances (one per WUBRG) each with a {1}
///   activation cost, the same shape <see cref="PropheticPrismFactory"/> /
///   <see cref="OrnithopterOfParadiseFactory"/> use to model "add one mana of
///   any color"; the mana picker can satisfy any single colour pip. Carried in
///   the JSON definition with <c>"cost": "1"</c>.</item>
///   <item><b>{X}, {T}: becomes a copy of target nontoken artifact you control
///   with mana value X</b> — an <see cref="ActivatedAbility"/> (CR 602, uses
///   the stack) whose resolution registers a
///   <see cref="CopyEffects"/> with
///   <c>expiresAtEndOfTurn: false</c> — the copy is PERMANENT (CR 707.2 /
///   613.2 Layer 1; it lasts as long as this land stays on the battlefield,
///   the same posture as <see cref="ThespiansStageFactory"/>). The copy source
///   is the chosen target artifact on the controller's battlefield.</item>
/// </list>
///
/// The target selector reads X from the activation at proposal and resolution
/// (CR 107.3, 602.2b, 608.2b).
///
/// ## v1 posture (inherited from the copy infra)
/// The copied characteristics surface through
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/> with the same
/// known gaps documented on <see cref="CopyEffects"/> — name /
/// mana cost / supertypes / colour and non-keyword abilities are recorded but
/// not fully surfaced. Type line, subtypes, and keyword abilities DO apply
/// through Compute. Because the copy effect rewrites only the characteristics
/// row (never <see cref="Land.Abilities"/>), this land keeps its own
/// {T}: Add {C}, the any-color, and the copy ability instances after copying.
/// </summary>
[CardName("The Mycosynth Gardens")]
public static class TheMycosynthGardensFactory
{
    public const string CardName = "The Mycosynth Gardens";
    public const string Slug = "the-mycosynth-gardens";

    /// <summary>The copy ability's {X} activation cost (plus the {T} tap).</summary>
    public const string CopyAbilityCost = "{X}";

    /// <summary>
    /// Construct The Mycosynth Gardens with no runtime services wired. The
    /// {T}: Add {C} mana ability + the five "any color" mana abilities (from
    /// JSON) + the copy ability shape are attached so the card surface is
    /// complete; the copy ability resolves to a no-op (X defaults to 0 and
    /// there is no <see cref="ContinuousEffectsService"/> to register the
    /// effect on). This is the overload <see cref="NamedCardFactory"/>
    /// dispatches to.
    /// </summary>
    public static Land Create(Player owner) =>
        Create(owner, effects: null);

    /// <summary>
    /// Construct The Mycosynth Gardens with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="effects">Continuous-effects service the
    /// "becomes a copy of target artifact" <see cref="CopyEffects"/>
    /// is registered on. May be null — the ability still resolves but no copy
    /// effect is recorded.</param>
    public static Land Create(
        Player owner,
        ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Land — Sphere
        // type, {T}: Add {C} + the five {1} any-color mana abilities). The
        // {X} copy ability is layered on below — it is not expressible in the
        // current JSON AbilityDefinition schema (same posture as
        // ThespiansStageFactory).
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var land = (Land)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = land;

        // ----------------------------------------------------------------
        // {X}, {T}: This land becomes a copy of target nontoken artifact you
        // control with mana value X.
        //
        // CR 602 — ordinary activated ability (uses the stack). The chosen
        // target artifact on the controller's battlefield is copied in place
        // PERMANENTLY via CopyEffects (expiresAtEndOfTurn:
        // false, CR 707.2 / 613.2 Layer 1).
        // ----------------------------------------------------------------
        var copyEffect = Effect.WithContext(
            $"{CardName}: becomes a copy of target nontoken artifact you control with mv X",
            rc =>
            {
                if (rc.SourceHasLeft(abilitySource) || rc.ChosenTargets is not [[Permanent source]]) return;
                if (ResolvingGame.Effects(rc, effects) is { } layers)
                    CopyEffects.RegisterCopy(layers, abilitySource, source);
            });

        var copyAbility = new ActivatedAbility(
            source: land,
            controller: owner,
            costs: [new ManaCostCost(CopyAbilityCost), AdditionalCost.Tap(land)],
            effects: [copyEffect],
            targetRequests: [TargetRequest.For(TargetSpec.Target(
                "target nontoken artifact you control with mana value X"))]);

        land.AddAbility(copyAbility);

        return land;
    }

}
