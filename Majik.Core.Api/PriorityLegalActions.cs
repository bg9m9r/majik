using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Game.Offering;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Rules;

namespace Majik.Core.Api;

/// <summary>
/// The specific legal priority actions of <see cref="GameContext.Self"/>
/// — shipped on the human seat's priority prompt as
/// <see cref="PromptDto.LegalActions"/>, and the only card-naming commands that
/// prompt accepts (<see cref="RemoteAgent"/>, #4940). Where <see cref="PriorityKinds"/> is the
/// coarse, permissive list of command TYPES, this names the exact lands, cards
/// and abilities.
/// <para>This lists what there is to try; whether each can be done is the dry
/// run of the stages that would do it (<see cref="OfferDryRun"/>, CR 601.2,
/// 602.2; #4604). No rule of casting or activating is judged here: add it to
/// the stage it belongs to, and the offer has it. What is listed:</para>
/// <list type="bullet">
/// <item><b>Lands</b> — hand lands and those an effect permits elsewhere
/// (<see cref="PlayPermissions.Lands"/>).</item>
/// <item><b>Casts</b> — every way to cast each card
/// (<see cref="CastOptions.Candidates"/>).</item>
/// <item><b>Activated and loyalty</b> — the abilities of permanents Self
/// controls; one that cannot be activated is listed with the reason.</item>
/// <item><b>Activated from the hand, a graveyard or the command zone</b> —
/// CR 113.6: abilities that work there (<see cref="ActivationZone"/>).
/// <see cref="AbilityRefDto.PermanentInstanceId"/> is then the card's instance
/// id in that zone.</item>
/// <item><b>Mana</b> — CR 605.3a: one entry per permanent Self controls with at
/// least one <see cref="IManaAbility"/> whose <c>CanActivate()</c> holds, the
/// check its activation makes.
/// <see cref="AbilityRefDto.AbilityId"/> is <see cref="Guid.Empty"/>; the
/// client sends <c>ActivateManaAbilityCommand(permanent, colour)</c>.</item>
/// </list>
/// Pure and side-effect free: nothing is tapped, paid, moved or published.
/// <para>Fault-contained: every card / ability check runs card-supplied code
/// (gates, costs, reductions, mana abilities). One that throws is left out of
/// the list and reported via <see cref="GameFacade.OnEngineDiagnostic"/>; the
/// rest of the list is still built.</para>
/// </summary>
public static class PriorityLegalActions
{
    /// <summary>Kind tag for <see cref="AbilityRefDto.Kind"/>: CR 605 mana ability.</summary>
    public const string ManaKind = "Mana";
    /// <summary>Kind tag for <see cref="AbilityRefDto.Kind"/>: CR 602 activated ability.</summary>
    public const string ActivatedKind = "Activated";
    /// <summary>Kind tag for <see cref="AbilityRefDto.Kind"/>: CR 606 loyalty ability.</summary>
    public const string LoyaltyKind = "Loyalty";

    /// <summary>
    /// Build the legal actions for <c>ctx.Self</c> at this priority window.
    /// <paramref name="layers"/> lets mana-source discovery see layer-granted /
    /// retyped mana abilities (CR 305.6 Blood Moon) exactly as auto-pay does.
    /// </summary>
    public static LegalActionsDto Build(GameContext ctx, ContinuousEffectsService? layers = null) =>
        BuildWithOptions(ctx, layers).Dto;

    /// <summary>
    /// <see cref="Build"/> plus the engine objects behind each listed cast
    /// option, so a submitted <c>CastSpellCommand.CastOptionId</c> can be
    /// turned into the exact cast that was offered.
    /// </summary>
    internal sealed record Offers(LegalActionsDto Dto, IReadOnlyList<CastOption> CastOptions,
        IReadOnlyDictionary<string, RoomDoor> Doors)
    {
        public void Deconstruct(out LegalActionsDto dto, out IReadOnlyList<CastOption> options)
            => (dto, options) = (Dto, CastOptions);
    }

