using System.Text.Json;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Stack;
using Majik.Core.Zones;

namespace Majik.Core.CardData;

/// <summary>
/// Entry point for binding an instant/sorcery's oracle text to a runnable
/// <see cref="SpellDefinition"/>. All matching lives in
/// <see cref="Registry"/> — one <see cref="ISpellTemplate"/> per oracle
/// pattern, grouped by family under <c>Majik.Core/CardData/SpellTemplates/Templates/</c>.
///
/// Returns <c>null</c> when no template matches; callers (e.g.
/// <see cref="ScryfallCardFactory.LookupSpellDefinition"/>) fall back
/// to a vanilla shell so the card still loads.
/// </summary>
public static class OracleSpellBinder
{
    private static readonly SpellTemplates.ClauseCompositionTemplate _composer =
        new SpellTemplates.ClauseCompositionTemplate();
    private static readonly SpellTemplates.ModalChooseOneTemplate _modal =
        new SpellTemplates.ModalChooseOneTemplate();
    private static readonly SpellTemplates.Templates.Bespoke.StriveTemplate _strive =
        new SpellTemplates.Templates.Bespoke.StriveTemplate();
    private static readonly SpellTemplates.Templates.Bespoke.ConvokeTemplate _convoke =
        new SpellTemplates.Templates.Bespoke.ConvokeTemplate();

    public static SpellTemplateRegistry Registry { get; } = BuildRegistry();

    /// <summary>Forgets what the composer bound clauses to (#4857: a timing
    /// test's cold start, with <see cref="SpellTemplateCoverage.ForgetForTests"/>).</summary>
    internal static void ForgetBoundClausesForTests() => _composer.ForgetForTests();

    private static SpellTemplateRegistry BuildRegistry()
    {
        var reg = new SpellTemplateRegistry(BuildTemplateList());
        _composer.SetRegistry(reg);
        _modal.SetRegistry(reg);
        _strive.SetRegistry(reg);
        _convoke.SetRegistry(reg);
        return reg;
    }

