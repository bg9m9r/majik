using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>The number a permanent's controller chose as it entered; null while
/// none is chosen. It belongs to one object (CR 400.7): the replacement clears
/// it as the card enters again.</summary>
public sealed class NumberChoice
{
    public int? Number { get; private set; }

    internal void Clear() => Number = null;
    internal void Choose(int number) => Number = number;
}

/// <summary>
/// #4415 — "As this creature enters, choose a number" (CR 614.12, Sanctum
/// Prelate). Asks the entering permanent's controller through the generic
/// choice prompt, so a client needs nothing new.
/// </summary>
public sealed class ChooseNumberReplacement : IReplacementEffect<ZoneMoveIntent>
{
    /// <summary>The largest number offered: no mana value in the card pool is
    /// higher.</summary>
    public const int Highest = 16;

    private readonly ICard _card;
    private readonly NumberChoice _choice;
    private readonly ZoneService? _zones;

    public ChooseNumberReplacement(ICard card, NumberChoice choice, ZoneService? zones = null)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _choice = choice ?? throw new ArgumentNullException(nameof(choice));
        _zones = zones;
    }

    public ICard EntryAbilitySource => _card;
    public bool OneShot => false;
    public object? Tag => this;
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    /// <summary>No context to ask on: no number is chosen for anyone, and the
    /// skip is reported (#3929).</summary>
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        _choice.Clear();
        _zones?.ReportChoiceSkipped(_card, this);
        return intent;
    }

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        _choice.Clear();
        var chooser = intent.Controller ?? _card.Owner;
        var decisions = chooser is null ? null : ctx.DecisionsOf(chooser);
        if (decisions is null)
        {
            _zones?.ReportChoiceSkipped(_card, this);
            return intent;
        }

        var req = new ChoiceRequest(
            ChoiceKind.PickOne,
            $"{_card.Name}: choose a number",
            Min: 1, Max: 1,
            Candidates: Enumerable.Range(0, Highest + 1).Cast<object>().ToList());
        var picked = await decisions.Ask(
            Majik.Core.Decisions.DeclarativeChoice.Of(chooser!, ctx.Game, req), ctx.Ct).ConfigureAwait(false);
        _choice.Choose((int)picked[0]);
        return intent;
    }
}
