using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>CR 614.1a, 614.5, 616.1f. Each printed ability supplies a separate
/// replacement. Applicability follows the source's controller as the action resolves.</summary>
internal sealed class LibraryActionReplacement(Permanent source, ReplacementBus builtWith, LibraryOperation from, LibraryOperation to,
    int addCount = 0, int optionalExtraSeen = 0) : IStaticAbility, IReplacementEffect<LibraryActionIntent>, IReplacementSource
{
    public ICard Source => source;
    public bool OneShot => false;
    public object Tag => this;
    public bool RequiresChoice => optionalExtraSeen > 0;

    public bool Applies(LibraryActionIntent intent, IReadOnlyList<object> history) =>
        intent.Operation == from && intent.AffectedPlayer == source.Controller && source.Zone == ZoneType.Battlefield
        && source.Abilities.OfType<LibraryActionReplacement>().Any(a => a.IsSameLineAs(this));

    public LibraryActionIntent Replace(LibraryActionIntent intent, IReadOnlyList<object> history) =>
        intent with { Operation = to, Count = intent.Count + addCount };

    public async ValueTask<LibraryActionIntent?> ReplaceAsync(LibraryActionIntent intent, IReadOnlyList<object> history,
        ResolutionContext ctx)
    {
        if (!RequiresChoice) return Replace(intent, history);
        var yes = await ctx.Decisions.MayAsync(intent.AffectedPlayer, ctx.Game,
            $"Look at {optionalExtraSeen} additional cards for surveil?", BotIntent.CardAdvantage, source.Name, ctx.Ct)
            .ConfigureAwait(false);
        return yes ? intent with { ExtraSeen = intent.ExtraSeen + optionalExtraSeen } : intent;
    }

    object IStaticAbility.Source => source;
    Majik.Core.Players.Player IStaticAbility.Controller => source.Controller ?? source.Owner!;
    string IStaticAbility.Description => $"{from} replacement";
    bool IStaticAbility.IsActive() => source.Zone == ZoneType.Battlefield;
    void IStaticAbility.ApplyEffect() { } // applied by the replacement bus

    private bool IsSameLineAs(LibraryActionReplacement other) => Line == other.Line;

    private (LibraryOperation, LibraryOperation, int, int) Line => (from, to, addCount, optionalExtraSeen);

    private Action Register()
    {
        var bus = source.Controller?.Replacements ?? builtWith;
        bus.Register(this);
        return () => bus.Unregister(this);
    }

    internal static void Bind(ICard card, string? text, ReplacementBus bus)
    {
        if (card is not Permanent permanent || text == null) return;
        if (permanent.BattlefieldRegistrationsMade.Any(e => e.Register.Target is LibraryActionReplacement)) return;
        foreach (var line in text.Split('\n'))
        {
            var replacement = line.Trim() switch
            {
                "If you would scry a number of cards, scry that many cards plus one instead." =>
                    new LibraryActionReplacement(permanent, bus, LibraryOperation.Scry, LibraryOperation.Scry, addCount: 1),
                "If you would scry a number of cards, draw that many cards instead." =>
                    new LibraryActionReplacement(permanent, bus, LibraryOperation.Scry, LibraryOperation.Draw),
                "You may look at an additional two cards each time you surveil." =>
                    new LibraryActionReplacement(permanent, bus, LibraryOperation.Surveil, LibraryOperation.Surveil, optionalExtraSeen: 2),
                _ => null,
            };
            if (replacement == null) continue;
            permanent.AddAbility(replacement); // CR 113.3d: the ability the permanent can lose
            permanent.AddBattlefieldRegistration(replacement.Register);
        }
    }
}