    private static ISpellTemplate[] BuildTemplateList() =>
        new ISpellTemplate[]
        {
            _modal,
            new SpellTemplates.Templates.Counter.CounterAndGainLifeTemplate(),
            new SpellTemplates.Templates.Counter.CounterUnlessPayTemplate(),
            new SpellTemplates.Templates.Counter.CounterNoncreatureTemplate(),
            new SpellTemplates.Templates.Counter.CounterCreatureTemplate(),
            new SpellTemplates.Templates.Counter.CounterTargetSpellTemplate(),
            new SpellTemplates.Templates.Counter.CounterAndDrawTemplate(),
            new SpellTemplates.Templates.Copy.CopyTargetSpellTemplate(),
            new SpellTemplates.Templates.Damage.DealsXDamageAnyTemplate(),
            new SpellTemplates.Templates.Damage.DealsXDamageCreatureTemplate(),
            new SpellTemplates.Templates.Damage.DamageCreatureTemplate(),
            new SpellTemplates.Templates.Damage.DamageAnyTargetTemplate(),
            new SpellTemplates.Templates.Damage.DamagePlayerTemplate(),
            new SpellTemplates.Templates.Damage.DealsXDamageEachCreatureTemplate(),
            new SpellTemplates.Templates.Damage.DealsDamageEachCreatureTemplate(),
            new SpellTemplates.Templates.Damage.FightTemplate(),
            new SpellTemplates.Templates.Damage.SelfFightTemplate(),
            new SpellTemplates.Templates.Damage.AsymmetricFightTemplate(),
            new SpellTemplates.Templates.Damage.ChooseAndFightTemplate(),
            new SpellTemplates.Templates.Damage.EachOpponentLosesLifeTemplate(),
            new SpellTemplates.Templates.Damage.DealsNDamageEachOpponentTemplate(),
            new SpellTemplates.Templates.Damage.DamageEachPlayerTemplate(),
            new SpellTemplates.Templates.Damage.DamageDividedTemplate(),
            new SpellTemplates.Templates.Damage.DamageEachOfNTargetsTemplate(),
            new SpellTemplates.Templates.Damage.DamageEachOfOneOrTwoTargetsTemplate(),
            new SpellTemplates.Templates.Counters.AllCreaturesPumpTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyAllCreaturesTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyAllPermanentsTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyCreatureCmcLimitTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyUpToArtifactEnchantmentTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyNonlandPermanentTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyArtifactEnchantmentTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyTargetTypeListTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyTappedCreatureTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyCreatureTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyLandTemplate(),
            new SpellTemplates.Templates.Destroy.DestroyPermanentTemplate(),
            new SpellTemplates.Templates.Resource.DrawCardsTemplate(),
            new SpellTemplates.Templates.Resource.DiscardTemplate(),
            new SpellTemplates.Templates.Resource.YouDiscardTemplate(),
            new SpellTemplates.Templates.Resource.GainLifeTemplate(),
            new SpellTemplates.Templates.Resource.YouGainLifeTemplate(),
            new SpellTemplates.Templates.Resource.YouLoseLifeTemplate(),
            new SpellTemplates.Templates.Resource.EachPlayerDrawsTemplate(),
            new SpellTemplates.Templates.Resource.TargetPlayerLosesLifeTemplate(),
            new SpellTemplates.Templates.Library.LookAtTopPutKInHandTemplate(),
            new SpellTemplates.Templates.Library.ImpulseMayRevealFilterTemplate(),
            new SpellTemplates.Templates.Library.LookAtTopPutOneInHandTemplate(),
            new SpellTemplates.Templates.Library.MillTargetTemplate(),
            new SpellTemplates.Templates.Library.MillSelfTemplate(),
            new SpellTemplates.Templates.Library.EachOpponentMillsTemplate(),
            new SpellTemplates.Templates.Library.EachPlayerMillsTemplate(),
            new SpellTemplates.Templates.Library.SurveilSelfTemplate(),
            new SpellTemplates.Templates.Library.ScrySelfTemplate(),
            new SpellTemplates.Templates.Library.ScryNTemplate(),
            new SpellTemplates.Templates.Library.ReanimateToBattlefieldTemplate(),
            new SpellTemplates.Templates.Library.ReanimateFromGraveyardTemplate(),
            new SpellTemplates.Templates.Library.WheelTemplate(),
            new SpellTemplates.Templates.Library.ReturnAllFromGraveyardTemplate(),
            new SpellTemplates.Templates.Library.ExileFromGraveyardTemplate(),
            new SpellTemplates.Templates.Control.TapTargetTemplate(),
            new SpellTemplates.Templates.Control.UntapTargetTemplate(),
            new SpellTemplates.Templates.Control.BounceTargetTemplate(),
            new SpellTemplates.Templates.Control.MultiBounceTargetTemplate(),
            new SpellTemplates.Templates.Control.ExileTargetTemplate(),
            new SpellTemplates.Templates.Control.GainControlTemplate(),
            new SpellTemplates.Templates.Search.SearchLandToBattlefieldTappedTemplate(),
            new SpellTemplates.Templates.Search.SearchLandToBattlefieldTemplate(),
            new SpellTemplates.Templates.Search.GreenSunsZenithPatternTemplate(),
            new SpellTemplates.Templates.Search.SearchLibraryTemplate(),
            new SpellTemplates.Templates.Search.GenericTutorTemplate(),
            new SpellTemplates.Templates.Search.KindedTutorTemplate(),
            new SpellTemplates.Templates.Counters.SupportTemplate(),
            new SpellTemplates.Templates.Counters.PutPlusCounterTemplate(),
            new SpellTemplates.Templates.Counters.PutMinusCounterTemplate(),
            new SpellTemplates.Templates.Counters.CreaturesGetPlusCounterTemplate(),
            new SpellTemplates.Templates.Counters.PumpCreatureTemplate(),
            new SpellTemplates.Templates.Counters.DebuffCreatureTemplate(),
            new SpellTemplates.Templates.Counters.VarPumpPerCreatureTemplate(),
            new SpellTemplates.Templates.Counters.SameNamePumpTemplate(),
            new SpellTemplates.Templates.Counters.MultiKeywordGrantTilEotTemplate(),
            new SpellTemplates.Templates.Counters.GrantKeywordTilEotTemplate(),
            new SpellTemplates.Templates.Counters.CreaturesYouControlPumpTemplate(),
            new SpellTemplates.Templates.Counters.CreaturesYouControlGainKeywordTemplate(),
            new SpellTemplates.Templates.Tokens.InvestigateNTimesTemplate(),
            new SpellTemplates.Templates.Tokens.InvestigateSingleTemplate(),
            new SpellTemplates.Templates.Tokens.CreateTreasureTokensTemplate(),
            new SpellTemplates.Templates.Tokens.CreateFoodTokensTemplate(),
            new SpellTemplates.Templates.Tokens.CreateClueTokensTemplate(),
            new SpellTemplates.Templates.Tokens.CreateCopyTokenTemplate(),
            new SpellTemplates.Templates.Tokens.MultiTargetCopyTokenTemplate(),
            new SpellTemplates.Templates.Tokens.PopulateTemplate(),
            new SpellTemplates.Templates.Tokens.AmassTemplate(),
            new SpellTemplates.Templates.Tokens.CreateTokensTemplate(),
            new SpellTemplates.Templates.Misc.FogTemplate(),
            new SpellTemplates.Templates.Misc.TargetCantBeBlockedTemplate(),
            new SpellTemplates.Templates.Misc.UpToNCantBlockTemplate(),
            new SpellTemplates.Templates.Misc.UntapAllYourCreaturesTemplate(),
            new SpellTemplates.Templates.Misc.TargetPlayerSacrificesCreatureTemplate(),
            new SpellTemplates.Templates.Misc.PlusOneCounterEachYouControlTemplate(),
            new SpellTemplates.Templates.Misc.RegenerateTargetTemplate(),
            new SpellTemplates.Templates.Misc.PutTargetSecondFromTopTemplate(),
            new SpellTemplates.Templates.Misc.PutTargetOnTopOfLibraryTemplate(),
            new SpellTemplates.Templates.Misc.PutTargetOnBottomOfLibraryTemplate(),
            new SpellTemplates.Templates.Misc.TargetPlayerDrawsXTemplate(),
            new SpellTemplates.Templates.Misc.MixedSignPumpTemplate(),
            new SpellTemplates.Templates.Misc.VarXPumpTemplate(),
            new SpellTemplates.Templates.Misc.AddFixedManaTemplate(),
            new SpellTemplates.Templates.Misc.DestroyNTargetCreaturesTemplate(),
            new SpellTemplates.Templates.Misc.CounterUpToNTargetSpellsTemplate(),
            new SpellTemplates.Templates.Misc.TakeExtraTurnTemplate(),
            new SpellTemplates.Templates.Misc.ShuffleGraveyardIntoLibraryTemplate(),
            new SpellTemplates.Templates.Misc.EachOpponentSacrificesCreatureTemplate(),
            new SpellTemplates.Templates.Misc.DestroyAllBasicLandTypeTemplate(),
            new SpellTemplates.Templates.Misc.TargetPlayerDrawsNTemplate(),
            new SpellTemplates.Templates.Misc.MultiTargetCreaturesGainKeywordTemplate(),
            new SpellTemplates.Templates.Misc.MultiTargetCreaturesEachGetPumpTemplate(),
            new SpellTemplates.Templates.Misc.CreaturesYourOpponentsControlDebuffTemplate(),
            new SpellTemplates.Templates.Misc.AttackingCreaturesPumpTemplate(),
            new SpellTemplates.Templates.Misc.PermanentsYouControlGainKeywordTemplate(),
            new SpellTemplates.Templates.Misc.CreaturesCantBlockTemplate(),
            new SpellTemplates.Templates.Misc.ReturnAllPermanentsTemplate(),
            new SpellTemplates.Templates.Bespoke.DazzlingDenialTemplate(),
            new SpellTemplates.Templates.Bespoke.ConvergeExileTemplate(),
            new SpellTemplates.Templates.Bespoke.DeflectingPalmFamilyTemplate(),
            new SpellTemplates.Templates.Bespoke.UntapUpToTwoAndPumpTemplate(),
            new SpellTemplates.Templates.Bespoke.MassDamageFromSourcePowerTemplate(),
            new SpellTemplates.Templates.Bespoke.StaticDischargeTemplate(),
            new SpellTemplates.Templates.Bespoke.PumpThenReturnTemplate(),
            new SpellTemplates.Templates.Bespoke.NextSpellCopyTemplate(),
            new SpellTemplates.Templates.Bespoke.ThoughtseizePatternTemplate(),
            new SpellTemplates.Templates.Bespoke.InquisitionOfKozilekPatternTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealHandMayChooseTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealHandTopBottomChosenTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealHandThenDiscardTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealHandThenExileTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealHandGraveOrHandExileTemplate(),
            new SpellTemplates.Templates.Bespoke.MalevolentRumblePatternTemplate(),
            new SpellTemplates.Templates.Bespoke.GrappleWithThePastPatternTemplate(),
            new SpellTemplates.Templates.Bespoke.ExpressiveIterationTemplate(),
        new SpellTemplates.Templates.Bespoke.ArcTrailTemplate(),
        new SpellTemplates.Templates.Bespoke.LoreCounterOnSagaTemplate(),
            new SpellTemplates.Templates.Bespoke.BrainstormTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealUntilNonlandDamageTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealUntilArtifactToBattlefieldTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealUntilLandToBattlefieldTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealUntilNonlandToHandTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealNPutOneCreatureOntoBattlefieldTemplate(),
            new SpellTemplates.Templates.Bespoke.RevealNPutAnyNumberOntoBattlefieldTemplate(),
            new SpellTemplates.Templates.Bespoke.BloodForBonesTemplate(),
            new SpellTemplates.Templates.Bespoke.InfernalPlungeTemplate(),
            new SpellTemplates.Templates.Bespoke.FlingLikeTemplate(),
            new SpellTemplates.Templates.Bespoke.KuldothaRebirthTemplate(),
            new SpellTemplates.Templates.Bespoke.GleefulDemolitionTemplate(),
            new SpellTemplates.Templates.Bespoke.IchorExplosionTemplate(),
            new SpellTemplates.Templates.Bespoke.LifesLegacyTemplate(),
            new SpellTemplates.Templates.Bespoke.TormentedThoughtsTemplate(),
            new SpellTemplates.Templates.Bespoke.HatredTemplate(),
            new SpellTemplates.Templates.Bespoke.RedirectTemplate(),
            new SpellTemplates.Templates.Bespoke.PreventNextNDamageToAnyTargetTemplate(),
            new SpellTemplates.Templates.Bespoke.PreventAllDamageToYouAndPermanentsTemplate(),
            new SpellTemplates.Templates.Bespoke.PreventAllCombatDamageToPlayersTemplate(),
            _strive,
            _convoke,
            _composer,
        };

