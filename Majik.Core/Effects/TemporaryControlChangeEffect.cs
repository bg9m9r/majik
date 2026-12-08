using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1b / 514.2 — gain control of a permanent for a stated duration: until
/// end of turn (the Threaten / Act of Treason family), or "for as long as
/// &lt;condition&gt;" (CR 611.2b: Sower of Temptation, Dragonlord Silumgar) when
/// an <c>until</c> predicate is given. See <see cref="ControlEffect"/> for how
/// control is changed and given back.
///
/// <para>The spell that registers it is responsible for the surrounding rider:
/// the Threaten wording also untaps the creature and grants it haste, without
/// which it could not attack that turn (CR 302.6).</para>
///
/// <para>A "for as long as" effect does not end at the cleanup step; it ends
/// when its condition is false, which <see cref="ContinuousEffectsService.Prune"/>
/// notices.</para>
/// </summary>
public sealed class TemporaryControlChangeEffect : ControlEffect
{
    private readonly Func<bool>? _until;

    /// <param name="target">The permanent whose control is gained.</param>
    /// <param name="newController">The player gaining control.</param>
    /// <param name="until">The "for as long as &lt;condition&gt;" predicate; null
    /// for "until end of turn".</param>
    public TemporaryControlChangeEffect(Permanent target, Player newController, Func<bool>? until = null)
        : base(target, newController)
    {
        _until = until;
    }

    public override bool ExpiresAtEndOfTurn => _until is null;

    public override bool IsActive() => base.IsActive() && (_until is null || _until());
}