    internal static Offers BuildWithOptions(GameContext ctx, ContinuousEffectsService? layers = null,
        long promptNumber = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var self = ctx.Self;
        if (self.HasLost)
        {
            return new(new LegalActionsDto(Array.Empty<Guid>(), Array.Empty<Guid>(), Array.Empty<AbilityRefDto>(),
                Array.Empty<CastOptionDto>()), [], new Dictionary<string, RoomDoor>());
        }

        // CR 117.1 — the offer is the dry run of the stages: one for this
        // window, which reads the board's mana once.
        var dry = new OfferDryRun(ctx, layers);
        var sorceryWindow = dry.SorceryWindow;

        var lands = new List<Guid>();
        var casts = new List<Guid>();
        var abilities = new List<AbilityRefDto>();
        var unavailable = new List<UnavailableAbilityDto>();
        var doors = new Dictionary<string, RoomDoor>();
        var doorOptions = new List<UnlockDoorOptionDto>();

        // CR 305.1 / 305.2 — land plays.
        if (sorceryWindow && ctx.LandPlayAvailable)
        {
            // The hand, and wherever else an effect permits: the top of the
            // library, a graveyard, exile.
            var permitted = Guard<IReadOnlyList<ICard>>(self, "lands playable from outside the hand",
                () => PlayPermissions.Lands(self, ctx.AllPlayers, ctx.ActivePlayer).ToList(),
                fallback: Array.Empty<ICard>());
            foreach (var card in self.Zones.Hand.GetCards().Where(c => c.HasType(CardType.Land)).Concat(permitted))
            {
                if (!lands.Contains(card.InstanceId)
                    && Guard(card, "land play", () => dry.WhyNotPlayLand(card) is null))
                {
                    lands.Add(card.InstanceId);
                }
            }
        }

        // CR 601.2 / 601.2b — every way to cast each card: from hand for its
        // printed cost, and the alternative ways (flashback, pitch, a cast
        // from exile). Each is listed when the dry run of the casting steps
        // completes it.
        var castOptions = new List<CastOption>();
        var candidates = Guard<IReadOnlyList<CastOption>>(self, "cast options",
            () => CastOptions.Candidates(self, ctx).ToList(), fallback: Array.Empty<CastOption>());
        foreach (var option in candidates)
        {
            if (!Guard(option.Card, "cast " + option.Label, () => dry.WhyNotCast(
                    option.Card, option.Alternative, option.Additional, backFace: option.BackFace == true) is null))
            {
                continue;
            }
            castOptions.Add(option);
            if (!casts.Contains(option.Card.InstanceId)) casts.Add(option.Card.InstanceId);
        }

        // CR 602 / 605 / 606 — abilities of permanents Self controls (CR 602.2:
        // only an object's controller can activate its abilities).
        foreach (var player in ctx.AllPlayers)
        {
            foreach (var card in player.Zones.Battlefield.GetCards())
            {
                if (card is not Permanent permanent) continue;
                var controller = permanent.Controller ?? permanent.Owner;
                if (!ReferenceEquals(controller, self)) continue;
                var list = Guard<IReadOnlyList<IAbility>>(permanent, "abilities", () => permanent.Abilities.ToList(), fallback: Array.Empty<IAbility>());
                CollectAbilities(permanent, list, self, dry, abilities, unavailable);
                if (!sorceryWindow) continue;
                foreach (var door in RoomDoor.Offered(permanent, ctx, dry.Mana))
                {
                    var id = $"{self.Id:N}/{promptNumber}/{doors.Count}";
                    doors.Add(id, door);
                    doorOptions.Add(new(id, permanent.InstanceId, door.Ordinal, $"Unlock {door.Printed.Name}", door.Printed.ManaCost));
                }
            }
        }

        // CR 113.6 / 602.1 — activated abilities that work from the hand or
        // the graveyard (cycling, typecycling, channel, "Discard this card:",
        // "Exile this card from your graveyard:", ninjutsu), of cards Self
        // owns there; the command zone for commander ninjutsu (CR 702.49d).
        foreach (var card in self.Zones.Hand.GetCards().Concat(self.Zones.Graveyard.GetCards())
                     .Concat(self.Zones.Command.GetCards()))
        {
            var list = Guard<IReadOnlyList<IAbility>>(card, "abilities", () => card.Abilities.ToList(), fallback: Array.Empty<IAbility>());
            foreach (var activated in list.OfType<IActivatedAbility>())
            {
                if (activated is IManaAbility) continue;
                if (Guard(card, "ability", () => ActivationZone.WorksFrom(activated, card.Zone)
                        && dry.WhyNotActivate(activated) is null))
                {
                    abilities.Add(new AbilityRefDto(card.InstanceId, activated.Id, ActivatedKind));
                }
            }
        }

        return new(new LegalActionsDto(lands, casts, abilities, castOptions.Select(ToDto).ToList(), unavailable,
            doorOptions), castOptions, doors);
    }