    public static SpellDefinition? Bind(
        CardEntity entity,
        Player caster,
        Func<object, object> resolver,
        Majik.Core.Stack.Stack? stack) =>
        Bind(entity, caster, resolver, null, stack);

    public static SpellDefinition? Bind(
        CardEntity entity,
        Player caster,
        Func<object, object> resolver,
        Majik.Core.Effects.ContinuousEffectsService? effects,
        Majik.Core.Stack.Stack? stack) =>
        Bind(entity, caster, resolver, effects, stack, replacements: null);

    public static SpellDefinition? Bind(
        CardEntity entity,
        Player caster,
        Func<object, object> resolver,
        Majik.Core.Effects.ContinuousEffectsService? effects,
        Majik.Core.Stack.Stack? stack,
        Majik.Core.Effects.ReplacementBus? replacements) =>
        Bind(entity, caster, resolver, effects, stack, replacements, triggers: null, eventBus: null, zones: null);

    /// <summary>
    /// Full Bind overload — accepts the runtime managers that delayed-trigger
    /// and replacement-shield templates depend on. Existing callers pass
    /// nullable; templates gate themselves via <see cref="ISpellTemplate.CanBind"/>
    /// when a required manager is missing.
    /// </summary>
    public static SpellDefinition? Bind(
        CardEntity entity,
        Player caster,
        Func<object, object> resolver,
        Majik.Core.Effects.ContinuousEffectsService? effects,
        Majik.Core.Stack.Stack? stack,
        Majik.Core.Effects.ReplacementBus? replacements,
        Majik.Core.Abilities.TriggerManager? triggers,
        Majik.Core.Events.IEventBus? eventBus,
        Majik.Core.Services.ZoneService? zones,
        bool allowPartial = true,
        Majik.Core.Cards.ICard? card = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(resolver);
        // #3991 — the spell's card goes with the context, so a template that
        // names the spell as a source (Deflecting Palm's return damage) has it.
        return Registry.TryBind(new SpellBindContext(
            entity, caster, resolver, effects, stack, replacements,
            triggers, eventBus, zones, card), allowPartial);
    }

