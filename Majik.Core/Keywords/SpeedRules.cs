using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Keywords;

/// <summary>CR 702.178–179 — the static ability that starts speed and the player rule that advances it.</summary>
public static class SpeedRules
{
    public const string Start = "Start your engines!";
    internal const string MaxSpeed = "Max speed";
    internal const string MaxSpeedPrefix = MaxSpeed + " — ";
    private sealed class OpponentLosesLife : ICopiableRulesTrigger, IRecordsTriggerFiring
    {
        private int? _previousTurn;
        public Type EventType => typeof(LifeChangedEvent);
        public bool Matches(GameEvent e, ITriggeredAbility ability) =>
            e is LifeChangedEvent change && MatchesLifeLoss(change, ability);

        public void Queued(ITriggeredAbility firing)
        {
            _previousTurn = firing.Controller.LastSpeedTriggerTurn;
            firing.Controller.LastSpeedTriggerTurn = firing.Controller.Game!.TurnNumber;
        }

        public void Withdrawn(ITriggeredAbility firing) => firing.Controller.LastSpeedTriggerTurn = _previousTurn;
    }

    internal static bool HasStartAbility(Permanent card)
    {
        if (card.IsFaceDown) return false;
        // This state-based check runs for every permanent of a player without speed.
        // Skip the keyword pass unless the object has the marker or a copy can supply it.
        var abilities = card.Abilities;
        for (var i = 0; i < abilities.Count; i++)
            if (abilities[i] is KeywordAbility { Keyword: Start }) return card.HasEffectiveKeyword(Start);

        return card.ActiveEffects is { } effects
            && Effects.CopyGifts.Latest(effects, card)?.Copy?.ActiveValues?.Spec.Values.HasKeyword(Start) == true
            && card.HasEffectiveKeyword(Start);
    }

    internal static Effects.ConditionalSelfGrant Grant(IAbility ability, string? printed = null)
    {
        var child = GrantedText(printed) ?? (ability switch
        {
            ActivatedAbility activation => activation.Label,
            KeywordAbility keyword => keyword.Description,
            Definitions.GraveyardCastPermissionDef.GraveyardCastPermission => Definitions.GraveyardCastPermissionDef.Wording,
            _ => null,
        });
        return new(ability, HasMaxSpeed, MaxSpeed, printed ?? (child is null ? MaxSpeed : MaxSpeedPrefix + child), child);
    }

    internal static string? GrantedText(string? printed) =>
        printed?.StartsWith(MaxSpeedPrefix, StringComparison.Ordinal) == true ? printed[MaxSpeedPrefix.Length..] : null;

    private static bool HasMaxSpeed(ICard card) =>
        (card.Zone is Zones.ZoneType.Battlefield or Zones.ZoneType.Stack ? card.Controller : card.Owner)
        is { HasMaxSpeed: true };

    /// <summary>CR 702.179c–f. Change speed, with no speed reading as zero.</summary>
    public static void Change(Player player, int amount)
    {
        var before = player.Speed;
        var speed = (int)Math.Clamp((long)before + amount, before == 0 ? 0 : 1, 4);
        if (speed == before) return;
        player.Speed = speed;
        if (player.Game is not { } game) return;
        game.Services.Effects.BumpGeneration();
        if (before == 4 || speed == 4) game.Services.Effects.SyncAbilityGrants();
        if (before == 0) RegisterTrigger(player, game.Services.Triggers);
    }

    internal static void RegisterTrigger(Player player, TriggerManager triggers)
    {
        // A rules source represents this source-less trigger. No card can lose it.
        var trigger = new TriggeredAbility(
            source: Start, controller: player,
            condition: new OpponentLosesLife(),
            effects: [new IncreaseSpeed()],
            interveningIfFor: ability => ability.Controller.Speed is > 0 and < 4);
        triggers.RegisterTriggeredAbility(trigger);
    }

    private sealed class IncreaseSpeed : IEffect
    {
        public string Description => "Increase your speed by 1";

        public ValueTask ExecuteAsync(ResolutionContext resolution)
        {
            Change(resolution.Controller, 1);
            return ValueTask.CompletedTask;
        }
    }

    private static bool MatchesLifeLoss(LifeChangedEvent change, ITriggeredAbility ability)
    {
        var player = ability.Controller;
        if (change.NewLife >= change.PreviousLife || player.HasLost
            || player.Speed is < 1 or >= 4 || player.Game is not { } game)
            return false;
        return ReferenceEquals(game.Services.Effects.ActivePlayer, player)
            && player.LastSpeedTriggerTurn != game.TurnNumber
            && ContextOpponents.Of(game.Players, player).Contains(change.Player);
    }
}