    private static CastOptionDto ToDto(CastOption option) =>
        new(option.Id, option.Card.InstanceId, option.Zone.ToString(), option.Kind,
            CastOptions.Braces(option.ManaCost), option.Label, option.Id switch
            {
                CastOptions.SplitLeftId => [0],
                CastOptions.SplitRightId or CastOptions.AdventureId => [1],
                CastOptions.FuseId => [0, 1],
                _ when option.BackFace.HasValue => [option.BackFace.Value ? 1 : 0],
                _ => null,
            });

    /// <summary>Run one card-supplied check; a throw counts as "not legal" for
    /// that item only, and is reported (not swallowed, not fail-fast).</summary>
    private static T Guard<T>(object subject, string check, Func<T> evaluate, T fallback = default!)
    {
        try
        {
            return evaluate();
        }
        catch (Exception ex)
        {
            GameFacade.ReportContainedFaultOnce(subject, "PriorityLegalActions:" + check, ex,
                $"PriorityLegalActions: {check} check for '{Describe(subject)}' threw; left out of the legal-action hint");
            return fallback;
        }
    }

    private static string Describe(object subject) => subject switch
    {
        ICard card => card.Name,
        Player player => player.Name,
        _ => subject.GetType().Name,
    };

    private static void CollectAbilities(
        Permanent permanent, IEnumerable<IAbility> abilities, Player self,
        OfferDryRun dry, List<AbilityRefDto> into, List<UnavailableAbilityDto> unavailable)
    {
        var manaListed = false;
        foreach (var ability in abilities)
        {
            // An ability is added only after all of its checks passed, so a
            // throw mid-check leaves nothing half-listed.
            Guard(permanent, "ability", () => { CollectAbility(ability); return true; }, fallback: false);
        }

        void CollectAbility(IAbility ability)
        {
            switch (ability)
            {
                case IManaAbility mana:
                    // CR 605.3a — mana abilities can be activated whenever the
                    // player has priority; ManaAbilityActivator requires the
                    // controller and CanActivate (untapped / CR 302.6).
                    if (!manaListed && ReferenceEquals(mana.Controller, self) && SafeCanActivate(mana))
                    {
                        into.Add(new AbilityRefDto(permanent.InstanceId, Guid.Empty, ManaKind));
                        manaListed = true;
                    }
                    break;
                case LoyaltyAbility loyalty:
                    Offer(loyalty.Id, LoyaltyKind, dry.WhyNotActivate(loyalty));
                    break;
                case IActivatedAbility activated:
                    // CR 113.6 — an ability that works from the hand or a
                    // graveyard is not activated from the battlefield.
                    if (!ActivationZone.IsOffBattlefield(activated))
                        Offer(activated.Id, ActivatedKind, dry.WhyNotActivate(activated));
                    break;
            }
        }

        void Offer(Guid id, string kind, string? why)
        {
            if (why is null) into.Add(new AbilityRefDto(permanent.InstanceId, id, kind));
            else unavailable.Add(new UnavailableAbilityDto(permanent.InstanceId, id, kind, why));
        }
    }

    private static bool SafeCanActivate(IManaAbility mana)
    {
        try { return mana.CanActivate(); }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>
    /// Total mana <paramref name="player"/> could produce right now, colour-blind:
    /// floating pool plus one activation (largest output) of every untapped mana
    /// source — the same candidate set auto-pay uses. Used for the X hint.
    /// </summary>
    public static int PotentialMana(Player player, ContinuousEffectsService? layers) =>
        new ManaAvailability(new PaymentContext(player, layers)).Potential;
}