    /// <summary>
    /// Compiled fast-path entry. When a card has a row in
    /// <c>CompiledSpellTemplates</c>, the caller (typically
    /// <see cref="ScryfallCardFactory.LookupSpellDefinition"/>) passes the
    /// stored <paramref name="templateName"/> + <paramref name="paramsJson"/>
    /// here and we skip the registry's regex scan entirely.
    ///
    /// Falls back to <see cref="Bind"/>'s live registry walk when:
    /// - <paramref name="templateName"/> doesn't resolve in
    ///   <see cref="Registry.OrderedTemplates"/> (template was removed or
    ///   renamed since compile time), or
    /// - the resolved template's <see cref="ISpellTemplate.CanBind"/>
    ///   returns false for this <paramref name="ctx"/> (e.g. a
    ///   Effects-gated template asked at vanilla-cast time).
    /// </summary>
    public static SpellDefinition? BindCompiled(
        string templateName,
        string paramsJson,
        CardEntity entity,
        Player caster,
        Func<object, object> resolver,
        Majik.Core.Effects.ContinuousEffectsService? effects,
        Majik.Core.Stack.Stack? stack,
        Majik.Core.Effects.ReplacementBus? replacements = null,
        Majik.Core.Abilities.TriggerManager? triggers = null,
        Majik.Core.Events.IEventBus? eventBus = null,
        Majik.Core.Services.ZoneService? zones = null)
    {
        ArgumentNullException.ThrowIfNull(templateName);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(resolver);

        var ctx = new SpellBindContext(
            entity, caster, resolver, effects, stack, replacements,
            triggers, eventBus, zones);

        var template = Registry.OrderedTemplates
            .FirstOrDefault(t => string.Equals(t.Name, templateName, StringComparison.Ordinal));
        if (template is null)
        {
            // Compiled DB references a template this build doesn't know
            // about — fall back to live walk so the request still resolves.
            return Registry.TryBind(ctx);
        }

        if (!template.CanBind(ctx)) return null;

        var @params = string.IsNullOrEmpty(paramsJson)
            ? (IReadOnlyDictionary<string, string>)new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(paramsJson)
              ?? new Dictionary<string, string>();

        // #4014 — the printed additional cost goes with the definition.
        return PrintedAdditionalCost.Attach(template.Rehydrate(@params, ctx), entity, eventBus)?.WithIntentStamp(template.Intent);
    }

    internal static void MoveToExile(ICard card)
    {
        var owner = card.Owner;
        if (owner != null)
        {
            if (card.Zone == ZoneType.Battlefield) owner.Zones.Battlefield.RemoveCard(card);
            else if (card.Zone == ZoneType.Graveyard) owner.Zones.Graveyard.RemoveCard(card);
            else if (card.Zone == ZoneType.Hand) owner.Zones.Hand.RemoveCard(card);
            else if (card.Zone == ZoneType.Library) owner.Zones.Library.RemoveCard(card);
            owner.Zones.Exile.AddCard(card);
        }
        card.SetZone(ZoneType.Exile);
    }

    /// <summary>CR 701.13a, 610.3 - exile <paramref name="cards"/> as one event, with the
    /// returns it causes.</summary>
    internal static async ValueTask MoveToExileAsync(IReadOnlyList<ICard> cards, ResolutionContext ctx)
    {
        if (GameZones(cards, ctx) is { } zones)
        {
            await zones.MoveCardsToAsync(cards.Select(card => new Services.ZoneMove(card, ZoneType.Exile)).ToArray(), ctx)
                .ConfigureAwait(false);
            return;
        }
        foreach (var card in cards) MoveToExile(card);
    }

    /// <summary>The same for one card.</summary>
    internal static ValueTask MoveToExileAsync(ICard card, ResolutionContext ctx) => MoveToExileAsync([card], ctx);

    // The zone service of the game the cards are in; null for cards made outside one.
    private static Services.ZoneService? GameZones(IReadOnlyList<ICard> cards, ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(ctx);
        return cards.Select(card => Services.ZoneServiceRegistry.Get(card.Owner)).FirstOrDefault(zones => zones is not null);
    }

    /// <summary>
    /// CR 701.8, 701.21, 610.3 - put <paramref name="cards"/> from the battlefield into their
    /// owners' graveyards for <paramref name="reason"/> as one event, and make the returns it
    /// causes before the next instruction. Destroying passes the gates
    /// <see cref="MoveToGraveyard(ICard, ZoneMoveReason)"/> has.
    /// </summary>
    internal static async ValueTask MoveToGraveyardAsync(
        IReadOnlyList<ICard> cards, ZoneMoveReason reason, ResolutionContext ctx)
    {
        if (GameZones(cards, ctx) is { } zones)
        {
            if (reason == ZoneMoveReason.Sacrifice)
            {
                await zones.SacrificeAsync(cards, ctx).ConfigureAwait(false);
                return;
            }
            await zones.MoveCardsToAsync(
                cards.Where(card => card.Zone == ZoneType.Battlefield && !SurvivesDestruction(card, reason))
                    .Select(card => new Services.ZoneMove(card, ZoneType.Graveyard))
                    .ToArray(), ctx).ConfigureAwait(false);
            return;
        }
        foreach (var card in cards) MoveToGraveyard(card, reason);
    }

    /// <summary>The same for one permanent.</summary>
    internal static ValueTask MoveToGraveyardAsync(ICard card, ZoneMoveReason reason, ResolutionContext ctx) =>
        MoveToGraveyardAsync([card], reason, ctx);

    /// <summary>CR 701.8 - destroy <paramref name="card"/>.</summary>
    internal static ValueTask MoveToGraveyardAsync(ICard card, ResolutionContext ctx) =>
        MoveToGraveyardAsync([card], ZoneMoveReason.Destroy, ctx);

    internal static void DealDamage(object target, int n)
        => DealDamage(target, n, source: null);

    /// <summary>
    /// CR 119 / 120 — deal <paramref name="n"/> damage to
    /// <paramref name="target"/> through the one damage funnel (#3991). A null
    /// <paramref name="source"/> is the source of the spell or ability
    /// resolving now; infect, wither, deathtouch and lifelink are read from
    /// the source, and the game's replacement bus applies once.
    /// </summary>
    internal static void DealDamage(object target, int n, Creature? source)
    {
        if (n <= 0) return;
        Majik.Core.Effects.DamageFunnel.Deal(target, n, source);
    }

    /// <summary>
    /// Move <paramref name="card"/> from the battlefield to its owner's
    /// graveyard. Backward-compatible overload — implicitly treats the
    /// move as a "destroy" effect (CR 701.7), which means
    /// <see cref="ZoneMoveReason.Destroy"/>'s indestructible (CR 702.12b)
    /// and regeneration (CR 701.15c) gates apply.
    ///
    /// Callers that aren't issuing a destroy (sacrifice, SBA, mill, etc.)
    /// should pass the explicit
    /// <see cref="MoveToGraveyard(ICard, ZoneMoveReason)"/> overload with
    /// a non-Destroy reason to bypass those gates.
    /// </summary>
    internal static void MoveToGraveyard(ICard card)
        => MoveToGraveyard(card, ZoneMoveReason.Destroy);

    /// <summary>
    /// CR 701.7 / 701.15 / 702.12 — move <paramref name="card"/> from the
    /// battlefield to its owner's graveyard, gated by
    /// <paramref name="reason"/>.
    ///
    /// When <paramref name="reason"/> is <see cref="ZoneMoveReason.Destroy"/>:
    /// <list type="number">
    ///   <item>If the target is a <see cref="Permanent"/> with the
    ///     "Indestructible" keyword, the move is cancelled
    ///     (CR 702.12b — "a permanent with indestructible can't be
    ///     destroyed").</item>
    ///   <item>Otherwise, if the target has one or more active
    ///     regeneration shields (<see cref="Permanent.HasRegenerationShield"/>),
    ///     one shield is consumed: the permanent is tapped, its damage
    ///     cleared, and the destroy is cancelled (CR 701.15c).</item>
    ///   <item>Otherwise, the card moves to its owner's graveyard.</item>
    /// </list>
    ///
    /// For any other <paramref name="reason"/> the gates are skipped —
    /// sacrifice (CR 701.16), SBA-driven death (which gates upstream in
    /// <see cref="Majik.Core.Rules.Sba.Checks.CreatureDeathCheck"/>), and
    /// other graveyard-bound moves all bypass indestructible /
    /// regeneration per CR 702.12b.
    ///
    /// <para>With <see cref="ZoneMoveReason.Sacrifice"/> the game's zone service
    /// announces the sacrifice with the move
    /// (<see cref="Majik.Core.Events.PermanentSacrificedEvent"/>, #5315); a raw
    /// move outside a game announces nothing.</para>
    /// </summary>
    internal static void MoveToGraveyard(ICard card, ZoneMoveReason reason)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (SurvivesDestruction(card, reason)) return;
        if (reason == ZoneMoveReason.Sacrifice && !Primitives.SacrificeChoice.CanSacrifice(card.Controller ?? card.Owner, card, default)) return;

        var owner = card.Owner;

        // CR 614.1a — in a game the move goes through the zone service, so a
        // replacement ("exile it instead") sees it, the moving permanent's
        // own included (Rest in Peace destroyed is exiled, ruling 2012-10-01),
        // and the move is announced like any other.
        if (card.Zone == ZoneType.Battlefield
            && Majik.Core.Services.ZoneServiceRegistry.Get(owner) is { } zones)
        {
            // CR 701.21a — a sacrifice announces itself with its move (#5315).
            if (reason == ZoneMoveReason.Sacrifice) zones.Sacrifice(card);
            else zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);
            return;
        }

        if (owner != null)
        {
            // #4225 — out of the battlefield list that holds it (a permanent
            // another player controls is in theirs), so it is in one zone.
            if (card is Card { HeldBy: { Type: ZoneType.Battlefield } held }) held.RemoveCard(card);
            else owner.Zones.Battlefield.RemoveCard(card);
            owner.Zones.Graveyard.AddCard(card);
        }
        card.SetZone(ZoneType.Graveyard);
    }

    private static bool SurvivesDestruction(ICard card, ZoneMoveReason reason)
    {
        if (reason is not (ZoneMoveReason.Destroy or ZoneMoveReason.DestroyNoRegeneration) || card is not Permanent permanent)
            return false;
        // CR 702.12b — indestructible permanents can't be destroyed.
        // Applies even to "can't be regenerated" wording — the
        // no-regen rider only suppresses CR 701.15, not indestructible.
        if (HasIndestructible(permanent)) return true;

        // CR 701.15c — consume one regeneration shield (tap + clear
        // damage) in place of the destroy. Skipped when the destroy
        // effect explicitly says "can't be regenerated"
        // (e.g. Wrath of God, Damnation, Terminate).
        return reason == ZoneMoveReason.Destroy && permanent.ConsumeRegenerationShield();
    }

    private static bool HasIndestructible(Permanent permanent)
    {
        // Creature path goes through CombatAbilities so layer-system
        // grants (CR 613.1f) are picked up; non-creature permanents
        // (Darksteel Citadel, The One Ring under its mark, etc.) fall
        // back to the printed KeywordAbility marker plus the
        // IndestructibleGrantRegistry (Darksteel Forge's "Other artifacts
        // you control have indestructible" grant).
        if (permanent.IsEffectivelyCreature())
        {
            var creature = permanent;
            if (Majik.Core.Combat.CombatAbilities.HasIndestructible(creature))
                return true;
            // CR 702.12 — creatures granted indestructible by an external
            // anthem (Darksteel Forge's "Other artifacts you control have
            // indestructible." on an Artifact Creature) also resist
            // destroy. CombatAbilities reads the layer system / printed
            // keyword set; the registry covers grants that don't flow
            // through ContinuousEffects.
            return Majik.Core.Rules.IndestructibleGrantRegistry.HasGrantedIndestructible(creature);
        }

        if (permanent.Abilities
            .OfType<Majik.Core.Abilities.KeywordAbility>()
            .Any(k => string.Equals(k.Keyword, "Indestructible", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return Majik.Core.Rules.IndestructibleGrantRegistry.HasGrantedIndestructible(permanent);
    }

    /// <summary>
    /// The stack an effect acts on: the one captured when the card was built,
    /// else the live game's, read off the resolution context. The card-name
    /// dispatcher builds cards without a stack, so a captured stack alone is
    /// null in every real game (issue 3585). Null only when there is no game
    /// at all; that is reported as a contained engine fault naming
    /// <paramref name="source"/>, never silently skipped or worked around.
    /// </summary>
    internal static Majik.Core.Stack.Stack? LiveStack(
        Majik.Core.Stack.Stack? captured, Majik.Core.Abilities.ResolutionContext ctx, string source)
    {
        var live = captured ?? ctx.Game?.Stack;
        if (live is null)
            EngineDiagnostics.Report(
                new InvalidOperationException($"{source}: no stack to act on (built without one, and no game in the resolution context)"),
                source);
        return live;
    }

    /// <summary>
    /// CR 701.6a — counter <paramref name="spell"/>: remove it from the stack
    /// and put its card in <paramref name="destination"/> (its owner's
    /// graveyard, or a counter's own "exile it instead" / "on top of its
    /// owner's library" / "to its owner's hand"), subject to the spell's
    /// own exit rules (<see cref="Majik.Core.Spells.SpellStackExit"/>: flashback exiles, a copy
    /// ceases to exist). False when the counter was vetoed (CR 701.5b).
    /// An ability just ceases to exist.
    /// </summary>
    internal static bool CounterSpell(Majik.Core.Stack.Stack stack, IStackObject spell, ZoneType destination = ZoneType.Graveyard)
    {
        if (!RemoveFromStack(stack, spell)) return false;
        if (spell is Majik.Core.Spells.ISpell s)
            Majik.Core.Spells.SpellStackExit.Leave(stack, s, Majik.Core.Spells.StackExitKind.Countered, destination);
        return true;
    }

    /// <summary>
    /// CR 701.5 — pop <paramref name="spell"/> off <paramref name="stack"/>
    /// (the canonical "counter target spell" mechanic). Returns
    /// <c>true</c> when the spell was actually removed; <c>false</c> when
    /// it is no longer on the stack, or when
    /// the counter-attempt was vetoed by CR 701.5b — i.e. the target
    /// carries the cast-time <see cref="ISpell.CannotBeCountered"/>
    /// sentinel (stamped by <see cref="Majik.Core.Game.SpellCastFlow"/>
    /// off a <see cref="Majik.Core.Abilities.KeywordAbility"/>("Uncounterable")
    /// marker — Emrakul, the Aeons Torn cycle).
    ///
    /// Callers that pair the pop with a "card → graveyard" zone tail
    /// (<see cref="Majik.Core.Primitives.Fx.Counter"/> + every counter
    /// template) MUST gate that tail on this return so an uncounterable
    /// spell stays on the stack and resolves normally instead of being
    /// silently sent to the graveyard while the stack still references it.
    /// </summary>
    internal static bool RemoveFromStack(Majik.Core.Stack.Stack stack, IStackObject spell)
    {
        // CR 701.5b — "An uncounterable spell can't be countered."
        if (spell is Majik.Core.Spells.ISpell typed && typed.CannotBeCountered)
        {
            return false;
        }

        // One entry, in place (CR 701.5a): an ability on the stack more than once
        // keeps its other firings, and every other entry keeps its id and firing
        // stamp (#4120, #4200).
        var removed = stack.Remove(spell);

        // CR 701.5 — the object was actually removed from the stack by this
        // counter. When it's a SPELL (not an activated/triggered ability),
        // announce the counter so "whenever a spell or ability you control
        // counters a spell" triggers (Baral, Chief of Compliance) can fire.
        // The countering controller is attributed via the stack's
        // CurrentResolutionController (set by the resolution entry points).
        if (removed && spell is Majik.Core.Spells.ISpell counteredSpell)
        {
            stack.PublishSpellCountered(counteredSpell);
        }

        // CR 608.2b — a target that is no longer on the stack (it resolved,
        // or was already countered or exiled) is illegal: nothing is removed,
        // and the caller must not move its card.
        return removed;
    }
}
